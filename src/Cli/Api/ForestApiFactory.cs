using System.Net.WebSockets;
using ContainerForest.Cli.Access;
using ContainerForest.Cli.Api.Generated;
using ContainerForest.Cli.Configuration;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Http.HttpClientLibrary;
using Microsoft.Kiota.Http.HttpClientLibrary.Middleware;

namespace ContainerForest.Cli.Api;

/// <summary>Creates the API adapter for a server; tests pass a handler that talks to an aggregator in memory.</summary>
/// <param name="socketFactory">
/// Opens a WebSocket to a URL with these request headers and subprotocol; tests pass one into the aggregator in memory.
/// </param>
/// <param name="access">Gets requests through Cloudflare Access in front of the server (ADR-0025); null for none.</param>
public sealed class ForestApiFactory(
    Func<HttpMessageHandler>? handlerFactory = null,
    Func<Uri, IReadOnlyDictionary<string, string>, string, CancellationToken, Task<WebSocket>>? socketFactory = null,
    CloudflareAccess? access = null)
{
    /// <summary>Requests that hang longer than this are given up; follow-mode commands poll in short requests.</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromMinutes(17);

    /// <summary>Cloudflare Access in front of the servers, if the CLI handles it (ADR-0025).</summary>
    public CloudflareAccess? Access => access;

    public ForestApi Create(Connection connection) =>
        new(CreateClient(connection.Url, new BearerAuthenticationProvider(connection.Url, connection.Token)), connection.Url);

    /// <summary>Opens a WebSocket to a path of the connection's server, with its token (a terminal, ADR-0022).</summary>
    /// <param name="pathAndQuery">Relative to the server, e.g. "api/environments/…/exec?command=sh".</param>
    public async Task<WebSocket> ConnectSocketAsync(Connection connection, string pathAndQuery, string subprotocol, CancellationToken cancellationToken)
    {
        var http = new Uri(new Uri(connection.Url.ToString().TrimEnd('/') + "/"), pathAndQuery);
        var url = new UriBuilder(http) { Scheme = http.Scheme == Uri.UriSchemeHttps ? "wss" : "ws" }.Uri;
        if (access is null)
        {
            return await OpenSocketAsync(connection, url, subprotocol, cancellationToken);
        }

        await access.EnsureFreshAsync(connection.Url, cancellationToken);
        try
        {
            return await OpenSocketAsync(connection, url, subprotocol, cancellationToken);
        }
        catch (AccessChallengeException challenge)
        {
            // Refused by Access, so the handshake never reached the aggregator: renew and try once more.
            await access.RenewAsync(connection.Url, challenge.Token, cancellationToken);
            try
            {
                return await OpenSocketAsync(connection, url, subprotocol, cancellationToken);
            }
            catch (AccessChallengeException)
            {
                throw new CliException(
                    $"Cloudflare Access in front of {ServerUrl.ContextName(connection.Url)} still refuses the terminal after signing in.",
                    ExitCodes.Unauthenticated);
            }
        }
    }

    private async Task<WebSocket> OpenSocketAsync(Connection connection, Uri url, string subprotocol, CancellationToken cancellationToken)
    {
        var headers = new Dictionary<string, string>
        {
            ["Authorization"] = $"Bearer {connection.Token}",
            ["User-Agent"] = $"forest/{CliVersion.Current}",
        };
        foreach (var (name, value) in access?.HeadersFor(connection.Url) ?? [])
        {
            headers[name] = value;
        }

        if (socketFactory is not null)
        {
            return await socketFactory(url, headers, subprotocol, cancellationToken);
        }

        var socket = new ClientWebSocket();
        foreach (var (name, value) in headers)
        {
            socket.Options.SetRequestHeader(name, value);
        }

        socket.Options.AddSubProtocol(subprotocol);
        socket.Options.CollectHttpResponseDetails = true;
        try
        {
            await socket.ConnectAsync(url, cancellationToken);
            return socket;
        }
        catch (WebSocketException) when (socket.HttpStatusCode is var status and not 0)
        {
            var response = socket.HttpResponseHeaders;
            socket.Dispose();
            if (access is not null && CloudflareAccess.IsChallenge(
                    status,
                    ResponseHeader(response, "Location").FirstOrDefault() is { } location ? new Uri(location, UriKind.RelativeOrAbsolute) : null,
                    ResponseHeader(response, "WWW-Authenticate")))
            {
                throw new AccessChallengeException(headers.GetValueOrDefault(CloudflareAccess.TokenHeader));
            }

            throw new CliException(
                $"The aggregator refused the terminal ({(int)status}).",
                status switch
                {
                    System.Net.HttpStatusCode.Unauthorized => ExitCodes.Unauthenticated,
                    System.Net.HttpStatusCode.Forbidden or System.Net.HttpStatusCode.NotFound => ExitCodes.Denied,
                    _ => ExitCodes.Failed,
                });
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>Without a token: for starting a login, before there is one.</summary>
    public ForestApi CreateAnonymous(Uri url) => new(CreateClient(url, new AnonymousAuthenticationProvider()), url);

    private ForestApiClient CreateClient(Uri url, IAuthenticationProvider authentication)
    {
        // No retries: a repeated POST could queue a second deployment, and an offline agent stays offline for a while.
        // Access's handler goes last, closest to the network: it must see Access's redirect before Kiota follows it.
        var handlers = KiotaClientFactory.CreateDefaultHandlers()
            .Where(handler => handler is not RetryHandler)
            .Append(new ProblemDetailsHandler())
            .Concat(access is null ? [] : [new CloudflareAccessHandler(access, url)])
            .ToArray();
        var finalHandler = handlerFactory?.Invoke() ?? KiotaClientFactory.GetDefaultHttpMessageHandler();
        var httpClient = new HttpClient(KiotaClientFactory.ChainHandlersCollectionAndGetFirstLink(finalHandler, handlers)!);
        // Stack commands wait for compose up to 16 minutes on the aggregator.
        httpClient.Timeout = RequestTimeout;
        httpClient.DefaultRequestHeaders.UserAgent.ParseAdd($"forest/{CliVersion.Current}");

        var adapter = new HttpClientRequestAdapter(authentication, httpClient: httpClient)
        {
            BaseUrl = url.ToString().TrimEnd('/'),
        };
        return new ForestApiClient(adapter);
    }

    private static IEnumerable<string> ResponseHeader(IReadOnlyDictionary<string, IEnumerable<string>>? headers, string name) =>
        headers?.FirstOrDefault(header => string.Equals(header.Key, name, StringComparison.OrdinalIgnoreCase)).Value ?? [];

    /// <summary>Cloudflare Access refused a WebSocket handshake; carries the Access token it was sent with.</summary>
    private sealed class AccessChallengeException(string? token) : Exception("Cloudflare Access refused the request.")
    {
        public string? Token { get; } = token;
    }
}

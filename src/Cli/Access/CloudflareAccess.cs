using System.Net;
using System.Net.Http.Headers;
using ContainerForest.Cli.Configuration;

namespace ContainerForest.Cli.Access;

/// <summary>
/// Gets requests through Cloudflare Access in front of an aggregator (ADR-0025): adds the Access token, or a service
/// token from <c>CF_ACCESS_CLIENT_ID</c> and <c>CF_ACCESS_CLIENT_SECRET</c>, to requests for the server it belongs to,
/// recognises Access's challenge and fetches a new token through the browser when there is a person to sign in.
/// </summary>
/// <param name="login">Null when no person is at the terminal: the CLI then never opens a browser.</param>
public sealed class CloudflareAccess(ConfigStore store, Func<string, string?> getVariable, TimeProvider time, IAccessLogin? login)
{
    public const string ClientIdVariable = "CF_ACCESS_CLIENT_ID";
    public const string ClientSecretVariable = "CF_ACCESS_CLIENT_SECRET";

    /// <summary>The header Access reads a token from when there is no cookie.</summary>
    public const string TokenHeader = "cf-access-token";

    // One renewal at a time: parallel requests that all meet the challenge share one browser tab.
    private readonly SemaphoreSlim renewing = new(1, 1);

    /// <summary>The headers for a request to <paramref name="server"/>; none when there is nothing to send.</summary>
    public IReadOnlyList<(string Name, string Value)> HeadersFor(Uri server)
    {
        if (ServiceToken() is var (id, secret))
        {
            return [("CF-Access-Client-Id", id), ("CF-Access-Client-Secret", secret)];
        }

        return SavedToken(server) is { } token && AccessJwt.IsFresh(token, time.GetUtcNow()) ? [(TokenHeader, token)] : [];
    }

    /// <summary>Before a request: a saved token that expired is renewed now rather than after a challenge.</summary>
    public async Task EnsureFreshAsync(Uri server, CancellationToken cancellationToken)
    {
        if (ServiceToken() is null && SavedToken(server) is { } token && !AccessJwt.IsFresh(token, time.GetUtcNow()))
        {
            await RenewAsync(server, token, cancellationToken);
        }
    }

    /// <summary>
    /// After Access answered a request with its challenge: gets a new token unless another request already did.
    /// </summary>
    /// <param name="rejected">The token the challenged request carried, if any.</param>
    /// <exception cref="CliException">A new token can't be had: a service token was refused, or nobody can sign in.</exception>
    public async Task RenewAsync(Uri server, string? rejected, CancellationToken cancellationToken)
    {
        if (ServiceToken() is not null)
        {
            throw new CliException(
                $"Cloudflare Access in front of {ServerUrl.ContextName(server)} refused the service token from {ClientIdVariable} and {ClientSecretVariable}.",
                ExitCodes.Unauthenticated);
        }

        await renewing.WaitAsync(cancellationToken);
        try
        {
            if (SavedToken(server) is { } saved && saved != rejected && AccessJwt.IsFresh(saved, time.GetUtcNow()))
            {
                return;
            }

            if (login is null)
            {
                throw new CliException(
                    $"{ServerUrl.ContextName(server)} is behind Cloudflare Access: run 'forest login' at a terminal to sign in to it in the browser, or set {ClientIdVariable} and {ClientSecretVariable} to a service token.",
                    ExitCodes.Unauthenticated);
            }

            var token = await login.SignInAsync(server, cancellationToken);
            Save(server, token);
        }
        finally
        {
            renewing.Release();
        }
    }

    /// <summary>Forgets the server's token (<c>forest logout</c>).</summary>
    public void Forget(Uri server)
    {
        var config = store.Load();
        if (config.CloudflareAccess?.Remove(Origin(server)) == true)
        {
            store.Save(config);
        }
    }

    /// <summary>
    /// Whether a response is Access's challenge rather than the aggregator's answer: a redirect to the Access login
    /// page, or a 401 with Access's <c>WWW-Authenticate</c> (managed OAuth answers non-browser clients so).
    /// </summary>
    public static bool IsChallenge(HttpStatusCode status, Uri? location, IEnumerable<string> authenticate) =>
        status switch
        {
            HttpStatusCode.Redirect or HttpStatusCode.RedirectMethod or HttpStatusCode.TemporaryRedirect or HttpStatusCode.Moved =>
                location is not null && (
                    (location.IsAbsoluteUri && location.Host.EndsWith(".cloudflareaccess.com", StringComparison.OrdinalIgnoreCase))
                    || location.OriginalString.Contains("/cdn-cgi/access/login", StringComparison.OrdinalIgnoreCase)),
            HttpStatusCode.Unauthorized =>
                authenticate.Any(value => value.StartsWith("Cloudflare-Access", StringComparison.OrdinalIgnoreCase)),
            _ => false,
        };

    public static bool IsChallenge(HttpResponseMessage response) =>
        IsChallenge(
            response.StatusCode,
            response.Headers.Location,
            response.Headers.WwwAuthenticate.Select(header => header.ToString()));

    /// <summary>"https://forest.example.com" or with a port: the key a token is saved under.</summary>
    public static string Origin(Uri server) => server.GetLeftPart(UriPartial.Authority).ToLowerInvariant();

    private (string Id, string Secret)? ServiceToken() =>
        getVariable(ClientIdVariable) is { Length: > 0 } id && getVariable(ClientSecretVariable) is { Length: > 0 } secret
            ? (id.Trim(), secret.Trim())
            : null;

    private string? SavedToken(Uri server) => store.Load().CloudflareAccess?.GetValueOrDefault(Origin(server));

    private void Save(Uri server, string token)
    {
        // Loaded again just before writing: a command may have saved other changes meanwhile.
        var config = store.Load();
        config.CloudflareAccess ??= new Dictionary<string, string>(StringComparer.Ordinal);
        config.CloudflareAccess[Origin(server)] = token;
        store.Save(config);
    }
}

/// <summary>Gets an Access token for a server from the person at the terminal.</summary>
public interface IAccessLogin
{
    /// <exception cref="CliException">The person didn't sign in in time, or the server isn't behind Access.</exception>
    Task<string> SignInAsync(Uri server, CancellationToken cancellationToken);
}

/// <summary>
/// Adds Access's headers to every request for the server and, when Access answers with its challenge, renews the
/// token and sends the request once more. A challenged request never reached the aggregator, so sending it again
/// can't run anything twice. Sits closest to the network, so it sees Access's redirect before anything follows it.
/// </summary>
internal sealed class CloudflareAccessHandler(CloudflareAccess access, Uri server) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!IsForServer(request))
        {
            return await base.SendAsync(request, cancellationToken);
        }

        await access.EnsureFreshAsync(server, cancellationToken);
        if (request.Content is not null)
        {
            // So the body can be sent again after a challenge.
            await request.Content.LoadIntoBufferAsync(cancellationToken);
        }

        var sent = Apply(request);
        var response = await base.SendAsync(request, cancellationToken);
        if (!CloudflareAccess.IsChallenge(response))
        {
            return response;
        }

        response.Dispose();
        await access.RenewAsync(server, sent, cancellationToken);
        Apply(request);
        response = await base.SendAsync(request, cancellationToken);
        if (CloudflareAccess.IsChallenge(response))
        {
            response.Dispose();
            throw new CliException(
                $"Cloudflare Access in front of {ServerUrl.ContextName(server)} still refuses the request after signing in; check that your account is allowed in.",
                ExitCodes.Unauthenticated);
        }

        return response;
    }

    // Returns the Access token sent, if any, to tell a renewal whether someone else already replaced it.
    private string? Apply(HttpRequestMessage request)
    {
        foreach (var name in new[] { CloudflareAccess.TokenHeader, "CF-Access-Client-Id", "CF-Access-Client-Secret" })
        {
            request.Headers.Remove(name);
        }

        string? token = null;
        foreach (var (name, value) in access.HeadersFor(server))
        {
            request.Headers.TryAddWithoutValidation(name, value);
            token = name == CloudflareAccess.TokenHeader ? value : token;
        }

        return token;
    }

    private bool IsForServer(HttpRequestMessage request) =>
        request.RequestUri is { } uri
        && Uri.Compare(uri, server, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0;
}

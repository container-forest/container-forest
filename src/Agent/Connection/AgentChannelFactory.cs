using System.Net;
using ContainerForest.Agent.Configuration;
using Grpc.Net.Client;
using Microsoft.Extensions.Options;

namespace ContainerForest.Agent.Connection;

/// <summary>
/// Creates gRPC channels to the aggregator. A channel has its own <see cref="SocketsHttpHandler"/>, so with quick
/// connections each session gets a fresh TCP connection instead of a stream on one a network may have stalled.
/// </summary>
public sealed class AgentChannelFactory(IOptions<AgentOptions> options)
{
    public GrpcChannel Create() => GrpcChannel.ForAddress(
        options.Value.ControllerUrl!, new GrpcChannelOptions { HttpHandler = CreateHandler(options.Value.Connection) });

    public static SocketsHttpHandler CreateHandler(ConnectionOptions connection)
    {
        var handler = new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(15),
            // HTTP/2 pings notice a dead connection (e.g. a dropped NAT mapping) even when writes still fit in buffers.
            KeepAlivePingDelay = TimeSpan.FromSeconds(20),
            KeepAlivePingTimeout = TimeSpan.FromSeconds(20),
            KeepAlivePingPolicy = HttpKeepAlivePingPolicy.Always,
            PooledConnectionIdleTimeout = Timeout.InfiniteTimeSpan,
            EnableMultipleHttp2Connections = true,
        };
        if (connection.Proxy is { } proxy)
        {
            handler.UseProxy = true;
            handler.Proxy = CreateProxy(proxy);
        }

        return handler;
    }

    /// <summary>The proxy at <paramref name="proxy"/>, with the credentials of its user info, if any.</summary>
    public static WebProxy CreateProxy(Uri proxy)
    {
        var webProxy = new WebProxy(new UriBuilder(proxy) { UserName = "", Password = "" }.Uri);
        if (proxy.UserInfo is { Length: > 0 } userInfo)
        {
            var separator = userInfo.IndexOf(':', StringComparison.Ordinal);
            var user = separator < 0 ? userInfo : userInfo[..separator];
            var password = separator < 0 ? "" : userInfo[(separator + 1)..];
            webProxy.Credentials = new NetworkCredential(Uri.UnescapeDataString(user), Uri.UnescapeDataString(password));
        }

        return webProxy;
    }

    /// <summary>The proxy without its credentials, for the log.</summary>
    public static string Describe(Uri proxy) => $"{proxy.Scheme}://{proxy.Host}:{proxy.Port}";
}

using System.Net;
using System.Net.Sockets;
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
    /// <param name="meter">Counts the bytes of the channel's connections (capped connections), or null.</param>
    /// <remarks>
    /// Disposing the channel disposes its handler too, which closes its connections. Without that a quick-connection
    /// session's connection stayed open after the session, pinging, until the network froze it.
    /// </remarks>
    public GrpcChannel Create(ConnectionMeter? meter = null) => GrpcChannel.ForAddress(
        options.Value.ControllerUrl!,
        new GrpcChannelOptions { HttpHandler = CreateHandler(options.Value.Connection, meter), DisposeHttpClient = true });

    public static SocketsHttpHandler CreateHandler(ConnectionOptions connection, ConnectionMeter? meter = null)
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

        if (meter is not null)
        {
            // Also used for the connection to a proxy. TLS sessions are resumed by .NET without help, which keeps the
            // handshake of each new connection small.
            handler.ConnectCallback = async (context, cancellationToken) =>
            {
                var socket = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                try
                {
                    await socket.ConnectAsync(context.DnsEndPoint, cancellationToken);
                    return new CountingStream(new NetworkStream(socket, ownsSocket: true), meter);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            };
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

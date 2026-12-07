using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Threading.Channels;
using ContainerForest.Contracts.Agent;
using Google.Protobuf;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ContainerForest.Agent.Tests.Connection;

/// <summary>
/// The Connect call of AgentGateway on a real Kestrel listener (cleartext HTTP/2), framed by hand: enough to see which
/// TCP connection each session uses, how many are open at once, and to send commands. Unlike the aggregator it never
/// closes an older session itself, so the agent's own retiring is what the test sees.
/// </summary>
internal sealed class ScriptedAggregator : IAsyncDisposable
{
    private readonly WebApplication app;
    private int open;
    private int maxOpen;
    private int refused;

    private ScriptedAggregator(WebApplication app) => this.app = app;

    public Uri Url { get; private set; } = null!;

    public ConcurrentQueue<ConnectCall> Calls { get; } = new();

    /// <summary>Completes each Connect call as it arrives.</summary>
    public Channel<ConnectCall> Arrivals { get; } = Channel.CreateUnbounded<ConnectCall>();

    public int Open => Volatile.Read(ref open);

    public int MaxOpen => Volatile.Read(ref maxOpen);

    /// <summary>Asked for each Connect call before anything else; true drops its connection, as a network that fails.</summary>
    public Func<bool>? Refuse { get; set; }

    public int Refused => Volatile.Read(ref refused);

    public static async Task<ScriptedAggregator> StartAsync(CancellationToken cancellationToken)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(k =>
        {
            k.Listen(IPAddress.Loopback, 0, o => o.Protocols = HttpProtocols.Http2);
            // A quiet session sends far less than Kestrel's default minimum rate, which resets it after a few seconds;
            // the real aggregator, a gRPC service, has no minimum for streaming calls.
            k.Limits.MinRequestBodyDataRate = null;
        });
        var app = builder.Build();
        var aggregator = new ScriptedAggregator(app);
        app.MapPost("/agent.AgentGateway/Connect", aggregator.ConnectAsync);
        await app.StartAsync(cancellationToken);
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
        aggregator.Url = new Uri(address);
        return aggregator;
    }

    private async Task ConnectAsync(HttpContext context)
    {
        if (Refuse?.Invoke() == true)
        {
            Interlocked.Increment(ref refused);
            context.Abort();
            return;
        }

        var call = new ConnectCall(context.Connection.Id);
        var now = Interlocked.Increment(ref open);
        InterlockedMax(ref maxOpen, now);
        try
        {
            context.Response.ContentType = "application/grpc";
            await context.Response.StartAsync(context.RequestAborted);
            var hello = await ReadAsync(context.Request.Body, context.RequestAborted);
            if (hello?.Hello is null)
            {
                return;
            }

            call.Hello = hello.Hello;
            using var aborting = call.Aborting.Token.Register(context.Abort);
            Calls.Enqueue(call);
            Arrivals.Writer.TryWrite(call);
            var sending = SendAsync(call, context.Response.Body, context.RequestAborted);
            while (await ReadAsync(context.Request.Body, context.RequestAborted) is { } message)
            {
                call.Received.Writer.TryWrite(message);
            }

            call.Outgoing.Writer.TryComplete();
            await sending;
            context.Response.AppendTrailer("grpc-status", "0");
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or ConnectionAbortedException)
        {
            // The agent retired the session or went away.
        }
        finally
        {
            Interlocked.Decrement(ref open);
            call.Received.Writer.TryComplete();
            call.Closed.TrySetResult();
        }
    }

    private static async Task SendAsync(ConnectCall call, Stream body, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var message in call.Outgoing.Reader.ReadAllAsync(cancellationToken))
            {
                var payload = message.ToByteArray();
                var header = new byte[5];
                BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(1), (uint)payload.Length);
                await body.WriteAsync(header, cancellationToken);
                await body.WriteAsync(payload, cancellationToken);
                await body.FlushAsync(cancellationToken);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
        }
    }

    /// <summary>One length-prefixed gRPC message, or null at the end of the request.</summary>
    private static async Task<AgentMessage?> ReadAsync(Stream body, CancellationToken cancellationToken)
    {
        var header = new byte[5];
        if (await body.ReadAtLeastAsync(header, header.Length, throwOnEndOfStream: false, cancellationToken) < header.Length)
        {
            return null;
        }

        var payload = new byte[BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(1))];
        await body.ReadExactlyAsync(payload, cancellationToken);
        return AgentMessage.Parser.ParseFrom(payload);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        var current = Volatile.Read(ref target);
        while (value > current && Interlocked.CompareExchange(ref target, value, current) is var seen && seen != current)
        {
            current = seen;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await app.StopAsync();
        await app.DisposeAsync();
    }

    internal sealed class ConnectCall(string connectionId)
    {
        public string ConnectionId { get; } = connectionId;

        public Hello Hello { get; set; } = null!;

        public Channel<ControllerMessage> Outgoing { get; } = Channel.CreateUnbounded<ControllerMessage>();

        public Channel<AgentMessage> Received { get; } = Channel.CreateUnbounded<AgentMessage>();

        public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Cancel to break the call, as a lost connection would.</summary>
        public CancellationTokenSource Aborting { get; } = new();
    }
}

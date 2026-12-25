using ContainerForest.Agent.Commands;
using ContainerForest.Agent.Configuration;
using ContainerForest.Agent.Docker;
using ContainerForest.Agent.Enrollment;
using ContainerForest.Agent.Metrics;
using ContainerForest.Agent.Platform;
using ContainerForest.Agent.SystemUpdates;
using ContainerForest.Agent.Terminals;
using ContainerForest.Contracts.Agent;
using Grpc.Core;
using Microsoft.Extensions.Options;

namespace ContainerForest.Agent.Connection;

/// <summary>
/// One Connect call: Hello first, then heartbeats, container events, resource usage and command execution until the stream ends.
/// Commands run concurrently, so a long stop does not delay other commands or heartbeats.
/// </summary>
public sealed class AgentSessionRunner(
    CommandDispatcher dispatcher,
    ContainerEventForwarder containerEvents,
    MetricsCollector metricsCollector,
    MetricsForwarder metrics,
    TerminalConnector terminals,
    IDockerGateway docker,
    IBootIdProvider bootIds,
    IOptions<AgentOptions> options,
    TimeProvider time,
    ILogger<AgentSessionRunner> logger)
{
    public const string AgentIdHeader = "x-agent-id";

    /// <summary>How long a session must last before the agent counts itself connected for the self-update's helper.</summary>
    public static readonly TimeSpan ConnectedAfter = TimeSpan.FromSeconds(5);
    public const string AgentSecretHeader = "x-agent-secret";

    /// <summary>Returns when the aggregator ends the stream or the connection breaks.</summary>
    /// <exception cref="RpcException">The call failed, e.g. with Unauthenticated for revoked credentials.</exception>
    public Task RunAsync(AgentGateway.AgentGatewayClient gateway, AgentCredentials credentials, CancellationToken stoppingToken) =>
        RunAsync(gateway, credentials, null, stoppingToken);

    /// <summary>
    /// Returns when the aggregator ends the stream, the connection breaks or <see cref="SessionControl.Retire"/> fires
    /// (after Hello: a retired session ends quietly, before: it throws like any cancelled call).
    /// </summary>
    /// <exception cref="RpcException">The call failed, e.g. with Unauthenticated for revoked credentials.</exception>
    public async Task RunAsync(
        AgentGateway.AgentGatewayClient gateway, AgentCredentials credentials, SessionControl? control, CancellationToken stoppingToken)
    {
        // Prepared before connecting: the aggregator waits for Hello only a few seconds.
        var hello = await CreateHelloAsync(stoppingToken);
        var link = control?.Link;
        var budget = control?.Budget;
        if (link is not null && budget is not null)
        {
            hello.LinkId = link.Id;
            hello.DownstreamBudgetBytes = (uint)budget.DownstreamBudgetBytes;
            hello.LinkAcks = true;
            hello.LinkAcked = link.Settled;
            hello.LinkReportsLost = true;
            hello.LinkDownAcks = true;
            hello.LinkReceived = link.Received;
        }
        else
        {
            link = null;
        }

        using var call = gateway.Connect(
            new Metadata { { AgentIdHeader, credentials.AgentId }, { AgentSecretHeader, credentials.AgentSecret } },
            cancellationToken: stoppingToken);
        using var writer = new AgentStreamWriter(call.RequestStream);
        using var session = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        using var heartbeatStop = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
        // A capped session ends gracefully, so nothing written on it is lost: no more writes, the agent's side of the
        // call is closed and the aggregator ends the call once it has read everything. Others end at once, and so does
        // a stalled one: its connection froze, nothing more gets through, and the link sends its messages again.
        using var retirement = control?.Retire.Register(
            link is null ? static s => ((CancellationTokenSource)s!).Cancel()
            : _ => _ = budget!.Stalled ? session.CancelAsync() : RetireGracefullyAsync(writer, heartbeatStop, session),
            session);

        // Terminal calls opened during this session end with it.
        using var terminalRegistration = terminals.Register(gateway, credentials, session.Token);

        await writer.WriteAsync(new AgentMessage { Hello = hello }, session.Token);
        using var attachment = link?.Attach(writer, budget!);
        control?.Connected.TrySetResult();
        logger.Log(
            control is { Rotation: true } ? LogLevel.Debug : LogLevel.Information,
            "Connected to {ControllerUrl} as agent {AgentId} (boot {BootId}, Docker {DockerVersion})",
            options.Value.ControllerUrl, credentials.AgentId, hello.BootId, hello.DockerVersion is "" ? "unavailable" : hello.DockerVersion);

        var connectedMarker = MarkConnectedAsync(session.Token);
        var heartbeats = SendHeartbeatsAsync(writer, heartbeatStop.Token, session);
        // With a link, events, resource usage and commands belong to the link and outlive the session.
        var events = link is null ? containerEvents.RunAsync(writer, session.Token) : Task.CompletedTask;
        var samples = link is null ? metrics.RunAsync(writer, session.Token) : Task.CompletedTask;
        var commands = new List<Task>();
        try
        {
            while (await call.ResponseStream.MoveNext(session.Token))
            {
                commands.RemoveAll(c => c.IsCompleted);
                if (link is null)
                {
                    commands.Add(RunCommandAsync(call.ResponseStream.Current, writer, session.Token, session.Token));
                }
                else
                {
                    // The result of a command the lost link cancelled still goes, on the next session (Hello.link_reports_lost).
                    link.Receive(
                        call.ResponseStream.Current,
                        budget!,
                        command => link.Track(RunCommandAsync(command, link, link.Commands, stoppingToken)));
                }
            }
        }
        catch (Exception ex) when (IsSessionCancellation(ex, session, stoppingToken))
        {
            // The heartbeat could not be written, so the stream is broken, or the session was retired.
        }
        finally
        {
            await session.CancelAsync();
            await heartbeats;
            await events;
            await samples;
            await connectedMarker;
            await Task.WhenAll(commands);
        }
    }

    private async Task<Hello> CreateHelloAsync(CancellationToken cancellationToken)
    {
        var dockerVersion = "";
        try
        {
            dockerVersion = await docker.GetVersionAsync(cancellationToken);
        }
        catch (AgentCommandException ex)
        {
            // The agent still connects: the environment is online, and commands report the Docker problem themselves.
            logger.LogWarning("Docker is not available: {Reason}", ex.Message);
        }

        var metricsSource = await metricsCollector.DetectSourceAsync(cancellationToken);
        return new Hello
        {
            AgentVersion = AgentInfo.Version,
            DockerVersion = dockerVersion,
            BootId = bootIds.GetBootId(),
            MetricsSource = metricsSource,
            MetricsIntervalSeconds = metricsSource == MetricsSource.Disabled ? 0 : (int)Math.Ceiling(options.Value.MetricsInterval.TotalSeconds),
            TerminalSupport = options.Value.Exec.Enabled ? TerminalSupport.Full : TerminalSupport.WatchOnly,
        };
    }

    /// <summary>How long a retired capped session waits for the aggregator to end the call.</summary>
    public static readonly TimeSpan GracefulRetireTimeout = TimeSpan.FromSeconds(10);

    private async Task RetireGracefullyAsync(AgentStreamWriter writer, CancellationTokenSource heartbeats, CancellationTokenSource session)
    {
        try
        {
            await heartbeats.CancelAsync();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(session.Token);
            timeout.CancelAfter(GracefulRetireTimeout);
            await writer.CompleteAsync(timeout.Token);
            await Task.Delay(GracefulRetireTimeout, time, session.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
            // The call ended, as it should.
            return;
        }
        catch (Exception ex)
        {
            logger.LogDebug("Could not end the session gracefully: {Reason}", ex.Message);
        }

        try
        {
            await session.CancelAsync();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    /// <summary>
    /// Writes the marker the self-update's helper waits for (ADR-0027) once the session has lasted
    /// <see cref="ConnectedAfter"/>: the aggregator rejects bad credentials at once, so a session that lasts was accepted.
    /// </summary>
    private async Task MarkConnectedAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(ConnectedAfter, time, cancellationToken);
            new SystemUpdateStore(options.Value.DataDirectory).MarkConnected(time.GetUtcNow());
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not write the connected marker for the self-update: {Reason}", ex.Message);
        }
    }

    private async Task SendHeartbeatsAsync(AgentStreamWriter writer, CancellationToken stop, CancellationTokenSource session)
    {
        try
        {
            using var timer = new PeriodicTimer(options.Value.HeartbeatInterval, time);
            while (await timer.WaitForNextTickAsync(stop))
            {
                await writer.WriteAsync(new AgentMessage { Heartbeat = new Heartbeat() }, stop);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogWarning("Heartbeat failed, closing the connection: {Reason}", ex.Message);
            await session.CancelAsync();
        }
    }

    /// <param name="commandToken">Cancels the command: the session's token, or the link's, which a lost link cancels.</param>
    /// <param name="resultToken">
    /// Stops sending the result. With a link only the agent's shutdown does, so the aggregator learns that the command was
    /// cancelled; without one the session's token, since the aggregator has already failed the request.
    /// </param>
    private async Task RunCommandAsync(
        ControllerMessage message, IAgentMessageWriter writer, CancellationToken commandToken, CancellationToken resultToken)
    {
        CommandResult? result;
        try
        {
            var progress = new StreamCommandProgress(message.RequestId, writer);
            result = await dispatcher.DispatchAsync(message, progress, commandToken);
        }
        catch (OperationCanceledException) when (commandToken.IsCancellationRequested)
        {
            result = new CommandResult { RequestId = message.RequestId, Error = new CommandError { Code = ErrorCode.Cancelled } };
        }

        if (result is null)
        {
            return;
        }

        if (commandToken.IsCancellationRequested && result.Error?.Code == ErrorCode.Cancelled)
        {
            result.Error.Message = LostConnectionMessage;
        }

        try
        {
            await writer.WriteAsync(new AgentMessage { Result = result }, resultToken);
        }
        catch (OperationCanceledException) when (resultToken.IsCancellationRequested)
        {
            // The connection is gone, so the result has nowhere to go; the aggregator already failed the request.
        }
        catch (Exception ex)
        {
            logger.LogWarning("Could not send the result of request {RequestId}: {Reason}", message.RequestId, ex.Message);
        }
    }

    /// <summary>The error of a command cancelled because the connection to the aggregator was lost.</summary>
    public const string LostConnectionMessage = "The agent lost its connection to the aggregator, which cancelled the command.";

    private static bool IsSessionCancellation(Exception ex, CancellationTokenSource session, CancellationToken stoppingToken) =>
        session.IsCancellationRequested
        && !stoppingToken.IsCancellationRequested
        && ex is OperationCanceledException or RpcException { StatusCode: StatusCode.Cancelled };
}

/// <summary>Lets quick connections (<see cref="ConnectionOptions.SessionLifetime"/>) follow and end a session.</summary>
/// <param name="Retire">
/// Ends the session: its commands are cancelled and the call is closed. A session of a link ends gracefully instead,
/// and its commands, which belong to the link, carry on.
/// </param>
/// <param name="Connected">Completed once Hello is sent; create it with RunContinuationsAsynchronously.</param>
/// <param name="Rotation">The session replaces a healthy one, so connecting is logged at Debug only.</param>
public sealed record SessionControl(CancellationToken Retire, TaskCompletionSource Connected, bool Rotation)
{
    /// <summary>Capped connections (ADR-0023): the link the session belongs to, with <see cref="Budget"/>.</summary>
    public AgentLink? Link { get; init; }

    public SessionBudget? Budget { get; init; }
}

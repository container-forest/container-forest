using ContainerForest.Agent.Commands;
using ContainerForest.Agent.Configuration;
using ContainerForest.Agent.Enrollment;
using ContainerForest.Agent.Metrics;
using ContainerForest.Agent.Terminals;
using ContainerForest.Contracts.Agent;
using Grpc.Core;
using Grpc.Net.Client;
using Microsoft.Extensions.Options;

namespace ContainerForest.Agent.Connection;

/// <summary>
/// Enrolls once, then keeps a connection to the aggregator open, reconnecting with backoff. With quick connections
/// (<see cref="ConnectionOptions.SessionLifetime"/>) it replaces the session with a new one on a fresh TCP connection
/// instead, before the network stalls the old one.
/// </summary>
public sealed class AgentWorker(
    AgentEnroller enroller,
    CredentialStore credentialStore,
    AgentSessionRunner runner,
    AgentChannelFactory channels,
    CommandDispatcher dispatcher,
    TerminalConnector terminals,
    ContainerEventForwarder containerEvents,
    MetricsForwarder metrics,
    IOptions<AgentOptions> options,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<AgentWorker> logger) : BackgroundService
{
    /// <summary>A quick-connection session that lived this long worked, so the next failure is retried at once.</summary>
    public static readonly TimeSpan QuickStableSession = TimeSpan.FromSeconds(10);

    /// <summary>How often a session past its lifetime checks whether its commands and terminals are done.</summary>
    private static readonly TimeSpan BusyRecheck = TimeSpan.FromSeconds(1);

    /// <summary>How long a stalled session waits for the aggregator to acknowledge its successor before it is cancelled.</summary>
    public static readonly TimeSpan HandOverTimeout = TimeSpan.FromSeconds(5);

    private readonly ReconnectBackoff backoff = new(
        Random.Shared, options.Value.Connection.QuickConnections ? QuickStableSession : null);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var connection = options.Value.Connection;
        if (connection.Proxy is { } proxy)
        {
            logger.LogInformation("Connecting to the aggregator through the proxy {Proxy}", AgentChannelFactory.Describe(proxy));
        }

        if (connection.CappedConnections)
        {
            logger.LogInformation(
                "Capped connections: a new session on a fresh connection before one carries {Bytes} bytes", connection.SessionBytes);
        }

        if (connection.SessionLifetime > TimeSpan.Zero)
        {
            logger.LogInformation(
                "Quick connections: a new session on a fresh connection every {Lifetime:0} s", connection.SessionLifetime.TotalSeconds);
        }

        try
        {
            AgentCredentials credentials;
            using (var channel = channels.Create())
            {
                var gateway = new AgentGateway.AgentGatewayClient(channel);
                credentials = await EnrollAsync(gateway, stoppingToken);
                if (!connection.QuickConnections)
                {
                    await KeepConnectedAsync(gateway, credentials, stoppingToken);
                    return;
                }
            }

            await KeepRotatingAsync(credentials, connection, stoppingToken);
        }
        catch (FatalAgentException ex)
        {
            logger.LogCritical(ex, "The agent cannot continue: {Reason}", ex.Message);
            Environment.ExitCode = 1;
            lifetime.StopApplication();
        }
        catch (Exception ex) when (stoppingToken.IsCancellationRequested && IsCancellation(ex))
        {
            // Normal shutdown. gRPC reports a cancelled call as RpcException(Cancelled), not OperationCanceledException.
        }
    }

    private static bool IsCancellation(Exception ex) =>
        ex is OperationCanceledException or RpcException { StatusCode: StatusCode.Cancelled };

    private async Task<AgentCredentials> EnrollAsync(AgentGateway.AgentGatewayClient gateway, CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                var credentials = await enroller.GetCredentialsAsync(gateway, stoppingToken);
                backoff.Reset();
                return credentials;
            }
            catch (RpcException ex) when (!stoppingToken.IsCancellationRequested)
            {
                var delay = backoff.NextDelay();
                logger.LogWarning(
                    "Cannot enroll, the aggregator is unreachable ({Reason}); retrying in {Delay:0.0} s", Describe(ex), delay.TotalSeconds);
                await Task.Delay(delay, time, stoppingToken);
            }
        }
    }

    private async Task KeepConnectedAsync(
        AgentGateway.AgentGatewayClient gateway, AgentCredentials credentials, CancellationToken stoppingToken)
    {
        while (true)
        {
            var started = time.GetTimestamp();
            await ObserveEndAsync(runner.RunAsync(gateway, credentials, stoppingToken), stoppingToken);
            await WaitBeforeReconnectAsync(time.GetElapsedTime(started), stoppingToken);
        }
    }

    /// <summary>
    /// Quick connections: each session on its own channel. After the session's lifetime or, with capped connections,
    /// once its connection's budget is used, the next session connects and only then is the old one retired; the
    /// aggregator moves the environment to the newest session without recording a disconnect. Without a link the old
    /// session is retired once nothing runs on it; with one (ADR-0023) at once, gracefully, while commands carry on.
    /// </summary>
    private async Task KeepRotatingAsync(AgentCredentials credentials, ConnectionOptions connection, CancellationToken stoppingToken)
    {
        using var linkLifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var link = connection.CappedConnections ? new AgentLink(connection.SessionBytes, linkLifetime.Token, logger, time) : null;
        var background = link is null ? [] : new List<Task> { containerEvents.RunAsync(link, linkLifetime.Token) };
        using var terminalsOnLink = link is null ? null : terminals.UseLink(link);
        var retiring = new List<Task>();
        RotatingSession? previous = null;
        RotatingSession? current = null;
        try
        {
            while (true)
            {
                current = StartSession(credentials, rotation: previous is not null, link, stoppingToken);
                if (await Task.WhenAny(current.Connected, current.Run) != current.Connected)
                {
                    // It never connected. A previous session keeps serving meanwhile and is replaced on the next attempt.
                    await ObserveEndAsync(current.Run, stoppingToken);
                    await current.DisposeAsync();
                    current = null;
                    await WaitBeforeReconnectAsync(TimeSpan.Zero, stoppingToken);
                    continue;
                }

                if (link is not null && background.Count == 1)
                {
                    // Resource usage starts after the first Hello: preparing it detects how the host is measured, and
                    // before that the forwarder would find metrics unavailable and never send any.
                    background.Add(metrics.RunAsync(link, linkLifetime.Token));
                }

                if (previous is not null)
                {
                    if (link is null)
                    {
                        await previous.DisposeAsync();
                    }
                    else
                    {
                        // A graceful end takes a round trip: the new session works meanwhile.
                        retiring.RemoveAll(t => t.IsCompleted);
                        retiring.Add(RetireAsync(previous, current, stoppingToken));
                    }

                    previous = null;
                }

                if (await WaitForRotationAsync(current, connection.SessionLifetime, link, stoppingToken))
                {
                    // It served its whole time or budget: the next failure is a fresh one, retried at once. Capped
                    // sessions last seconds, never a stable session, so without this one failed connection after
                    // hours of rotations waited as long as after hours of failures, with nothing flowing meanwhile.
                    backoff.Reset();
                    previous = current;
                    current = null;
                    continue;
                }

                // The session ended by itself before its time: the network or the aggregator closed it.
                await ObserveEndAsync(current.Run, stoppingToken);
                var lived = current.Age;
                await current.DisposeAsync();
                current = null;
                link?.Lost();
                await WaitBeforeReconnectAsync(lived, stoppingToken);
            }
        }
        finally
        {
            if (current is not null)
            {
                await current.DisposeAsync();
            }

            if (previous is not null)
            {
                await previous.DisposeAsync();
            }

            await Task.WhenAll(retiring);
            await linkLifetime.CancelAsync();
            await Task.WhenAll(background);
            if (link is not null)
            {
                await link.DrainAsync();
            }
        }
    }

    /// <summary>
    /// Retires <paramref name="previous"/> once <paramref name="next"/> has replaced it. A stalled session is cancelled,
    /// not ended gracefully, and the aggregator sees the reset at once: if it came before the next session's Hello, the
    /// aggregator would count the link as lost and fail its requests. So a stalled session waits for the first ack on
    /// the next one, which shows the aggregator has moved the link there (at most <see cref="HandOverTimeout"/>).
    /// </summary>
    private async Task RetireAsync(RotatingSession previous, RotatingSession next, CancellationToken stoppingToken)
    {
        if (previous.Budget is { Stalled: true } && next.Budget is { } budget)
        {
            try
            {
                await Task.WhenAny(budget.Acknowledged, next.Run).WaitAsync(HandOverTimeout, time, stoppingToken);
            }
            catch (TimeoutException)
            {
                logger.LogDebug("No ack on the new session within {Seconds:0} s; ending the stalled one anyway", HandOverTimeout.TotalSeconds);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
            }
        }

        await previous.DisposeAsync();
    }

    private RotatingSession StartSession(AgentCredentials credentials, bool rotation, AgentLink? link, CancellationToken stoppingToken)
    {
        var meter = link is null ? null : new ConnectionMeter();
        var budget = link is null ? null : link.CreateBudget(meter!);
        var channel = channels.Create(meter);
        var retire = new CancellationTokenSource();
        var control = new SessionControl(
            retire.Token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), rotation)
        {
            Link = link,
            Budget = budget,
        };
        var run = runner.RunAsync(new AgentGateway.AgentGatewayClient(channel), credentials, control, stoppingToken);
        return new RotatingSession(channel, retire, control.Connected.Task, run, budget, time);
    }

    /// <summary>
    /// True when the session should make way for the next: its lifetime is over and nothing runs on it, or, with a
    /// budget, its connection has nothing left or has stalled. False when it ended first.
    /// </summary>
    private async Task<bool> WaitForRotationAsync(
        RotatingSession session, TimeSpan sessionLifetime, AgentLink? link, CancellationToken stoppingToken)
    {
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var due = sessionLifetime > TimeSpan.Zero ? Task.Delay(sessionLifetime, time, timer.Token) : Task.Delay(Timeout.Infinite, timer.Token);
        try
        {
            while (true)
            {
                var recheck = Task.Delay(BusyRecheck, time, timer.Token);
                Task[] waits = session.Budget is { } spent ? [session.Run, due, recheck, spent.RotationRequested] : [session.Run, due, recheck];
                if (await Task.WhenAny(waits) == session.Run)
                {
                    return false;
                }

                if (session.Budget is { } budget)
                {
                    // Pings and heartbeats use the connection too, when nothing else is written.
                    budget.Check();
                    // A connection may freeze under its budget anyway: the aggregator's acks stop coming then.
                    link?.CheckStalled(budget);
                    link?.Probe();
                    if (budget.IsSpent || due.IsCompleted)
                    {
                        return true;
                    }

                    continue;
                }

                // A deployment or a terminal would be cut off with the session: wait for it, and hope the network holds.
                if (due.IsCompleted && dispatcher.RunningCount == 0 && terminals.OpenCalls == 0)
                {
                    return true;
                }
            }
        }
        finally
        {
            await timer.CancelAsync();
        }
    }

    /// <summary>Awaits a session that ended by itself and logs why. Shutdown and fatal errors propagate.</summary>
    private async Task ObserveEndAsync(Task session, CancellationToken stoppingToken)
    {
        try
        {
            await session;
            logger.LogWarning("The connection to the aggregator ended");
        }
        catch (RpcException ex) when (ex.StatusCode == StatusCode.Unauthenticated && !stoppingToken.IsCancellationRequested)
        {
            logger.LogError(
                "The aggregator rejected the agent credentials ({Reason}). If the agent was revoked, delete {Path} "
                + "and start it with a new CF_AGENT__ENROLLMENTTOKEN.",
                ex.Status.Detail, credentialStore.FilePath);
        }
        catch (Exception ex) when (!stoppingToken.IsCancellationRequested && ex is not FatalAgentException)
        {
            logger.LogWarning("The connection to the aggregator failed: {Reason}", Describe(ex));
        }
    }

    private async Task WaitBeforeReconnectAsync(TimeSpan sessionLifetime, CancellationToken stoppingToken)
    {
        backoff.SessionEnded(sessionLifetime);
        var delay = backoff.NextDelay();
        logger.LogInformation("Reconnecting in {Delay:0.0} s (attempt {Attempt})", delay.TotalSeconds, backoff.Attempts);
        await Task.Delay(delay, time, stoppingToken);
    }

    private static string Describe(Exception ex) =>
        ex is RpcException rpc ? $"{rpc.StatusCode}: {rpc.Status.Detail}" : ex.Message;

    /// <summary>One quick-connection session with the channel only it uses.</summary>
    private sealed class RotatingSession(
        GrpcChannel channel, CancellationTokenSource retire, Task connected, Task run, SessionBudget? budget, TimeProvider time)
        : IAsyncDisposable
    {
        private readonly long started = time.GetTimestamp();

        public SessionBudget? Budget => budget;

        public Task Connected => connected;

        public Task Run => run;

        public TimeSpan Age => time.GetElapsedTime(started);

        /// <summary>Retires the session if it still runs, waits for it to end and closes its connection.</summary>
        public async ValueTask DisposeAsync()
        {
            await retire.CancelAsync();
            try
            {
                await run;
            }
            catch (Exception)
            {
                // Retired, already observed, or the agent is stopping: nothing is left to report.
            }

            channel.Dispose();
            retire.Dispose();
        }
    }
}

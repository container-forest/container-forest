using ContainerForest.Agent.Commands;
using ContainerForest.Agent.Configuration;
using ContainerForest.Agent.Enrollment;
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
    IOptions<AgentOptions> options,
    IHostApplicationLifetime lifetime,
    TimeProvider time,
    ILogger<AgentWorker> logger) : BackgroundService
{
    /// <summary>A quick-connection session that lived this long worked, so the next failure is retried at once.</summary>
    public static readonly TimeSpan QuickStableSession = TimeSpan.FromSeconds(10);

    /// <summary>How often a session past its lifetime checks whether its commands and terminals are done.</summary>
    private static readonly TimeSpan BusyRecheck = TimeSpan.FromSeconds(1);

    private readonly ReconnectBackoff backoff = new(
        Random.Shared, options.Value.Connection.QuickConnections ? QuickStableSession : null);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var connection = options.Value.Connection;
        if (connection.Proxy is { } proxy)
        {
            logger.LogInformation("Connecting to the aggregator through the proxy {Proxy}", AgentChannelFactory.Describe(proxy));
        }

        if (connection.QuickConnections)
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

            await KeepRotatingAsync(credentials, connection.SessionLifetime, stoppingToken);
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
    /// Quick connections: each session on its own channel. After <paramref name="sessionLifetime"/>, once nothing runs on
    /// it, the next session connects and only then is the old one retired; the aggregator moves the environment to the
    /// newest session without recording a disconnect.
    /// </summary>
    private async Task KeepRotatingAsync(AgentCredentials credentials, TimeSpan sessionLifetime, CancellationToken stoppingToken)
    {
        RotatingSession? previous = null;
        RotatingSession? current = null;
        try
        {
            while (true)
            {
                current = StartSession(credentials, rotation: previous is not null, stoppingToken);
                if (await Task.WhenAny(current.Connected, current.Run) != current.Connected)
                {
                    // It never connected. A previous session keeps serving meanwhile and is replaced on the next attempt.
                    await ObserveEndAsync(current.Run, stoppingToken);
                    await current.DisposeAsync();
                    current = null;
                    await WaitBeforeReconnectAsync(TimeSpan.Zero, stoppingToken);
                    continue;
                }

                if (previous is not null)
                {
                    await previous.DisposeAsync();
                    previous = null;
                }

                if (await WaitForRotationAsync(current, sessionLifetime, stoppingToken))
                {
                    previous = current;
                    current = null;
                    continue;
                }

                // The session ended by itself before its time: the network or the aggregator closed it.
                await ObserveEndAsync(current.Run, stoppingToken);
                var lived = current.Age;
                await current.DisposeAsync();
                current = null;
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
        }
    }

    private RotatingSession StartSession(AgentCredentials credentials, bool rotation, CancellationToken stoppingToken)
    {
        var channel = channels.Create();
        var retire = new CancellationTokenSource();
        var control = new SessionControl(
            retire.Token, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously), rotation);
        var run = runner.RunAsync(new AgentGateway.AgentGatewayClient(channel), credentials, control, stoppingToken);
        return new RotatingSession(channel, retire, control.Connected.Task, run, time);
    }

    /// <summary>True when the session reached its lifetime with nothing running on it; false when it ended first.</summary>
    private async Task<bool> WaitForRotationAsync(RotatingSession session, TimeSpan sessionLifetime, CancellationToken stoppingToken)
    {
        var wait = sessionLifetime;
        while (true)
        {
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            var due = Task.Delay(wait, time, timer.Token);
            if (await Task.WhenAny(session.Run, due) == session.Run)
            {
                await timer.CancelAsync();
                return false;
            }

            await due;
            // A deployment or a terminal would be cut off with the session: wait for it, and hope the network holds.
            if (dispatcher.RunningCount == 0 && terminals.OpenCalls == 0)
            {
                return true;
            }

            wait = BusyRecheck;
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
        GrpcChannel channel, CancellationTokenSource retire, Task connected, Task run, TimeProvider time) : IAsyncDisposable
    {
        private readonly long started = time.GetTimestamp();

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

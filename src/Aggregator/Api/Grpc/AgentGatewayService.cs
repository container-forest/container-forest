using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Metrics;
using ContainerForest.Aggregator.Application.Notifications;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Infrastructure.Agents;
using ContainerForest.Contracts.Agent;
using Grpc.Core;
using Microsoft.Extensions.Options;

namespace ContainerForest.Aggregator.Api.Grpc;

/// <summary>gRPC endpoint the agents connect to (src/Contracts/agent/agent.proto).</summary>
public sealed class AgentGatewayService(
    IServiceScopeFactory scopeFactory,
    AgentRegistry registry,
    ContainerEventCoalescer containerEvents,
    AgentConnectivityWatch connectivity,
    ContainerIncidentWatch containerIncidents,
    MetricsBuffer metrics,
    ResourceAlertWatch resourceAlerts,
    TerminalBroker terminals,
    IOptions<AgentGatewayOptions> options,
    TimeProvider time,
    ILogger<AgentGatewayService> logger) : AgentGateway.AgentGatewayBase
{
    public const string AgentIdHeader = "x-agent-id";
    public const string AgentSecretHeader = "x-agent-secret";

    private const string AgentClosedTheStream = "agent closed the stream";
    private const string ConnectionLost = "connection lost";

    public override async Task<EnrollResponse> Enroll(EnrollRequest request, ServerCallContext context)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var enrollment = scope.ServiceProvider.GetRequiredService<AgentEnrollmentService>();

        var credentials = await enrollment.EnrollAsync(request.EnrollmentToken, request.Hostname, context.CancellationToken)
            ?? throw new RpcException(new Status(StatusCode.Unauthenticated, "Enrollment token is invalid, expired or already used."));

        logger.LogInformation(
            "Agent on host {Hostname} enrolled into environment {EnvironmentId}", request.Hostname, credentials.EnvironmentId);
        return new EnrollResponse { AgentId = credentials.EnvironmentId.ToString(), AgentSecret = credentials.Secret };
    }

    public override async Task Connect(
        IAsyncStreamReader<AgentMessage> requestStream,
        IServerStreamWriter<ControllerMessage> responseStream,
        ServerCallContext context)
    {
        var callAborted = context.CancellationToken;
        var environmentId = await AuthenticateAsync(context);
        var hello = await ReadHelloAsync(requestStream, callAborted);

        bool rebooted;
        try
        {
            rebooted = await WithEnrollmentAsync(
                e => e.RecordConnectedAsync(environmentId, hello.BootId, hello.AgentVersion, callAborted));
        }
        catch (DomainValidationException ex)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
        }

        var session = new AgentSession(environmentId, responseStream, time.GetUtcNow(), logger)
        {
            TerminalSupport = hello.TerminalSupport switch
            {
                TerminalSupport.Full => AgentTerminalSupport.Full,
                TerminalSupport.WatchOnly => AgentTerminalSupport.WatchOnly,
                _ => AgentTerminalSupport.None,
            },
            LinkId = hello.LinkId,
            DownstreamBudgetBytes = (int)Math.Min(hello.DownstreamBudgetBytes, int.MaxValue),
            LinkAcks = hello.LinkAcks && hello.LinkId.Length > 0,
            LinkReceived = hello.LinkDownAcks && hello.LinkAcks && hello.LinkId.Length > 0 && hello.DownstreamBudgetBytes > 0
                ? hello.LinkReceived
                : null,
            LinkReportsLost = hello.LinkReportsLost && hello.LinkAcks && hello.LinkId.Length > 0,
        };
        registry.Open(session);
        if (session.LinkAcks)
        {
            // A new link starts where the agent is; one taken over moves on past what the agent gave up on. The first
            // ack also tells the agent that this aggregator acknowledges.
            session.Link.Settle(hello.LinkAcked, m => Dispatch(session, m));
            _ = session.Link.AcknowledgeNowAsync(logger);
        }

        metrics.SetSource(environmentId, MetricsMapper.ToSource(hello.MetricsSource), hello.MetricsIntervalSeconds);
        connectivity.Connected(environmentId, session.ConnectedAt);
        logger.LogInformation(
            "Agent {AgentVersion} of environment {EnvironmentId} connected (session {SessionId}, Docker {DockerVersion})",
            hello.AgentVersion, environmentId, session.SessionId, hello.DockerVersion);
        if (rebooted)
        {
            // After the session is open: the rehydrating deployments go to this agent and need it online.
            await RehydrateAsync(environmentId, callAborted);
        }

        var reason = "connection closed";
        try
        {
            reason = await ReceiveAsync(requestStream, session, callAborted);
            if (reason == AgentClosedTheStream && session.LinkAcks)
            {
                // The agent waits briefly for this before it sends the session's messages again.
                _ = session.Link.AcknowledgeNowAsync(logger);
            }

            if (reason == AgentClosedTheStream && !session.IsHandedOver)
            {
                // A capped agent ends its old session once Hello is out on the new one (ADR-0023).
                await session.WaitForHandOverAsync(options.Value.HelloTimeout);
            }
            else if (reason == ConnectionLost && session.LinkReportsLost && !session.IsHandedOver)
            {
                // A stalled session is cancelled, and the reset may come before the next session's Hello. The link's
                // requests wait for that session: if the link was lost instead, the agent answers them there with the
                // cancelled commands' results. Without a successor they fail once the wait is over, as before.
                session.StopWriting();
                await session.WaitForHandOverAsync(options.Value.HelloTimeout);
            }
        }
        finally
        {
            // Only the current session records the disconnect; a replaced one would overwrite newer data.
            if (registry.Remove(session, reason))
            {
                connectivity.Disconnected(session.EnvironmentId, session.LastMessageAt);
                await RecordDisconnectedAsync(session);
            }
        }
    }

    /// <summary>
    /// A terminal session's call (ADR-0022): the agent proves which pending session it is with the session's secret; the
    /// environment comes from its credentials. The call lives as long as the session.
    /// </summary>
    public override async Task Terminal(
        IAsyncStreamReader<TerminalUp> requestStream, IServerStreamWriter<TerminalDown> responseStream, ServerCallContext context)
    {
        var environmentId = await AuthenticateAsync(context);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        timeout.CancelAfter(options.Value.HelloTimeout);
        TerminalHello? hello = null;
        try
        {
            if (await requestStream.MoveNext(timeout.Token) && requestStream.Current.BodyCase == TerminalUp.BodyOneofCase.Hello)
            {
                hello = requestStream.Current.Hello;
            }
        }
        catch (OperationCanceledException) when (!context.CancellationToken.IsCancellationRequested)
        {
            throw new RpcException(new Status(StatusCode.DeadlineExceeded, "Agent did not send TerminalHello in time."));
        }

        if (hello is null)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "The first message must be TerminalHello."));
        }

        var terminal = new AgentTerminal(requestStream, responseStream);
        if (terminals.Claim(environmentId, hello) is not { } pending || !pending.Claimed.TrySetResult(terminal))
        {
            // Unknown, of another environment, a wrong secret, or given up on: never says which.
            throw new RpcException(new Status(StatusCode.PermissionDenied, "No such terminal session."));
        }

        await terminal.RunAsync(context.CancellationToken);
    }

    /// <summary>
    /// A terminal session on the agent's link (ADR-0023). Its first message claims a pending session with the session's
    /// secret, as a Terminal call's TerminalHello does; the environment is the Connect call's.
    /// </summary>
    private void ReceiveTerminal(AgentSession session, LinkTerminalUp frame)
    {
        if (frame.Message?.BodyCase != TerminalUp.BodyOneofCase.Hello)
        {
            if (session.Link.FindTerminal(frame.SessionId) is { } open)
            {
                open.Deliver(frame);
            }
            else
            {
                logger.LogDebug("Dropping a message for terminal session {SessionId} that is not open", frame.SessionId);
            }

            return;
        }

        var hello = frame.Message.Hello;
        var terminal = new LinkTerminal(frame.SessionId, session.Link, logger);
        if (hello.SessionId != frame.SessionId
            || terminals.Claim(session.EnvironmentId, hello) is not { } pending
            || !session.Link.AddTerminal(terminal))
        {
            // Unknown, of another environment, a wrong secret, or given up on: the agent's side ends at once.
            logger.LogWarning("Environment {EnvironmentId} claimed an unknown terminal session", session.EnvironmentId);
            _ = RefuseTerminalAsync(session, frame.SessionId);
            return;
        }

        if (!pending.Claimed.TrySetResult(terminal))
        {
            _ = terminal.DisposeAsync().AsTask();
        }
    }

    private async Task RefuseTerminalAsync(AgentSession session, string sessionId)
    {
        using var timeout = new CancellationTokenSource(LinkTerminal.EndTimeout);
        try
        {
            await session.WriteAsync(
                new ControllerMessage { TerminalDown = new LinkTerminalDown { SessionId = sessionId, End = true } }, timeout.Token);
        }
        catch (Exception ex)
        {
            logger.LogDebug("Could not refuse terminal session {SessionId}: {Reason}", sessionId, ex.Message);
        }
    }

    private async Task<EnvironmentId> AuthenticateAsync(ServerCallContext context)
    {
        var agentId = context.RequestHeaders.GetValue(AgentIdHeader);
        var secret = context.RequestHeaders.GetValue(AgentSecretHeader);
        if (!Guid.TryParse(agentId, out var id) || string.IsNullOrEmpty(secret))
        {
            throw new RpcException(new Status(StatusCode.Unauthenticated, "Agent credentials are missing."));
        }

        var environmentId = await WithEnrollmentAsync(
            e => e.AuthenticateAsync(EnvironmentId.From(id), secret, context.CancellationToken));
        return environmentId ?? throw new RpcException(new Status(StatusCode.Unauthenticated, "Agent credentials are invalid."));
    }

    private async Task<Hello> ReadHelloAsync(IAsyncStreamReader<AgentMessage> requestStream, CancellationToken callAborted)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(callAborted);
        timeout.CancelAfter(options.Value.HelloTimeout);
        try
        {
            if (await requestStream.MoveNext(timeout.Token) && requestStream.Current.BodyCase == AgentMessage.BodyOneofCase.Hello)
            {
                return requestStream.Current.Hello;
            }
        }
        catch (OperationCanceledException) when (!callAborted.IsCancellationRequested)
        {
            throw new RpcException(new Status(StatusCode.DeadlineExceeded, "Agent did not send Hello in time."));
        }

        throw new RpcException(new Status(StatusCode.InvalidArgument, "The first message must be Hello."));
    }

    /// <summary>Reads agent messages until the call ends. Returns why it ended.</summary>
    private async Task<string> ReceiveAsync(
        IAsyncStreamReader<AgentMessage> requestStream, AgentSession session, CancellationToken callAborted)
    {
        var idleTimeout = options.Value.IdleTimeout;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(callAborted, session.Closed);
        stop.CancelAfter(idleTimeout);

        try
        {
            while (await requestStream.MoveNext(stop.Token))
            {
                stop.CancelAfter(idleTimeout);
                session.RecordActivity(time.GetUtcNow());
                var message = requestStream.Current;
                if (session.LinkAcks && message.LinkSeq > 0)
                {
                    session.Link.Accept(message, m => Dispatch(session, m));
                    session.Link.ScheduleAck(logger);
                }
                else
                {
                    Dispatch(session, message);
                }
            }

            return AgentClosedTheStream;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException)
        {
            return session.IsClosed ? "replaced by a new connection"
                : callAborted.IsCancellationRequested ? ConnectionLost
                : $"no messages for {idleTimeout.TotalSeconds:0} s";
        }
    }

    private void Dispatch(AgentSession session, AgentMessage message)
    {
        switch (message.BodyCase)
        {
            case AgentMessage.BodyOneofCase.Result:
                session.Complete(message.Result);
                break;
            case AgentMessage.BodyOneofCase.Progress:
                session.ReportProgress(message.Progress);
                break;
            case AgentMessage.BodyOneofCase.LogBatch:
                session.ReportLogs(message.LogBatch);
                break;
            case AgentMessage.BodyOneofCase.Heartbeat:
                break;
            case AgentMessage.BodyOneofCase.LinkAck:
                session.Link.Acknowledged(message.LinkAck.Received);
                break;
            case AgentMessage.BodyOneofCase.Fragment:
                AgentMessage? whole;
                try
                {
                    whole = session.Link.Incoming.Add(message.Fragment);
                }
                catch (InvalidDataException ex)
                {
                    logger.LogWarning("Dropping a fragmented message from environment {EnvironmentId}: {Reason}", session.EnvironmentId, ex.Message);
                    break;
                }

                if (whole is not null)
                {
                    if (whole.BodyCase is AgentMessage.BodyOneofCase.Fragment or AgentMessage.BodyOneofCase.Hello)
                    {
                        logger.LogWarning("Environment {EnvironmentId} sent a {MessageType} in fragments; ignoring it", session.EnvironmentId, whole.BodyCase);
                        break;
                    }

                    Dispatch(session, whole);
                }

                break;
            case AgentMessage.BodyOneofCase.Hello:
                logger.LogWarning("Environment {EnvironmentId} sent a second Hello; ignoring it", session.EnvironmentId);
                break;
            case AgentMessage.BodyOneofCase.TerminalUp:
                ReceiveTerminal(session, message.TerminalUp);
                break;
            case AgentMessage.BodyOneofCase.ContainerEvent:
                // Panels get only "something changed" and reload the containers through the API, with its checks;
                // crashes and failed health checks become notifications for the channels administrators chose.
                containerEvents.Report(session.EnvironmentId);
                containerIncidents.Observe(ToObservation(session.EnvironmentId, message.ContainerEvent));
                break;
            case AgentMessage.BodyOneofCase.Metrics:
                var snapshot = MetricsMapper.ToSnapshot(session.EnvironmentId, message.Metrics, time.GetUtcNow());
                metrics.Add(snapshot);
                resourceAlerts.Observe(snapshot);
                break;
            default:
                logger.LogTrace("Ignoring {MessageType} from environment {EnvironmentId}", message.BodyCase, session.EnvironmentId);
                break;
        }
    }

    private ContainerObservation ToObservation(EnvironmentId environmentId, ContainerEvent containerEvent)
    {
        var container = containerEvent.Container;
        return new ContainerObservation(
            environmentId,
            containerEvent.ContainerId,
            containerEvent.Action,
            containerEvent.TimestampUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(containerEvent.TimestampUnixMs) : time.GetUtcNow(),
            container?.Name,
            container?.StackName,
            container?.ServiceName,
            container?.StatusText)
        {
            IsSystem = container?.System ?? false,
            ReportedExitCode = containerEvent.HasExitCode ? containerEvent.ExitCode : null,
        };
    }

    /// <summary>File secrets live on tmpfs and are gone after a reboot; the stacks that had them are deployed again.</summary>
    private async Task RehydrateAsync(EnvironmentId environmentId, CancellationToken callAborted)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();
            var queued = await scope.ServiceProvider.GetRequiredService<SecretRehydrationService>()
                .RehydrateAsync(environmentId, callAborted);
            logger.LogInformation(
                "Host of environment {EnvironmentId} rebooted; {Count} stack(s) with secrets queued for redeployment",
                environmentId, queued.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The connection itself is fine: the stacks can still be deployed by hand.
            logger.LogError(ex, "Failed to queue secret rehydration for environment {EnvironmentId}", environmentId);
        }
    }

    private async Task RecordDisconnectedAsync(AgentSession session)
    {
        try
        {
            await WithEnrollmentAsync(e => e.RecordDisconnectedAsync(session.EnvironmentId, session.LastMessageAt, CancellationToken.None));
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to record disconnect of environment {EnvironmentId}", session.EnvironmentId);
        }
    }

    // The Connect call lives for hours; each database operation gets its own short-lived scope and DbContext.
    private async Task<T> WithEnrollmentAsync<T>(Func<AgentEnrollmentService, Task<T>> action)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        return await action(scope.ServiceProvider.GetRequiredService<AgentEnrollmentService>());
    }

    private async Task WithEnrollmentAsync(Func<AgentEnrollmentService, Task> action)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        await action(scope.ServiceProvider.GetRequiredService<AgentEnrollmentService>());
    }
}

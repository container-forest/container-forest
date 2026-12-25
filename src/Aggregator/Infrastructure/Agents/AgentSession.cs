using System.Collections.Concurrent;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Contracts.Agent;
using Grpc.Core;
using Microsoft.Extensions.Logging;

namespace ContainerForest.Aggregator.Infrastructure.Agents;

/// <summary>
/// One live Connect call of an agent. Adds request/response on top of the bidirectional stream:
/// each command gets a request_id, and the matching CommandResult completes the waiting caller.
/// With capped connections (ADR-0023) the waiting requests belong to the session's <see cref="AgentLink"/>, and a
/// session the agent replaces hands its writes over to its successor.
/// </summary>
public sealed class AgentSession
{
    /// <summary>How long sending a CancelRequest may wait for the stream; the caller has already given up.</summary>
    public static readonly TimeSpan CancelWriteTimeout = TimeSpan.FromSeconds(5);

    /// <summary>How long a write waits for the agent's next session after this one has used its budget.</summary>
    public static readonly TimeSpan SuccessorTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The most data in one fragment; a fourth of a smaller budget, so a session always carries a few.</summary>
    public const int MaxFragmentBytes = 2048;

    /// <summary>What gRPC, HTTP/2 and TLS add to each message on the wire, counted against the budget.</summary>
    public const int MessageOverheadBytes = 40;

    /// <summary>How often a write checks whether the agent has acknowledged enough for it to go.</summary>
    private static readonly TimeSpan OutboxRecheck = TimeSpan.FromMilliseconds(100);

    private readonly IAsyncStreamWriter<ControllerMessage> writer;
    private readonly ILogger logger;

    // gRPC forbids concurrent writes to one stream.
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly CancellationTokenSource closed = new();
    private readonly TaskCompletionSource<AgentSession> successor = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int closing;
    private int handedOver;
    private int writesStopped;
    private long bytesWritten;
    private bool full;

    public AgentSession(
        EnvironmentId environmentId, IAsyncStreamWriter<ControllerMessage> writer, DateTimeOffset connectedAt, ILogger logger)
    {
        EnvironmentId = environmentId;
        this.writer = writer;
        this.logger = logger;
        ConnectedAt = connectedAt;
        LastMessageAt = connectedAt;
        Link.Current = this;
    }

    public EnvironmentId EnvironmentId { get; }

    public Guid SessionId { get; } = Guid.NewGuid();

    public DateTimeOffset ConnectedAt { get; }

    /// <summary>Which terminals the agent opens, from its hello (ADR-0022).</summary>
    public AgentTerminalSupport TerminalSupport { get; init; }

    /// <summary>The link from the agent's hello; empty from an agent without links.</summary>
    public string LinkId { get; init; } = "";

    /// <summary>Bytes of messages this session may carry to the agent (ADR-0023); 0 = no budget and no fragments.</summary>
    public int DownstreamBudgetBytes { get; init; }

    /// <summary>The agent numbers its messages and wants them acknowledged (<see cref="Hello.LinkAcks"/>).</summary>
    public bool LinkAcks { get; init; }

    /// <summary>
    /// The agent answers the commands a lost link cancels on the link's next session (<see cref="Hello.LinkReportsLost"/>),
    /// so the link's requests may wait for that session after this one ended abruptly.
    /// </summary>
    public bool LinkReportsLost { get; init; }

    /// <summary>
    /// The agent acknowledges numbered messages (<see cref="Hello.LinkDownAcks"/>) and has handled those up to this;
    /// null from an agent that doesn't.
    /// </summary>
    public ulong? LinkReceived
    {
        get => linkReceived;
        init
        {
            linkReceived = value;
            if (value is { } received)
            {
                // For a new link; TakeOver replaces it when the session continues one.
                Link.StartNumbering(received);
            }
        }
    }

    private readonly ulong? linkReceived;

    /// <summary>Shared with the sessions this one replaces or is replaced by, see <see cref="TakeOver"/>.</summary>
    public AgentLink Link { get; private set; } = new("");

    /// <summary>A newer session of the same link took over; this one still delivers what the agent sends on it.</summary>
    public bool IsHandedOver => Volatile.Read(ref handedOver) != 0;

    private ConcurrentDictionary<string, AgentLink.PendingRequest> pending => Link.Pending;

    public DateTimeOffset LastMessageAt { get; private set; }

    /// <summary>Cancelled when the session is closed, e.g. replaced by a newer connection of the same agent.</summary>
    public CancellationToken Closed => closed.Token;

    public bool IsClosed => Volatile.Read(ref closing) != 0 || IsHandedOver;

    public int PendingCount => pending.Count;

    /// <summary>
    /// The call has ended while the session waits for its successor: what is written to it goes to the successor instead
    /// of the dead stream. Only for a session with a budget, whose writes can wait for the link's next session.
    /// </summary>
    public void StopWriting() => Interlocked.Exchange(ref writesStopped, 1);

    private bool WritesStopped => Volatile.Read(ref writesStopped) != 0;

    /// <summary>
    /// Sends a command and waits for its result. When the wait ends without a result (timeout or the caller's
    /// cancellation), the agent is asked to cancel the command: otherwise compose would keep changing the stack
    /// after the deployment was reported as failed.
    /// </summary>
    /// <param name="onProgress">Receives the command's output lines (CommandProgress) until the result arrives.</param>
    /// <param name="onLogs">Receives the command's log batches (LogBatch) until the result arrives.</param>
    /// <exception cref="AgentDisconnectedException">The session closed before the result arrived.</exception>
    /// <exception cref="AgentTimeoutException">No result within <paramref name="timeout"/>.</exception>
    public async Task<CommandResult> RequestAsync(
        ControllerMessage command,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        Action<string>? onProgress = null,
        Action<LogBatch>? onLogs = null)
    {
        var requestId = Guid.NewGuid().ToString("N");
        command.RequestId = requestId;

        var completion = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[requestId] = new AgentLink.PendingRequest(completion, onProgress, onLogs);
        var sent = false;
        try
        {
            // Checked after registering: Close marks the session closed before it fails pending requests,
            // so a request registered after that sweep is caught here. A handed-over session passes it on.
            if (Volatile.Read(ref closing) != 0 && !IsHandedOver)
            {
                throw new AgentDisconnectedException(EnvironmentId);
            }

            await WriteAsync(command, cancellationToken);
            sent = true;
            return await completion.Task.WaitAsync(timeout, cancellationToken);
        }
        catch (TimeoutException)
        {
            await CancelOnAgentAsync(requestId);
            throw new AgentTimeoutException(EnvironmentId, timeout);
        }
        catch (OperationCanceledException) when (sent && cancellationToken.IsCancellationRequested)
        {
            await CancelOnAgentAsync(requestId);
            throw;
        }
        finally
        {
            pending.TryRemove(requestId, out _);
        }
    }

    /// <summary>
    /// Writes a message to the agent. With a budget it may travel in fragments and over the link's next sessions;
    /// a session that was handed over passes the message on to its successor.
    /// </summary>
    public async Task WriteAsync(ControllerMessage message, CancellationToken cancellationToken)
    {
        if (DownstreamBudgetBytes <= 0 && !IsHandedOver && !WritesStopped)
        {
            await WriteWholeAsync(message, cancellationToken);
            return;
        }

        var pieces = Link.Outgoing.Split(message, FragmentBytes);
        if (pieces is null)
        {
            await WritePieceAsync(message, cancellationToken);
            return;
        }

        foreach (var piece in pieces)
        {
            await WritePieceAsync(new ControllerMessage { Fragment = piece }, cancellationToken);
        }
    }

    private async Task WritePieceAsync(ControllerMessage message, CancellationToken cancellationToken)
    {
        if (message.BodyCase != ControllerMessage.BodyOneofCase.LinkAck)
        {
            while (Link.IsOutboxFull)
            {
                if (Link.Current is not { IsClosed: false })
                {
                    throw new AgentDisconnectedException(EnvironmentId);
                }

                await Task.Delay(OutboxRecheck, cancellationToken);
            }
        }

        await WriteBudgetedAsync(new AgentLink.OutgoingMessage(message), null, cancellationToken);
    }

    /// <summary>Writes a numbered message again that <paramref name="lostOn"/> ended without having acknowledged.</summary>
    internal async Task ResendAsync(AgentLink.OutgoingMessage message, AgentSession lostOn)
    {
        using var timeout = new CancellationTokenSource(SuccessorTimeout);
        await WriteBudgetedAsync(message, lostOn, timeout.Token);
    }

    private int FragmentBytes => Math.Clamp(DownstreamBudgetBytes / 4, 256, MaxFragmentBytes);

    private async Task WriteBudgetedAsync(AgentLink.OutgoingMessage message, AgentSession? lostOn, CancellationToken cancellationToken)
    {
        var target = this;
        while (true)
        {
            if (await target.TryWriteWithinBudgetAsync(message, lostOn, cancellationToken))
            {
                return;
            }

            target = await target.WaitForSuccessorAsync(cancellationToken);
        }
    }

    /// <summary>
    /// False when the message must go to the successor: this session is handed over, has used its budget, or its call
    /// ended (<see cref="StopWriting"/>). A numbered message counts as sent once it is on its way, even if the write
    /// fails: the link sends it again on the next session, or closes and fails what waits for it.
    /// </summary>
    /// <param name="lostOn">The session a message sent again was lost on; not written when it has gone again meanwhile.</param>
    private async Task<bool> TryWriteWithinBudgetAsync(
        AgentLink.OutgoingMessage outgoing, AgentSession? lostOn, CancellationToken cancellationToken)
    {
        var message = outgoing.Message;
        if (IsHandedOver || WritesStopped)
        {
            return false;
        }

        if (DownstreamBudgetBytes <= 0)
        {
            // A session of the link that has no budget (the agent's setting changed): it takes everything.
            await WriteWholeAsync(message, cancellationToken);
            return true;
        }

        var numbered = Link.NumbersMessages && message.BodyCase != ControllerMessage.BodyOneofCase.LinkAck;
        // The number adds a few bytes the first time.
        var size = message.CalculateSize() + MessageOverheadBytes + (numbered && message.LinkSeq == 0 ? 8 : 0);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, closed.Token);
        try
        {
            await writeLock.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException) when (IsClosed && !cancellationToken.IsCancellationRequested)
        {
            return IsHandedOver ? false : throw new AgentDisconnectedException(EnvironmentId);
        }

        try
        {
            if (full || (bytesWritten > 0 && bytesWritten + size > DownstreamBudgetBytes))
            {
                if (!full)
                {
                    full = true;
                    logger.LogDebug(
                        "Session {SessionId} of environment {EnvironmentId} has used its budget of {Budget} bytes",
                        SessionId, EnvironmentId, DownstreamBudgetBytes);
                    await writer.WriteAsync(new ControllerMessage { SessionFull = new SessionFull() }, linked.Token);
                }

                return false;
            }

            if (!numbered)
            {
                await writer.WriteAsync(message, linked.Token);
                bytesWritten += size;
                return true;
            }

            if (lostOn is not null && !Link.IsLostOn(outgoing, lostOn))
            {
                return true;
            }

            if (!Link.TrySend(outgoing, this))
            {
                return false;
            }

            bytesWritten += size;
            try
            {
                // Not the caller's token: once numbered, the message reaches the agent whether the caller waits or not.
                await writer.WriteAsync(message, closed.Token);
            }
            catch (Exception ex)
            {
                logger.LogDebug(
                    "Writing message {Seq} to session {SessionId} failed; it goes again on the next: {Reason}",
                    message.LinkSeq, SessionId, ex.Message);
            }

            return true;
        }
        catch (Exception ex) when (IsClosed && !cancellationToken.IsCancellationRequested && ex is not AgentException)
        {
            return IsHandedOver ? false : throw new AgentDisconnectedException(EnvironmentId);
        }
        finally
        {
            writeLock.Release();
        }
    }

    private async Task<AgentSession> WaitForSuccessorAsync(CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, closed.Token);
        try
        {
            return await successor.Task.WaitAsync(SuccessorTimeout, linked.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // Closed without a successor; a handover completes the task before it cancels anything.
            return successor.Task.IsCompletedSuccessfully ? successor.Task.Result : throw new AgentDisconnectedException(EnvironmentId);
        }
        catch (TimeoutException)
        {
            Close($"no new connection within {SuccessorTimeout.TotalSeconds:0} s of a full one");
            throw new AgentDisconnectedException(EnvironmentId);
        }
    }

    /// <summary>
    /// Makes this new session of the link continue <paramref name="previous"/>: it gets the requests waiting for results
    /// and the fragments in flight, and <paramref name="previous"/> passes on what is still written to it. Call before
    /// this session is registered or reads anything.
    /// </summary>
    public void TakeOver(AgentSession previous)
    {
        Link = previous.Link;
        Link.Current = this;
        if (LinkReceived is { } received)
        {
            Link.Acknowledged(received);
        }

        Interlocked.Exchange(ref previous.handedOver, 1);
        previous.successor.TrySetResult(this);
        _ = Link.ResendLost(previous, logger);
    }

    /// <summary>
    /// Whether a newer session of the link takes over within <paramref name="timeout"/>. A capped agent ends its old
    /// session right after Hello on the new one, which the aggregator may not have registered yet.
    /// </summary>
    public async Task<bool> WaitForHandOverAsync(TimeSpan timeout)
    {
        if (LinkId.Length == 0)
        {
            return false;
        }

        try
        {
            await successor.Task.WaitAsync(timeout);
            return true;
        }
        catch (Exception ex) when (ex is TimeoutException or OperationCanceledException)
        {
            return false;
        }
    }

    private async Task WriteWholeAsync(ControllerMessage message, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, closed.Token);
        try
        {
            await writeLock.WaitAsync(linked.Token);
        }
        catch (OperationCanceledException) when (IsClosed && !cancellationToken.IsCancellationRequested)
        {
            throw new AgentDisconnectedException(EnvironmentId);
        }

        try
        {
            await writer.WriteAsync(message, linked.Token);
        }
        catch (Exception ex) when (IsClosed && !cancellationToken.IsCancellationRequested && ex is not AgentException)
        {
            // Writing to a call that has already ended throws; for the caller it means the agent is gone.
            throw new AgentDisconnectedException(EnvironmentId);
        }
        finally
        {
            writeLock.Release();
        }
    }

    /// <summary>Called for every message from the agent.</summary>
    public void RecordActivity(DateTimeOffset now)
    {
        if (now > LastMessageAt)
        {
            LastMessageAt = now;
        }
    }

    /// <summary>Passes an output line to the request it belongs to. Lines of finished requests are dropped.</summary>
    public void ReportProgress(CommandProgress progress)
    {
        if (pending.TryGetValue(progress.RequestId, out var request) && request.OnProgress is { } onProgress)
        {
            onProgress(progress.Line);
        }
    }

    /// <summary>Passes container log lines to the request they belong to. Batches of finished requests are dropped.</summary>
    public void ReportLogs(LogBatch batch)
    {
        if (pending.TryGetValue(batch.RequestId, out var request) && request.OnLogs is { } onLogs)
        {
            onLogs(batch);
        }
    }

    /// <summary>Completes the request the result belongs to. Late results of timed-out requests are dropped.</summary>
    public void Complete(CommandResult result)
    {
        if (pending.TryRemove(result.RequestId, out var request))
        {
            request.Completion.TrySetResult(result);
        }
        else
        {
            logger.LogDebug(
                "Dropping result for unknown or expired request {RequestId} from environment {EnvironmentId}",
                result.RequestId, EnvironmentId);
        }
    }

    /// <summary>
    /// Closes the session: every waiting request fails with <see cref="AgentDisconnectedException"/>, unless the session
    /// was handed over, and then they wait on in its successor.
    /// </summary>
    public void Close(string reason)
    {
        if (Interlocked.Exchange(ref closing, 1) != 0)
        {
            return;
        }

        if (IsHandedOver)
        {
            logger.LogDebug(
                "Agent session {SessionId} of environment {EnvironmentId} ended after its handover: {Reason}", SessionId, EnvironmentId, reason);
            closed.Cancel();
            return;
        }

        logger.LogInformation(
            "Agent session {SessionId} of environment {EnvironmentId} closed: {Reason}", SessionId, EnvironmentId, reason);
        closed.Cancel();
        successor.TrySetCanceled();
        Link.GiveUp();
        Link.AbortTerminals();

        foreach (var (requestId, request) in pending)
        {
            if (pending.TryRemove(requestId, out _))
            {
                request.Completion.TrySetException(new AgentDisconnectedException(EnvironmentId));
            }
        }
    }

    /// <summary>
    /// Best effort: a CancelRequest gets no result, and when it cannot be sent the connection is gone,
    /// which cancels the agent's commands anyway.
    /// </summary>
    private async Task CancelOnAgentAsync(string requestId)
    {
        if (Volatile.Read(ref closing) != 0 && !IsHandedOver)
        {
            return;
        }

        using var timeout = new CancellationTokenSource(CancelWriteTimeout);
        try
        {
            await WriteAsync(
                new ControllerMessage
                {
                    RequestId = Guid.NewGuid().ToString("N"),
                    CancelRequest = new CancelRequest { TargetRequestId = requestId },
                },
                timeout.Token);
            logger.LogInformation("Asked environment {EnvironmentId} to cancel request {RequestId}", EnvironmentId, requestId);
        }
        catch (Exception ex)
        {
            // Whatever the reason, the caller must get its own error (timeout or cancellation), not this one.
            logger.LogDebug("Could not cancel request {RequestId} on environment {EnvironmentId}: {Reason}", requestId, EnvironmentId, ex.Message);
        }
    }
}

using System.Collections.Concurrent;
using ContainerForest.Agent.Terminals;
using ContainerForest.Contracts.Agent;
using Google.Protobuf;

namespace ContainerForest.Agent.Connection;

/// <summary>
/// Capped connections (ADR-0023): the agent's side of the link its sessions share. Messages to the aggregator go to
/// the current session while its <see cref="SessionBudget"/> lasts, in fragments when they are large, and wait for the
/// next session when it doesn't. Commands run on the link, not on a session, so a deployment carries on while the
/// sessions change under it.
/// <para>
/// A connection may still freeze under its budget, and what was written to it is then lost without an error. So every
/// message is numbered (<see cref="AgentMessage.LinkSeq"/>) and kept until the aggregator acknowledges it
/// (<see cref="LinkAck"/>); what a session ended without having acknowledged goes again on the current one. A message
/// left unacknowledged for <see cref="StallTimeout"/> marks its session as stalled, which ends it at once. An
/// aggregator that never acknowledges anything doesn't know acks: nothing is sent again then.
/// </para>
/// <para>
/// The aggregator numbers its messages too (<see cref="ControllerMessage.LinkSeq"/>): the link handles them in order and
/// acknowledges them, so a command or a terminal's input that a frozen connection swallowed comes again.
/// </para>
/// </summary>
/// <param name="sessionBytes">The budget of each session's connection, <see cref="Configuration.ConnectionOptions.SessionBytes"/>.</param>
/// <param name="stopping">The agent's shutdown, which cancels the link's commands too.</param>
public sealed partial class AgentLink(int sessionBytes, CancellationToken stopping, ILogger logger, TimeProvider? timeProvider = null)
    : IAgentMessageWriter
{
    /// <summary>How long a message may wait for its ack on the current session before the session counts as stalled.</summary>
    public static readonly TimeSpan StallTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// How often a quiet link with an open terminal is probed: without a message of the agent's to acknowledge, a frozen
    /// connection would swallow what the user types unnoticed.
    /// </summary>
    public static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(2);

    /// <summary>How long the link collects messages from the aggregator before it acknowledges them.</summary>
    public static readonly TimeSpan AckDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>How long writing an ack may wait for a session with room; the next Hello says the same.</summary>
    public static readonly TimeSpan AckWriteTimeout = TimeSpan.FromSeconds(30);

    /// <summary>How long a replaced or ended session's messages may still wait for their ack before they go again.</summary>
    public static readonly TimeSpan AckGrace = TimeSpan.FromSeconds(2);

    /// <summary>The most bytes kept for sending again; past it the oldest are given up on.</summary>
    public const int MaxUnacknowledgedBytes = 1024 * 1024;

    /// <summary>The most data in one fragment.</summary>
    public const int MaxFragmentBytes = 2048;

    /// <summary>What gRPC, HTTP/2 and TLS add to each message on the wire.</summary>
    public const int MessageOverheadBytes = 40;

    /// <summary>The largest message the aggregator may send in fragments: a deployment bundle with its files.</summary>
    public const int MaxFragmentedMessageBytes = 64 * 1024 * 1024;

    /// <summary>What a connection costs before its first message, until one has been measured: a full TLS handshake.</summary>
    public const int FirstConnectionFixedBytes = 7000;

    private readonly FragmentSplitter splitter = new();
    private readonly LinkInbox<ControllerMessage> inbox = new(m => m.LinkSeq);
    private int ackScheduled;
    private readonly FragmentAssembler<ControllerMessage> incoming = new(ControllerMessage.Parser, MaxFragmentedMessageBytes);
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly Lock gate = new();
    private Attached? current;
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentDictionary<Task, byte> running = new();
    private readonly ConcurrentDictionary<string, LinkTerminalCall> terminals = new(StringComparer.Ordinal);
    private CancellationTokenSource commands = CancellationTokenSource.CreateLinkedTokenSource(stopping);
    private long fixedBytes = FirstConnectionFixedBytes;
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;

    // Guarded by gate: the numbered messages the aggregator has not acknowledged yet, oldest first.
    private readonly LinkedList<Unacknowledged> unacknowledged = new();
    private long unacknowledgedBytes;
    private ulong lastSeq;
    private long lastNumberedAt;
    private bool acksSeen;
    private TaskCompletionSource ackChanged = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentDictionary<Task, byte> resending = new();

    /// <summary>Whether the aggregator acknowledges messages, so the link sends again what a session lost.</summary>
    public bool AcksSeen
    {
        get
        {
            lock (gate)
            {
                return acksSeen;
            }
        }
    }

    /// <summary>For Hello (<see cref="Hello.LinkAcked"/>): nothing numbered up to this will be sent again.</summary>
    public ulong Settled
    {
        get
        {
            lock (gate)
            {
                return unacknowledged.First is { } oldest ? oldest.Value.Seq - 1 : lastSeq;
            }
        }
    }

    /// <summary>For Hello (<see cref="Hello.LinkReceived"/>): the aggregator's messages handled so far.</summary>
    public ulong Received => inbox.Received;

    /// <summary>Numbered messages not acknowledged yet.</summary>
    public int UnacknowledgedCount
    {
        get
        {
            lock (gate)
            {
                return unacknowledged.Count;
            }
        }
    }

    /// <summary>Random per agent process; sent in every Hello, so the aggregator knows the sessions belong together.</summary>
    public string Id { get; } = Guid.NewGuid().ToString("N");

    /// <summary>Commands run with this token; it is cancelled when the link is lost (<see cref="Lost"/>).</summary>
    public CancellationToken Commands
    {
        get
        {
            lock (gate)
            {
                return commands.Token;
            }
        }
    }

    // What a session has left after the TLS handshake, Hello and a safety margin.
    private int Remaining => Math.Max(0, sessionBytes - (int)Interlocked.Read(ref fixedBytes) - SessionBudget.SafetyMarginBytes);

    private int FragmentBytes => Math.Clamp(Remaining / 4, 256, MaxFragmentBytes);

    /// <summary>A budget for a new session on a connection <paramref name="meter"/> counts.</summary>
    public SessionBudget CreateBudget(ConnectionMeter meter) => new(meter, sessionBytes, Math.Max(1024, Remaining * 2 / 5));

    /// <summary>Makes the session the one messages go to, once its Hello is out. Disposing the result detaches it.</summary>
    public IDisposable Attach(IAgentMessageWriter writer, SessionBudget budget)
    {
        Interlocked.Exchange(ref fixedBytes, budget.Meter.Total);
        budget.Start();
        var attached = new Attached(writer, budget);
        if (Switch(attached) is { } replaced)
        {
            // Not only once it has ended: a frozen session takes GracefulRetireTimeout to end, and until its messages
            // arrive the aggregator holds back every later one.
            Ended(replaced);
        }

        return new Detachment(this, attached);
    }

    /// <summary>
    /// Handles a message from the aggregator: the link's own here, a command with <paramref name="run"/>, whole or once
    /// its last fragment has come. Numbered messages are handled once each and in order; an early one waits for those
    /// before it. <see cref="SessionFull"/> asks <paramref name="budget"/>'s session to make way for the next.
    /// </summary>
    public void Receive(ControllerMessage message, SessionBudget budget, Action<ControllerMessage> run)
    {
        switch (message.BodyCase)
        {
            case ControllerMessage.BodyOneofCase.SessionFull:
                budget.RequestRotation();
                return;
            case ControllerMessage.BodyOneofCase.LinkAck:
                budget.MarkAcknowledged();
                Acknowledge(message.LinkAck.Received);
                inbox.Settle(message.LinkAck.Settled, m => Handle(m, run));
                return;
        }

        if (message.LinkSeq == 0)
        {
            Handle(message, run);
            return;
        }

        inbox.Accept(message, m => Handle(m, run));
        ScheduleAck();
    }

    private void Handle(ControllerMessage message, Action<ControllerMessage> run)
    {
        if (message.BodyCase == ControllerMessage.BodyOneofCase.Fragment)
        {
            ControllerMessage? whole;
            try
            {
                whole = incoming.Add(message.Fragment);
            }
            catch (InvalidDataException ex)
            {
                LogFragmentDropped(ex.Message);
                return;
            }

            if (whole is null)
            {
                return;
            }

            if (whole.BodyCase is ControllerMessage.BodyOneofCase.Fragment or ControllerMessage.BodyOneofCase.SessionFull
                or ControllerMessage.BodyOneofCase.LinkAck)
            {
                LogFragmentDropped($"a {whole.BodyCase} came in fragments");
                return;
            }

            message = whole;
        }

        if (message.BodyCase == ControllerMessage.BodyOneofCase.TerminalDown)
        {
            DeliverToTerminal(message.TerminalDown);
        }
        else
        {
            run(message);
        }
    }

    // One ack for what comes within AckDelay; a message that comes while it is on its way gets the next one.
    private void ScheduleAck()
    {
        if (Interlocked.Exchange(ref ackScheduled, 1) == 0)
        {
            Track(AckAsync());
        }
    }

    private async Task AckAsync()
    {
        try
        {
            await Task.Delay(AckDelay, time, stopping);
            Volatile.Write(ref ackScheduled, 0);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            timeout.CancelAfter(AckWriteTimeout);
            await WritePieceAsync(
                new Unacknowledged(new AgentMessage { LinkAck = new LinkAck { Received = Received } }), timeout.Token);
        }
        catch (OperationCanceledException)
        {
            // Stopping, or no session for a while: the next Hello says what was received.
        }
    }

    /// <summary>
    /// With a terminal open, sends a numbered heartbeat when nothing else has waited for an ack within
    /// <see cref="ProbeInterval"/>, so <see cref="CheckStalled"/> notices a frozen connection within seconds.
    /// </summary>
    public void Probe()
    {
        if (terminals.IsEmpty)
        {
            return;
        }

        lock (gate)
        {
            if (!acksSeen || unacknowledged.Count > 0 || current is null || time.GetElapsedTime(lastNumberedAt) < ProbeInterval)
            {
                return;
            }

            // One at a time, also while this one waits for a session with room.
            lastNumberedAt = time.GetTimestamp();
        }

        Track(ProbeAsync());
    }

    private async Task ProbeAsync()
    {
        try
        {
            await WriteAsync(new AgentMessage { Heartbeat = new Heartbeat() }, stopping);
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    /// <summary>
    /// A terminal session on the link instead of on a Terminal call (ADR-0023). It lives until either side ends it or
    /// the link is lost; <see cref="Commands"/> is its session token.
    /// </summary>
    public TerminalCallHandle OpenTerminal(string sessionId)
    {
        var call = new LinkTerminalCall(this, sessionId);
        if (!terminals.TryAdd(sessionId, call))
        {
            throw new InvalidOperationException($"Terminal session {sessionId} is already open.");
        }

        return new TerminalCallHandle(call, Commands);
    }

    /// <summary>Terminal sessions open on the link.</summary>
    public int OpenTerminals => terminals.Count;

    internal void ForgetTerminal(LinkTerminalCall call) =>
        terminals.TryRemove(new KeyValuePair<string, LinkTerminalCall>(call.SessionId, call));

    private void DeliverToTerminal(LinkTerminalDown frame)
    {
        if (terminals.TryGetValue(frame.SessionId, out var call))
        {
            call.Deliver(frame.Message, frame.End);
        }
        else if (!frame.End)
        {
            // Someone still types into a session that is gone here: say so, or their terminal just stops responding.
            Track(LinkTerminalCall.SendEndAsync(this, frame.SessionId));
        }
    }

    /// <summary>
    /// The current session broke instead of being replaced: the commands still running are cancelled and the terminals
    /// end. The aggregator may keep the link for its next session (<see cref="Hello.LinkReportsLost"/>), so both tell it
    /// there: a command with its result, a terminal with its end.
    /// </summary>
    public void Lost()
    {
        CancellationTokenSource lost;
        lock (gate)
        {
            lost = commands;
            commands = CancellationTokenSource.CreateLinkedTokenSource(stopping);
        }

        // Not disposed: running commands may still register on its token.
        lost.Cancel();
        foreach (var terminal in terminals.Values)
        {
            terminal.Abort();
        }
    }

    /// <summary>Keeps a command's task, so the agent waits for it when it stops.</summary>
    public void Track(Task command)
    {
        running[command] = 0;
        _ = command.ContinueWith(t => running.TryRemove(t, out _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>Completes when the commands running now, and the sending again of what ended sessions lost, have ended.</summary>
    public Task DrainAsync() => Task.WhenAll(running.Keys.Concat(resending.Keys));

    /// <summary>The aggregator has handled everything numbered up to <paramref name="received"/>.</summary>
    public void Acknowledge(ulong received)
    {
        TaskCompletionSource signal;
        lock (gate)
        {
            acksSeen = true;
            while (unacknowledged.First is { } oldest && oldest.Value.Seq <= received)
            {
                unacknowledgedBytes -= oldest.Value.Size;
                unacknowledged.RemoveFirst();
            }

            signal = ackChanged;
            ackChanged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        signal.TrySetResult();
    }

    /// <summary>
    /// Marks <paramref name="budget"/>'s session as stalled when a message written on it has waited longer than
    /// <see cref="StallTimeout"/> for its ack: its connection froze, and only the next session gets the message through.
    /// </summary>
    public bool CheckStalled(SessionBudget budget)
    {
        lock (gate)
        {
            if (!acksSeen)
            {
                return false;
            }

            var now = time.GetTimestamp();
            foreach (var message in unacknowledged)
            {
                if (ReferenceEquals(message.SentOn?.Budget, budget) && time.GetElapsedTime(message.SentAt, now) > StallTimeout)
                {
                    LogStalled(message.Seq, StallTimeout.TotalSeconds);
                    budget.MarkStalled();
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>Writes to the current session, waiting for one with room; large messages go in fragments.</summary>
    public async Task WriteAsync(AgentMessage message, CancellationToken cancellationToken)
    {
        var pieces = splitter.Split(message, FragmentBytes);
        if (pieces is null)
        {
            await WritePieceAsync(new Unacknowledged(message), cancellationToken);
            return;
        }

        foreach (var piece in pieces)
        {
            await WritePieceAsync(new Unacknowledged(new AgentMessage { Fragment = piece }), cancellationToken);
        }
    }

    /// <summary>
    /// Writes a piece to the current session, waiting for one with room. The first write numbers it and keeps it until
    /// its ack, except a <see cref="LinkAck"/>. <paramref name="lostOn"/> is the session a message sent again was lost
    /// on: when something else has sent it again meanwhile, nothing is written.
    /// </summary>
    private async Task WritePieceAsync(Unacknowledged piece, CancellationToken cancellationToken, Attached? lostOn = null)
    {
        // The number adds a few bytes the first time.
        var size = piece.Message.CalculateSize() + MessageOverheadBytes + (piece.Seq == 0 ? 10 : 0);
        while (true)
        {
            Attached? target;
            Task change;
            lock (gate)
            {
                target = current;
                change = changed.Task;
            }

            if (target is null || target.Budget.IsSpent)
            {
                await change.WaitAsync(cancellationToken);
                continue;
            }

            await writeLock.WaitAsync(cancellationToken);
            try
            {
                if (!ReferenceEquals(Volatile.Read(ref current), target))
                {
                    continue;
                }

                if (!target.Budget.TryReserve(size))
                {
                    target.Budget.RequestRotation();
                    continue;
                }

                if (lostOn is not null && !IsLostOn(piece, lostOn))
                {
                    // Acknowledged or sent again meanwhile.
                    return;
                }

                if (piece.Message.BodyCase != AgentMessage.BodyOneofCase.LinkAck)
                {
                    Number(piece, target);
                }

                try
                {
                    await target.Writer.WriteAsync(piece.Message, cancellationToken);
                    return;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    // The session broke: the next one gets the message. A fragment the aggregator did get after all
                    // comes again and is skipped as a duplicate.
                    LogWriteFailed(ex.Message);
                    lostOn = lostOn is null ? null : target;
                    target.Budget.RequestRotation();
                }
            }
            finally
            {
                writeLock.Release();
            }
        }
    }

    // Under writeLock, so the numbers go out in order on each session.
    private void Number(Unacknowledged piece, Attached target)
    {
        lock (gate)
        {
            piece.SentOn = target;
            piece.SentAt = time.GetTimestamp();
            lastNumberedAt = piece.SentAt;
            if (piece.Seq != 0)
            {
                return;
            }

            piece.Seq = ++lastSeq;
            piece.Message.LinkSeq = piece.Seq;
            piece.Size = piece.Message.CalculateSize();
            unacknowledged.AddLast(piece);
            unacknowledgedBytes += piece.Size;
            while (unacknowledgedBytes > MaxUnacknowledgedBytes && unacknowledged.First is { } oldest && oldest.Value != piece)
            {
                if (acksSeen)
                {
                    LogGivenUp(oldest.Value.Seq);
                }

                unacknowledgedBytes -= oldest.Value.Size;
                unacknowledged.RemoveFirst();
            }
        }
    }

    private bool IsLostOn(Unacknowledged piece, Attached session)
    {
        lock (gate)
        {
            return ReferenceEquals(piece.SentOn, session) && unacknowledged.Contains(piece);
        }
    }

    /// <summary>
    /// <paramref name="ended"/>'s session is replaced or over: once its messages have had <see cref="AckGrace"/> for their ack (none,
    /// when it stalled), those still without one go again on the current session.
    /// </summary>
    private void Ended(Attached ended)
    {
        var resend = ResendAsync(ended);
        resending[resend] = 0;
        _ = resend.ContinueWith(t => resending.TryRemove(t, out _), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task ResendAsync(Attached ended)
    {
        try
        {
            // A stalled session gets no grace: nothing more comes over it.
            var graceOver = ended.Budget.Stalled ? Task.CompletedTask : Task.Delay(AckGrace, time, stopping);
            while (true)
            {
                Task change;
                lock (gate)
                {
                    if (!acksSeen || !unacknowledged.Any(m => ReferenceEquals(m.SentOn, ended)))
                    {
                        return;
                    }

                    change = ackChanged.Task;
                }

                if (graceOver.IsCompleted)
                {
                    break;
                }

                await Task.WhenAny(change, graceOver);
                stopping.ThrowIfCancellationRequested();
            }

            List<Unacknowledged> lost;
            lock (gate)
            {
                lost = unacknowledged.Where(m => ReferenceEquals(m.SentOn, ended)).ToList();
            }

            if (lost.Count == 0)
            {
                return;
            }

            LogResending(lost.Count, lost[0].Seq);
            foreach (var piece in lost)
            {
                await WritePieceAsync(piece, stopping, ended);
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested)
        {
        }
    }

    /// <summary>Returns the session <paramref name="next"/> replaced, if any.</summary>
    private Attached? Switch(Attached? next, Attached? expected = null, bool onlyIfExpected = false)
    {
        Attached? replaced;
        TaskCompletionSource signal;
        lock (gate)
        {
            if (onlyIfExpected && !ReferenceEquals(current, expected))
            {
                return null;
            }

            replaced = current;
            current = next;
            signal = changed;
            changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        signal.TrySetResult();
        return replaced;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropping a fragmented message from the aggregator: {Reason}")]
    private partial void LogFragmentDropped(string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Writing to the session failed, moving on to the next: {Reason}")]
    private partial void LogWriteFailed(string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Message {Seq} has waited {Seconds:0} s for its ack: the connection froze, moving on to the next session")]
    private partial void LogStalled(ulong seq, double seconds);

    [LoggerMessage(Level = LogLevel.Information, Message = "Sending {Count} message(s) from {Seq} on again: their session ended before the aggregator acknowledged them")]
    private partial void LogResending(int count, ulong seq);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Giving up on message {Seq}: too much is waiting for an ack")]
    private partial void LogGivenUp(ulong seq);

    private sealed record Attached(IAgentMessageWriter Writer, SessionBudget Budget);

    /// <summary>A message for the aggregator, numbered once it is first written.</summary>
    private sealed class Unacknowledged(AgentMessage message)
    {
        public AgentMessage Message { get; } = message;

        public ulong Seq { get; set; }

        public int Size { get; set; }

        public Attached? SentOn { get; set; }

        public long SentAt { get; set; }
    }

    private sealed class Detachment(AgentLink link, Attached attached) : IDisposable
    {
        public void Dispose()
        {
            link.Switch(null, attached, onlyIfExpected: true);
            link.Ended(attached);
        }
    }
}

/// <summary>
/// How much one capped session may still carry (ADR-0023). Its connection's bytes in both directions, TLS included,
/// stay below the session's budget, with room left for what the aggregator may still send on it.
/// </summary>
public sealed class SessionBudget(ConnectionMeter meter, int sessionBytes, int downstreamBudgetBytes)
{
    /// <summary>Kept free of everything counted: pings, window updates and what the estimates miss.</summary>
    public const int SafetyMarginBytes = 1024;

    private readonly TaskCompletionSource rotation = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private long readAtStart;
    private int reservations;

    public ConnectionMeter Meter => meter;

    /// <summary>Sent in Hello: what the aggregator may write on the session.</summary>
    public int DownstreamBudgetBytes => downstreamBudgetBytes;

    /// <summary>Completes when the session should make way for the next one.</summary>
    public Task RotationRequested => rotation.Task;

    public bool IsSpent => rotation.Task.IsCompleted;

    /// <summary>A message on the session went unacknowledged too long: it ends at once instead of gracefully.</summary>
    public bool Stalled => Volatile.Read(ref stalled);

    private bool stalled;

    private readonly TaskCompletionSource acknowledged = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Completes with the first <see cref="LinkAck"/> on the session. The aggregator sends one right after it has
    /// registered the session's Hello, so from then on the link belongs to this session there.
    /// </summary>
    public Task Acknowledged => acknowledged.Task;

    public void MarkAcknowledged() => acknowledged.TrySetResult();

    public void MarkStalled()
    {
        Volatile.Write(ref stalled, true);
        RequestRotation();
    }

    // What the aggregator may still send, as the agent sees it on the wire.
    private long DownstreamReserve => Math.Max(0, downstreamBudgetBytes - (meter.Read - Interlocked.Read(ref readAtStart)));

    /// <summary>Called once Hello is out: the aggregator's budget starts now.</summary>
    public void Start() => Interlocked.Exchange(ref readAtStart, meter.Read);

    /// <summary>
    /// Whether a message of <paramref name="size"/> bytes still fits. The first one always does, or a budget smaller
    /// than a connection's own cost would never send anything.
    /// </summary>
    public bool TryReserve(int size)
    {
        if (IsSpent)
        {
            return false;
        }

        var fits = meter.Total + size + DownstreamReserve <= sessionBytes - SafetyMarginBytes;
        if (!fits && Volatile.Read(ref reservations) > 0)
        {
            return false;
        }

        Interlocked.Increment(ref reservations);
        return true;
    }

    /// <summary>Asks for the next session once the connection has nothing left, also when nothing is written.</summary>
    public void Check()
    {
        if (meter.Total + DownstreamReserve > sessionBytes - SafetyMarginBytes)
        {
            RequestRotation();
        }
    }

    public void RequestRotation() => rotation.TrySetResult();
}

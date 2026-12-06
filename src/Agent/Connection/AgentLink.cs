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
/// </summary>
/// <param name="sessionBytes">The budget of each session's connection, <see cref="Configuration.ConnectionOptions.SessionBytes"/>.</param>
/// <param name="stopping">The agent's shutdown, which cancels the link's commands too.</param>
public sealed partial class AgentLink(int sessionBytes, CancellationToken stopping, ILogger logger) : IAgentMessageWriter
{
    /// <summary>The most data in one fragment.</summary>
    public const int MaxFragmentBytes = 2048;

    /// <summary>What gRPC, HTTP/2 and TLS add to each message on the wire.</summary>
    public const int MessageOverheadBytes = 40;

    /// <summary>The largest message the aggregator may send in fragments: a deployment bundle with its files.</summary>
    public const int MaxFragmentedMessageBytes = 64 * 1024 * 1024;

    /// <summary>What a connection costs before its first message, until one has been measured: a full TLS handshake.</summary>
    public const int FirstConnectionFixedBytes = 7000;

    private readonly FragmentSplitter splitter = new();
    private readonly FragmentAssembler<ControllerMessage> incoming = new(ControllerMessage.Parser, MaxFragmentedMessageBytes);
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly Lock gate = new();
    private Attached? current;
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ConcurrentDictionary<Task, byte> running = new();
    private readonly ConcurrentDictionary<string, LinkTerminalCall> terminals = new(StringComparer.Ordinal);
    private CancellationTokenSource commands = CancellationTokenSource.CreateLinkedTokenSource(stopping);
    private long fixedBytes = FirstConnectionFixedBytes;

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
        Switch(attached);
        return new Detachment(this, attached);
    }

    /// <summary>
    /// Handles the link's own messages from the aggregator and returns the commands: a whole one, or one whose last
    /// fragment has come. <see cref="SessionFull"/> asks <paramref name="budget"/>'s session to make way for the next.
    /// </summary>
    public ControllerMessage? Receive(ControllerMessage message, SessionBudget budget)
    {
        switch (message.BodyCase)
        {
            case ControllerMessage.BodyOneofCase.SessionFull:
                budget.RequestRotation();
                return null;
            case ControllerMessage.BodyOneofCase.Fragment:
                ControllerMessage? whole;
                try
                {
                    whole = incoming.Add(message.Fragment);
                }
                catch (InvalidDataException ex)
                {
                    LogFragmentDropped(ex.Message);
                    return null;
                }

                if (whole?.BodyCase is ControllerMessage.BodyOneofCase.Fragment or ControllerMessage.BodyOneofCase.SessionFull)
                {
                    LogFragmentDropped($"a {whole.BodyCase} came in fragments");
                    return null;
                }

                return whole?.BodyCase == ControllerMessage.BodyOneofCase.TerminalDown ? DeliverToTerminal(whole.TerminalDown) : whole;
            case ControllerMessage.BodyOneofCase.TerminalDown:
                return DeliverToTerminal(message.TerminalDown);
            default:
                return message;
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

    private ControllerMessage? DeliverToTerminal(LinkTerminalDown frame)
    {
        if (terminals.TryGetValue(frame.SessionId, out var call))
        {
            call.Deliver(frame.Message, frame.End);
        }

        return null;
    }

    /// <summary>
    /// The current session broke instead of being replaced: the aggregator has failed the requests it waited for, so
    /// the commands still running are cancelled.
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

    /// <summary>Completes when the commands running now have ended.</summary>
    public Task DrainAsync() => Task.WhenAll(running.Keys);

    /// <summary>Writes to the current session, waiting for one with room; large messages go in fragments.</summary>
    public async Task WriteAsync(AgentMessage message, CancellationToken cancellationToken)
    {
        var pieces = splitter.Split(message, FragmentBytes);
        if (pieces is null)
        {
            await WritePieceAsync(message, cancellationToken);
            return;
        }

        foreach (var piece in pieces)
        {
            await WritePieceAsync(new AgentMessage { Fragment = piece }, cancellationToken);
        }
    }

    private async Task WritePieceAsync(AgentMessage message, CancellationToken cancellationToken)
    {
        var size = message.CalculateSize() + MessageOverheadBytes;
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

                try
                {
                    await target.Writer.WriteAsync(message, cancellationToken);
                    return;
                }
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    // The session broke: the next one gets the message. A fragment the aggregator did get after all
                    // comes again and is skipped as a duplicate.
                    LogWriteFailed(ex.Message);
                    target.Budget.RequestRotation();
                }
            }
            finally
            {
                writeLock.Release();
            }
        }
    }

    private void Switch(Attached? next, Attached? expected = null, bool onlyIfExpected = false)
    {
        TaskCompletionSource signal;
        lock (gate)
        {
            if (onlyIfExpected && !ReferenceEquals(current, expected))
            {
                return;
            }

            current = next;
            signal = changed;
            changed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        signal.TrySetResult();
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Dropping a fragmented message from the aggregator: {Reason}")]
    private partial void LogFragmentDropped(string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Writing to the session failed, moving on to the next: {Reason}")]
    private partial void LogWriteFailed(string reason);

    private sealed record Attached(IAgentMessageWriter Writer, SessionBudget Budget);

    private sealed class Detachment(AgentLink link, Attached attached) : IDisposable
    {
        public void Dispose() => link.Switch(null, attached, onlyIfExpected: true);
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

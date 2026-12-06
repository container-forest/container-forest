using System.Collections.Concurrent;
using ContainerForest.Contracts.Agent;
using Microsoft.Extensions.Logging;

namespace ContainerForest.Aggregator.Infrastructure.Agents;

/// <summary>
/// What the sessions of one agent process share (ADR-0023): the requests waiting for results and the fragments in
/// flight, and the terminal sessions on it. A session whose Hello names the link of the environment's current session takes it over, so a request sent
/// on one session can get its result on the next. An agent without a link id gets a link of its own per session.
/// <para>
/// An agent with acks (<see cref="Hello.LinkAcks"/>) numbers its messages: the link handles them in that order,
/// whichever session they come on, skips repeats, and acknowledges them (<see cref="LinkAck"/>) so the agent can send
/// again what a frozen connection lost.
/// </para>
/// </summary>
public sealed class AgentLink(string id)
{
    /// <summary>How long the link collects messages before it acknowledges them.</summary>
    public static readonly TimeSpan AckDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>How long writing an ack may wait for the link's session.</summary>
    public static readonly TimeSpan AckWriteTimeout = TimeSpan.FromSeconds(30);

    /// <summary>The most messages held for a gap before them to fill; past that, newer ones wait to be sent again.</summary>
    public const int MaxEarlyMessages = 4096;

    private readonly Lock order = new();
    private readonly SortedDictionary<ulong, AgentMessage> early = [];
    private ulong received;
    private int ackScheduled;

    /// <summary>The largest message the agent may send in fragments, as gRPC's default for a whole one.</summary>
    public const int MaxFragmentedMessageBytes = 4 * 1024 * 1024;

    /// <summary>Empty for an agent without links.</summary>
    public string Id { get; } = id;

    internal ConcurrentDictionary<string, PendingRequest> Pending { get; } = new();

    /// <summary>Joins the agent's fragments, whichever session of the link they come on.</summary>
    public FragmentAssembler<AgentMessage> Incoming { get; } = new(AgentMessage.Parser, MaxFragmentedMessageBytes);

    /// <summary>Cuts the aggregator's messages to the agent, numbering them across the link's sessions.</summary>
    public FragmentSplitter Outgoing { get; } = new();

    /// <summary>The link's newest session: where its terminals write.</summary>
    public AgentSession? Current
    {
        get => Volatile.Read(ref current);
        internal set => Volatile.Write(ref current, value);
    }

    private AgentSession? current;
    private readonly ConcurrentDictionary<string, LinkTerminal> terminals = new(StringComparer.Ordinal);

    /// <summary>Terminal sessions open on the link.</summary>
    public int OpenTerminals => terminals.Count;

    /// <summary>Adds a terminal session the agent has claimed; false when one with its id is open already.</summary>
    public bool AddTerminal(LinkTerminal terminal) => terminals.TryAdd(terminal.SessionId, terminal);

    public LinkTerminal? FindTerminal(string sessionId) => terminals.GetValueOrDefault(sessionId);

    internal void ForgetTerminal(LinkTerminal terminal) =>
        terminals.TryRemove(new KeyValuePair<string, LinkTerminal>(terminal.SessionId, terminal));

    /// <summary>The link is lost: its terminal sessions end without an exit, as when a Terminal call breaks.</summary>
    internal void AbortTerminals()
    {
        foreach (var terminal in terminals.Values)
        {
            terminal.Abort();
        }
    }

    /// <summary>Everything numbered up to this has been handled.</summary>
    public ulong Received
    {
        get
        {
            lock (order)
            {
                return received;
            }
        }
    }

    /// <summary>
    /// Hands a numbered message, and those it was the gap before, to <paramref name="handle"/> in order. A repeat is
    /// skipped; one that comes early waits for the gap. Runs <paramref name="handle"/> under the link's lock, so
    /// messages of two sessions are never handled at once or out of order.
    /// </summary>
    public void Accept(AgentMessage message, Action<AgentMessage> handle)
    {
        lock (order)
        {
            var seq = message.LinkSeq;
            if (seq <= received)
            {
                return;
            }

            if (seq != received + 1)
            {
                if (early.Count < MaxEarlyMessages)
                {
                    early.TryAdd(seq, message);
                }

                return;
            }

            received = seq;
            handle(message);
            HandleEarly(handle);
        }
    }

    /// <summary>
    /// From a session's Hello: the agent sends nothing up to <paramref name="settled"/> again, so the link no longer
    /// waits for it and handles what came early after it.
    /// </summary>
    public void Settle(ulong settled, Action<AgentMessage> handle)
    {
        lock (order)
        {
            if (settled <= received)
            {
                return;
            }

            received = settled;
            foreach (var seq in early.Keys.TakeWhile(s => s <= settled).ToList())
            {
                early.Remove(seq);
            }

            HandleEarly(handle);
        }
    }

    private void HandleEarly(Action<AgentMessage> handle)
    {
        while (early.Remove(received + 1, out var next))
        {
            received++;
            handle(next);
        }
    }

    /// <summary>Acknowledges what the link has handled after <see cref="AckDelay"/>, unless an ack is on its way already.</summary>
    public void ScheduleAck(ILogger logger)
    {
        if (Interlocked.Exchange(ref ackScheduled, 1) == 0)
        {
            _ = AckAsync(AckDelay, logger);
        }
    }

    /// <summary>Acknowledges what the link has handled now, on its newest session.</summary>
    public Task AcknowledgeNowAsync(ILogger logger) => AckAsync(TimeSpan.Zero, logger);

    private async Task AckAsync(TimeSpan delay, ILogger logger)
    {
        try
        {
            if (delay > TimeSpan.Zero)
            {
                await Task.Delay(delay);
                // Messages from now on need another ack.
                Volatile.Write(ref ackScheduled, 0);
            }

            if (Current is not { } session)
            {
                return;
            }

            using var timeout = new CancellationTokenSource(AckWriteTimeout);
            await session.WriteAsync(new ControllerMessage { LinkAck = new LinkAck { Received = Received } }, timeout.Token);
        }
        catch (Exception ex)
        {
            // The link is gone, or the next session will ack it.
            logger.LogDebug("Could not acknowledge the messages of link {LinkId}: {Reason}", Id, ex.Message);
        }
    }

    internal sealed record PendingRequest(
        TaskCompletionSource<CommandResult> Completion, Action<string>? OnProgress, Action<LogBatch>? OnLogs);
}

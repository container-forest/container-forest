using System.Collections.Concurrent;
using System.Diagnostics;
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
/// again what a frozen connection lost. For an agent with <see cref="Hello.LinkDownAcks"/> the link does the same in the
/// other direction.
/// </para>
/// </summary>
public sealed class AgentLink(string id)
{
    /// <summary>How long the link collects messages before it acknowledges them.</summary>
    public static readonly TimeSpan AckDelay = TimeSpan.FromMilliseconds(500);

    /// <summary>How long writing an ack may wait for the link's session.</summary>
    public static readonly TimeSpan AckWriteTimeout = TimeSpan.FromSeconds(30);

    /// <summary>How long a message on a replaced session may still wait for its ack before it goes again.</summary>
    public static readonly TimeSpan AckGrace = TimeSpan.FromSeconds(2);

    /// <summary>Past this many bytes without an ack, new messages wait: a deployment bundle may be far larger.</summary>
    public const int MaxUnacknowledgedBytes = 1024 * 1024;

    /// <summary>How far above the agent's last number a new link starts, see <see cref="StartNumbering"/>.</summary>
    public const ulong RestartGap = 1_000_000;

    private readonly LinkInbox<AgentMessage> inbox = new(m => m.LinkSeq);

    // Its own lock: the numbered messages the agent has not acknowledged yet, oldest first.
    private readonly LinkedList<OutgoingMessage> outbox = new();
    private long outboxBytes;
    private ulong lastSeq;
    private bool numbering;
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
    public ulong Received => inbox.Received;

    /// <summary>Handles a numbered message once and in order, see <see cref="LinkInbox{T}.Accept"/>.</summary>
    public void Accept(AgentMessage message, Action<AgentMessage> handle) => inbox.Accept(message, handle);

    /// <summary>
    /// From a session's Hello: the agent sends nothing up to <paramref name="settled"/> again, so the link no longer
    /// waits for it and handles what came early after it.
    /// </summary>
    public void Settle(ulong settled, Action<AgentMessage> handle) => inbox.Settle(settled, handle);

    /// <summary>The link numbers its messages to the agent and keeps them until acknowledged (<see cref="Hello.LinkDownAcks"/>).</summary>
    public bool NumbersMessages
    {
        get
        {
            lock (outbox)
            {
                return numbering;
            }
        }
    }

    /// <summary>
    /// Starts numbering messages to an agent that has handled everything up to <paramref name="linkReceived"/> of an
    /// earlier link object (this aggregator lost it, or restarted). The numbers start far above: a leftover of the
    /// earlier one still on its way must not pass for one of these. <see cref="LinkAck.Settled"/> tells the agent.
    /// </summary>
    internal void StartNumbering(ulong linkReceived)
    {
        lock (outbox)
        {
            numbering = true;
            lastSeq = linkReceived + RestartGap;
        }
    }

    /// <summary>The agent has handled everything numbered up to <paramref name="upTo"/>.</summary>
    public void Acknowledged(ulong upTo)
    {
        lock (outbox)
        {
            while (outbox.First is { } oldest && oldest.Value.Message.LinkSeq <= upTo)
            {
                outboxBytes -= oldest.Value.Message.CalculateSize();
                outbox.RemoveFirst();
            }
        }
    }

    /// <summary>Messages to the agent it has not acknowledged yet.</summary>
    public int UnacknowledgedCount
    {
        get
        {
            lock (outbox)
            {
                return outbox.Count;
            }
        }
    }

    internal bool IsOutboxFull
    {
        get
        {
            lock (outbox)
            {
                return outboxBytes > MaxUnacknowledgedBytes;
            }
        }
    }

    /// <summary>
    /// Records that <paramref name="message"/> is about to be written on <paramref name="session"/>, and numbers it the
    /// first time. False when the session has been handed over or closed: <see cref="ResendLost"/> or
    /// <see cref="GiveUp"/> may have looked already.
    /// </summary>
    internal bool TrySend(OutgoingMessage message, AgentSession session)
    {
        lock (outbox)
        {
            if (session.IsClosed)
            {
                return false;
            }

            message.SentOn = session;
            message.SentAt = Stopwatch.GetTimestamp();
            if (message.Message.LinkSeq == 0)
            {
                message.Message.LinkSeq = ++lastSeq;
                outbox.AddLast(message);
                outboxBytes += message.Message.CalculateSize();
            }

            return true;
        }
    }

    /// <summary>Whether <paramref name="message"/> still waits for its ack since it was written on <paramref name="session"/>.</summary>
    internal bool IsLostOn(OutgoingMessage message, AgentSession session)
    {
        lock (outbox)
        {
            return ReferenceEquals(message.SentOn, session) && outbox.Contains(message);
        }
    }

    /// <summary>
    /// The link is over and its requests have failed: nothing unacknowledged may reach the agent any more, or a command
    /// reported as failed would run on its next session (invariant 7).
    /// </summary>
    internal void GiveUp()
    {
        lock (outbox)
        {
            outbox.Clear();
            outboxBytes = 0;
        }
    }

    /// <summary>
    /// <paramref name="ended"/> was handed over: what the agent doesn't acknowledge within <see cref="AckGrace"/> of its
    /// writing goes again on the link's current session.
    /// </summary>
    internal async Task ResendLost(AgentSession ended, ILogger logger)
    {
        List<OutgoingMessage> waiting;
        lock (outbox)
        {
            waiting = outbox.Where(m => ReferenceEquals(m.SentOn, ended)).ToList();
        }

        try
        {
            foreach (var message in waiting)
            {
                var grace = AckGrace - Stopwatch.GetElapsedTime(message.SentAt);
                if (grace > TimeSpan.Zero && IsLostOn(message, ended))
                {
                    await Task.Delay(grace);
                }

                if (IsLostOn(message, ended) && Current is { } session)
                {
                    logger.LogDebug(
                        "Sending message {Seq} to environment {EnvironmentId} again: its session ended before the agent acknowledged it",
                        message.Message.LinkSeq, session.EnvironmentId);
                    await session.ResendAsync(message, ended);
                }
            }
        }
        catch (Exception ex)
        {
            // The link is gone, and its requests have failed with it.
            logger.LogDebug("Could not send the lost messages of link {LinkId} again: {Reason}", Id, ex.Message);
        }
    }

    private LinkAck CreateAck()
    {
        // Received first: the agent may already have more by the time this arrives, never less.
        var ack = new LinkAck { Received = Received };
        lock (outbox)
        {
            if (numbering)
            {
                ack.Settled = outbox.First is { } oldest ? oldest.Value.Message.LinkSeq - 1 : lastSeq;
            }
        }

        return ack;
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
            await session.WriteAsync(new ControllerMessage { LinkAck = CreateAck() }, timeout.Token);
        }
        catch (Exception ex)
        {
            // The link is gone, or the next session will ack it.
            logger.LogDebug("Could not acknowledge the messages of link {LinkId}: {Reason}", Id, ex.Message);
        }
    }

    /// <summary>A message to the agent, numbered and kept once it is first written.</summary>
    internal sealed class OutgoingMessage(ControllerMessage message)
    {
        public ControllerMessage Message { get; } = message;

        public AgentSession? SentOn { get; set; }

        public long SentAt { get; set; }
    }

    internal sealed record PendingRequest(
        TaskCompletionSource<CommandResult> Completion, Action<string>? OnProgress, Action<LogBatch>? OnLogs);
}

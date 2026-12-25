using System.Threading.Channels;
using ContainerForest.Agent.Connection;
using ContainerForest.Contracts.Agent;
using Microsoft.Extensions.Logging.Abstractions;

namespace ContainerForest.Agent.Tests.Connection;

/// <summary>
/// The agent's side of acks on a capped link: messages are numbered and kept until the aggregator acknowledges them, and
/// what a session ended without having acknowledged goes again on the next one.
/// </summary>
public sealed class AgentLinkAckTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly CancellationTokenSource stopping = new();
    private readonly ManualTime time = new();
    private readonly AgentLink link;

    public AgentLinkAckTests() => link = new AgentLink(100_000, stopping.Token, NullLogger.Instance, time);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        stopping.Cancel();
        stopping.Dispose();
    }

    [Fact]
    public async Task Messages_are_numbered_and_kept_until_acknowledged()
    {
        var writer = new RecordingWriter();
        using var attachment = link.Attach(writer, link.CreateBudget(new ConnectionMeter()));

        await link.WriteAsync(Progress("a"), Ct);
        await link.WriteAsync(Progress("b"), Ct);
        await link.WriteAsync(Progress("c"), Ct);
        link.Acknowledge(2);

        Assert.Equal([1ul, 2ul, 3ul], writer.Drain().Select(m => m.LinkSeq));
        Assert.Equal(1, link.UnacknowledgedCount);
        Assert.Equal(2ul, link.Settled);
        Assert.True(link.AcksSeen);
    }

    [Fact]
    public async Task What_an_ended_session_did_not_get_acknowledged_goes_again_on_the_next()
    {
        link.Acknowledge(0);
        var first = new RecordingWriter();
        var firstAttachment = link.Attach(first, link.CreateBudget(new ConnectionMeter()));
        await link.WriteAsync(Progress("a"), Ct);
        await link.WriteAsync(Progress("b"), Ct);
        link.Acknowledge(1);

        var second = new RecordingWriter();
        using var secondAttachment = link.Attach(second, link.CreateBudget(new ConnectionMeter()));
        firstAttachment.Dispose();

        var again = await second.NextAsync();
        Assert.Equal(2ul, again.LinkSeq);
        Assert.Equal("b", again.Progress.Line);
        link.Acknowledge(2);
        await link.DrainAsync().WaitAsync(Patience, Ct);
        Assert.Empty(second.Drain());
        Assert.Equal(0, link.UnacknowledgedCount);
    }

    [Fact]
    public async Task An_ack_within_the_grace_stops_the_message_going_again()
    {
        link.Acknowledge(0);
        var first = new RecordingWriter();
        var firstAttachment = link.Attach(first, link.CreateBudget(new ConnectionMeter()));
        await link.WriteAsync(Progress("a"), Ct);

        var second = new RecordingWriter();
        using var secondAttachment = link.Attach(second, link.CreateBudget(new ConnectionMeter()));
        firstAttachment.Dispose();
        link.Acknowledge(1);

        await link.DrainAsync().WaitAsync(Patience, Ct);
        Assert.Empty(second.Drain());
    }

    [Fact]
    public async Task Without_acks_from_the_aggregator_nothing_goes_again()
    {
        var first = new RecordingWriter();
        var firstAttachment = link.Attach(first, link.CreateBudget(new ConnectionMeter()));
        await link.WriteAsync(Progress("a"), Ct);

        var second = new RecordingWriter();
        using var secondAttachment = link.Attach(second, link.CreateBudget(new ConnectionMeter()));
        firstAttachment.Dispose();

        await link.DrainAsync().WaitAsync(Patience, Ct);
        Assert.Empty(second.Drain());
        Assert.False(link.AcksSeen);
    }

    [Fact]
    public async Task A_message_left_unacknowledged_stalls_its_session_which_then_sends_it_again_at_once()
    {
        link.Acknowledge(0);
        var first = new RecordingWriter();
        var budget = link.CreateBudget(new ConnectionMeter());
        var firstAttachment = link.Attach(first, budget);
        await link.WriteAsync(Progress("a"), Ct);

        time.Advance(AgentLink.StallTimeout / 2);
        Assert.False(link.CheckStalled(budget));
        time.Advance(AgentLink.StallTimeout);
        Assert.True(link.CheckStalled(budget));
        Assert.True(budget.Stalled);
        Assert.True(budget.IsSpent);

        // No grace for a stalled session: nothing more comes over it.
        var second = new RecordingWriter();
        using var secondAttachment = link.Attach(second, link.CreateBudget(new ConnectionMeter()));
        firstAttachment.Dispose();
        var again = await second.NextAsync().WaitAsync(AgentLink.AckGrace / 2, Ct);
        Assert.Equal(1ul, again.LinkSeq);
    }

    [Fact]
    public async Task A_session_is_not_stalled_while_its_messages_are_acknowledged()
    {
        link.Acknowledge(0);
        var budget = link.CreateBudget(new ConnectionMeter());
        using var attachment = link.Attach(new RecordingWriter(), budget);
        await link.WriteAsync(Progress("a"), Ct);
        link.Acknowledge(1);

        time.Advance(AgentLink.StallTimeout * 2);

        Assert.False(link.CheckStalled(budget));
        Assert.False(budget.IsSpent);
    }

    [Fact]
    public async Task A_replaced_sessions_messages_go_again_before_it_has_ended()
    {
        // A frozen session takes seconds to end, and the aggregator holds back everything after its messages.
        link.Acknowledge(0);
        using var firstAttachment = link.Attach(new RecordingWriter(), link.CreateBudget(new ConnectionMeter()));
        await link.WriteAsync(Progress("a"), Ct);

        var second = new RecordingWriter();
        using var secondAttachment = link.Attach(second, link.CreateBudget(new ConnectionMeter()));

        Assert.Equal(1ul, (await second.NextAsync()).LinkSeq);
        firstAttachment.Dispose();
        await Task.Delay(AgentLink.AckGrace + TimeSpan.FromMilliseconds(500), Ct);
        Assert.Empty(second.Drain());
    }

    [Fact]
    public async Task Numbered_commands_run_once_and_in_order_and_are_acknowledged()
    {
        var writer = new RecordingWriter();
        var budget = link.CreateBudget(new ConnectionMeter());
        using var attachment = link.Attach(writer, budget);
        var ran = new List<string>();
        void Receive(ControllerMessage message) => link.Receive(message, budget, m => ran.Add(m.RequestId));

        Receive(Command(1_000_002, "b"));
        Receive(new ControllerMessage { LinkAck = new LinkAck { Settled = 1_000_000 } });
        Assert.Empty(ran);
        Receive(Command(1_000_001, "a"));
        Receive(Command(1_000_002, "b"));
        // A leftover of the aggregator's earlier link.
        Receive(Command(7, "old"));

        Assert.Equal(["a", "b"], ran);
        Assert.Equal(1_000_002ul, link.Received);
        var ack = await writer.NextAsync();
        Assert.Equal(1_000_002ul, ack.LinkAck.Received);
        Assert.Equal(0ul, ack.LinkSeq);
        Assert.Equal(0, link.UnacknowledgedCount);
    }

    [Fact]
    public async Task An_open_terminal_probes_a_quiet_connection_so_a_frozen_one_stalls()
    {
        link.Acknowledge(0);
        var writer = new RecordingWriter();
        var budget = link.CreateBudget(new ConnectionMeter());
        using var attachment = link.Attach(writer, budget);
        time.Advance(AgentLink.ProbeInterval);
        link.Probe();
        Assert.Empty(writer.Drain());

        var (call, _) = link.OpenTerminal("t1");
        link.Probe();
        link.Probe();
        Assert.Equal(AgentMessage.BodyOneofCase.Heartbeat, (await writer.NextAsync()).BodyCase);
        Assert.Empty(writer.Drain());

        time.Advance(AgentLink.StallTimeout + TimeSpan.FromSeconds(1));
        Assert.True(link.CheckStalled(budget));
        call.Dispose();
    }

    private static ControllerMessage Command(ulong seq, string requestId) =>
        new() { LinkSeq = seq, RequestId = requestId, ListContainers = new ListContainers() };

    [Fact]
    public async Task Fragments_are_numbered_one_by_one()
    {
        var writer = new RecordingWriter();
        using var attachment = link.Attach(writer, link.CreateBudget(new ConnectionMeter()));

        await link.WriteAsync(Progress(new string('x', 10_000)), Ct);

        var pieces = writer.Drain();
        Assert.True(pieces.Count > 1);
        Assert.All(pieces, p => Assert.Equal(AgentMessage.BodyOneofCase.Fragment, p.BodyCase));
        Assert.Equal(Enumerable.Range(1, pieces.Count).Select(i => (ulong)i), pieces.Select(p => p.LinkSeq));
    }

    private static AgentMessage Progress(string line) =>
        new() { Progress = new CommandProgress { RequestId = "r1", Line = line } };

    private sealed class RecordingWriter : IAgentMessageWriter
    {
        private readonly Channel<AgentMessage> written = Channel.CreateUnbounded<AgentMessage>();

        public Task WriteAsync(AgentMessage message, CancellationToken cancellationToken)
        {
            // A copy: the link keeps the message and the next write may number it again.
            written.Writer.TryWrite(message.Clone());
            return Task.CompletedTask;
        }

        public List<AgentMessage> Drain()
        {
            var messages = new List<AgentMessage>();
            while (written.Reader.TryRead(out var message))
            {
                messages.Add(message);
            }

            return messages;
        }

        public async Task<AgentMessage> NextAsync() =>
            await written.Reader.ReadAsync(Ct).AsTask().WaitAsync(Patience, Ct);
    }

    /// <summary>Timestamps move only when the test says so; delays still run on the real clock.</summary>
    private sealed class ManualTime : TimeProvider
    {
        private long ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref ticks);

        public void Advance(TimeSpan by) => Interlocked.Add(ref ticks, by.Ticks);
    }
}

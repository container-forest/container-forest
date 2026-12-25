using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Infrastructure.Agents;
using ContainerForest.Contracts.Agent;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;

namespace ContainerForest.Aggregator.Infrastructure.Tests.Agents;

/// <summary>Capped connections on the aggregator's side (ADR-0023): handover between sessions of a link, budgets, fragments.</summary>
public class AgentLinkTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);
    private static readonly DateTimeOffset Now = new(2026, 12, 5, 12, 0, 0, TimeSpan.Zero);

    private readonly EnvironmentId environmentId = EnvironmentId.New();
    private readonly AgentRegistry registry = new(NullLogger<AgentRegistry>.Instance);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_request_sent_on_one_session_gets_its_result_on_the_next_of_the_same_link()
    {
        var (first, firstWriter) = Open("link-1");
        var request = first.RequestAsync(Restart(), Timeout, Ct);
        var sent = await firstWriter.NextAsync();
        var (second, _) = Open("link-1");

        Assert.True(first.IsHandedOver);
        Assert.False(registry.Remove(first, "agent closed the stream"));
        second.Complete(new CommandResult { RequestId = sent.RequestId });

        Assert.Null((await request).Error);
        Assert.True(registry.IsOnline(environmentId));
    }

    [Fact]
    public async Task A_session_of_another_link_still_fails_the_waiting_requests()
    {
        var (first, _) = Open("link-1");
        var request = first.RequestAsync(Restart(), Timeout, Ct);
        Open("link-2");

        await Assert.ThrowsAsync<AgentDisconnectedException>(() => request);
    }

    [Fact]
    public async Task An_agent_without_a_link_replaces_its_session_as_before()
    {
        var (first, _) = Open("");
        var request = first.RequestAsync(Restart(), Timeout, Ct);
        Open("");

        Assert.False(first.IsHandedOver);
        await Assert.ThrowsAsync<AgentDisconnectedException>(() => request);
    }

    [Fact]
    public async Task Past_its_budget_a_session_says_so_once_and_the_rest_waits_for_the_next_session()
    {
        var (first, firstWriter) = Open("link-1", budget: 300);
        var message = new ControllerMessage { RequestId = new string('a', 150), ListContainers = new ListContainers() };

        await first.WriteAsync(message.Clone(), Ct);
        var waiting = first.WriteAsync(message.Clone(), Ct);
        Assert.Equal(ControllerMessage.BodyOneofCase.ListContainers, (await firstWriter.NextAsync()).BodyCase);
        Assert.Equal(ControllerMessage.BodyOneofCase.SessionFull, (await firstWriter.NextAsync()).BodyCase);
        Assert.False(waiting.IsCompleted);

        var (_, secondWriter) = Open("link-1", budget: 300);
        await waiting.WaitAsync(Timeout, Ct);
        Assert.Equal(ControllerMessage.BodyOneofCase.ListContainers, (await secondWriter.NextAsync()).BodyCase);
        Assert.Equal(2, firstWriter.Count);
    }

    [Fact]
    public async Task A_full_session_that_is_closed_without_a_successor_fails_the_write()
    {
        var (first, _) = Open("link-1", budget: 300);
        var message = new ControllerMessage { RequestId = new string('a', 150), ListContainers = new ListContainers() };
        await first.WriteAsync(message.Clone(), Ct);
        var waiting = first.WriteAsync(message.Clone(), Ct);

        registry.Remove(first, "connection lost");

        await Assert.ThrowsAsync<AgentDisconnectedException>(() => waiting);
    }

    [Fact]
    public async Task Large_messages_go_in_fragments_that_join_back_into_the_message()
    {
        var (session, writer) = Open("link-1", budget: 100_000);
        var deploy = new ControllerMessage
        {
            RequestId = "r1",
            DeployStack = new DeployStack { StackName = "web", Files = { new StackFile { Path = "compose.yaml", Content = ByteString.CopyFrom(new byte[10_000]) } } },
        };

        await session.WriteAsync(deploy, Ct);

        var assembler = new FragmentAssembler<ControllerMessage>(ControllerMessage.Parser, 1 << 20);
        ControllerMessage? joined = null;
        var pieces = 0;
        while (joined is null)
        {
            var piece = await writer.NextAsync();
            Assert.True(piece.Fragment.Data.Length <= AgentSession.MaxFragmentBytes);
            joined = assembler.Add(piece.Fragment);
            pieces++;
        }

        Assert.True(pieces > 1);
        Assert.Equal(deploy, joined);
    }

    [Fact]
    public void Fragments_of_one_message_may_come_over_two_sessions()
    {
        var (first, _) = Open("link-1");
        var (second, _) = Open("link-1");
        var result = new AgentMessage { Result = new CommandResult { RequestId = "r1", Error = new CommandError { Message = new string('x', 5000) } } };
        var pieces = new FragmentSplitter().Split(result, 2048)!;

        Assert.Null(first.Link.Incoming.Add(pieces[0]));
        Assert.Null(second.Link.Incoming.Add(pieces[1]));
        Assert.Equal(result, second.Link.Incoming.Add(pieces[2]));
    }

    [Fact]
    public async Task An_ended_session_counts_as_gone_only_when_no_successor_comes()
    {
        var (first, _) = Open("link-1");
        var handover = first.WaitForHandOverAsync(Timeout);
        Open("link-1");

        Assert.True(await handover);
        Assert.False(await Open("link-9").Session.WaitForHandOverAsync(TimeSpan.FromMilliseconds(50)));
    }

    [Fact]
    public void Numbered_messages_are_handled_once_and_in_order_whichever_session_they_come_on()
    {
        var (first, _) = Open("link-1", acks: true);
        var (second, _) = Open("link-1", acks: true);
        var handled = new List<ulong>();

        first.Link.Accept(Numbered(1), m => handled.Add(m.LinkSeq));
        second.Link.Accept(Numbered(3), m => handled.Add(m.LinkSeq));
        second.Link.Accept(Numbered(1), m => handled.Add(m.LinkSeq));
        first.Link.Accept(Numbered(2), m => handled.Add(m.LinkSeq));
        second.Link.Accept(Numbered(2), m => handled.Add(m.LinkSeq));

        Assert.Equal([1ul, 2ul, 3ul], handled);
        Assert.Equal(3ul, second.Link.Received);
    }

    [Fact]
    public void A_hello_moves_the_link_past_what_the_agent_gave_up_on()
    {
        var (session, _) = Open("link-1", acks: true);
        var handled = new List<ulong>();
        session.Link.Accept(Numbered(6), m => handled.Add(m.LinkSeq));

        session.Link.Settle(5, m => handled.Add(m.LinkSeq));
        session.Link.Settle(2, m => handled.Add(m.LinkSeq));

        Assert.Equal([6ul], handled);
        Assert.Equal(6ul, session.Link.Received);
    }

    [Fact]
    public async Task Acks_go_on_the_newest_session_of_the_link()
    {
        var (first, _) = Open("link-1", acks: true);
        first.Link.Accept(Numbered(1), _ => { });
        first.Link.ScheduleAck(NullLogger.Instance);
        first.Link.ScheduleAck(NullLogger.Instance);
        var (_, secondWriter) = Open("link-1", acks: true);

        var ack = await secondWriter.NextAsync();

        Assert.Equal(1ul, ack.LinkAck.Received);
        await Task.Delay(AgentLink.AckDelay * 2, Ct);
        Assert.Equal(1, secondWriter.Count);
    }

    [Fact]
    public async Task What_the_agent_did_not_acknowledge_goes_again_on_the_next_session()
    {
        var (first, firstWriter) = Open("link-1", budget: 4000, received: 5);
        await first.WriteAsync(Restart(), Ct);
        await first.WriteAsync(new ControllerMessage { ListContainers = new ListContainers() }, Ct);
        var lost = new[] { (await firstWriter.NextAsync()).LinkSeq, (await firstWriter.NextAsync()).LinkSeq };
        Assert.Equal([5 + AgentLink.RestartGap + 1, 5 + AgentLink.RestartGap + 2], lost);

        // The agent had the first one: its next Hello says so.
        var (second, secondWriter) = Open("link-1", budget: 4000, received: lost[0]);
        var again = await secondWriter.NextAsync();

        Assert.Equal((lost[1], ControllerMessage.BodyOneofCase.ListContainers), (again.LinkSeq, again.BodyCase));
        second.Link.Acknowledged(lost[1]);
        Assert.Equal(0, second.Link.UnacknowledgedCount);
        Assert.Equal(1, secondWriter.Count);
    }

    [Fact]
    public async Task An_acknowledged_message_does_not_go_again()
    {
        var (first, firstWriter) = Open("link-1", budget: 4000, received: 0);
        await first.WriteAsync(Restart(), Ct);
        var (second, secondWriter) = Open("link-1", budget: 4000, received: 0);
        second.Link.Acknowledged((await firstWriter.NextAsync()).LinkSeq);

        await Task.Delay(AgentLink.AckGrace + TimeSpan.FromMilliseconds(500), Ct);

        Assert.Equal(0, secondWriter.Count);
    }

    [Fact]
    public async Task A_command_that_failed_with_its_link_never_reaches_the_agent_later()
    {
        var (first, _) = Open("link-1", budget: 4000, received: 0);
        var request = first.RequestAsync(Restart(), Timeout, Ct);
        first.Close("connection lost");
        await Assert.ThrowsAsync<AgentDisconnectedException>(() => request);

        var (second, secondWriter) = Open("link-1", budget: 4000, received: 0);
        await second.Link.AcknowledgeNowAsync(NullLogger.Instance);
        await Task.Delay(AgentLink.AckGrace + TimeSpan.FromMilliseconds(500), Ct);

        // The agent learns not to wait for it.
        Assert.Equal(AgentLink.RestartGap + 1, (await secondWriter.NextAsync()).LinkAck.Settled);
        Assert.Equal(1, secondWriter.Count);
    }

    [Fact]
    public async Task An_agent_without_acks_for_the_other_direction_gets_no_numbers()
    {
        var (session, writer) = Open("link-1", budget: 4000, acks: true);

        await session.WriteAsync(Restart(), Ct);
        await session.Link.AcknowledgeNowAsync(NullLogger.Instance);

        Assert.Equal(0ul, (await writer.NextAsync()).LinkSeq);
        Assert.Equal(0ul, (await writer.NextAsync()).LinkAck.Settled);
        Assert.Equal(0, session.Link.UnacknowledgedCount);
    }

    private static AgentMessage Numbered(ulong seq) =>
        new() { LinkSeq = seq, Progress = new CommandProgress { RequestId = "r1", Line = $"line {seq}" } };

    private (AgentSession Session, RecordingWriter Writer) Open(string linkId, int budget = 0, bool acks = false, ulong? received = null)
    {
        var writer = new RecordingWriter();
        var session = new AgentSession(environmentId, writer, Now, NullLogger.Instance)
        {
            LinkId = linkId,
            DownstreamBudgetBytes = budget,
            LinkAcks = acks,
            LinkReceived = received,
        };
        registry.Open(session);
        return (session, writer);
    }

    private static ControllerMessage Restart() => new() { RestartContainer = new RestartContainer { ContainerId = "c1" } };
}

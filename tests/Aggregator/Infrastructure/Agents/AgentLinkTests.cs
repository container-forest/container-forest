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

    private (AgentSession Session, RecordingWriter Writer) Open(string linkId, int budget = 0)
    {
        var writer = new RecordingWriter();
        var session = new AgentSession(environmentId, writer, Now, NullLogger.Instance)
        {
            LinkId = linkId,
            DownstreamBudgetBytes = budget,
        };
        registry.Open(session);
        return (session, writer);
    }

    private static ControllerMessage Restart() => new() { RestartContainer = new RestartContainer { ContainerId = "c1" } };
}

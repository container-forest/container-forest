using ContainerForest.Contracts.Agent;

namespace ContainerForest.Aggregator.Api.Tests;

/// <summary>Numbered agent messages and acks on a capped link, through the agent gateway.</summary>
public class LinkAckTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_result_sent_again_on_the_next_session_is_handled_in_order_and_acknowledged()
    {
        await using var app = new AggregatorApp();
        await using var first = await app.EnrollAndConnectAsync(linkId: "link-1", linkAcks: true);
        Assert.Equal(0ul, (await first.ReceiveAsync()).LinkAck.Received);

        var request = app.CreateClient().GetAsync($"/api/environments/{first.EnvironmentId}/containers", Ct);
        var command = await first.ReceiveAsync();
        Assert.Equal(ControllerMessage.BodyOneofCase.ListContainers, command.BodyCase);

        await using var second = await FakeAgent.ConnectAsync(app.Gateway, first.Enrollment, "boot-1", linkId: "link-1", linkAcks: true);
        Assert.Equal(0ul, (await second.ReceiveAsync()).LinkAck.Received);

        // Message 1 went down with the first session; the result (2) waits for it.
        await second.SendAsync(new AgentMessage
        {
            LinkSeq = 2,
            Result = new CommandResult { RequestId = command.RequestId, Containers = new ContainerList() },
        });
        await Task.Delay(200, Ct);
        Assert.False(request.IsCompleted);

        await second.SendAsync(new AgentMessage
        {
            LinkSeq = 1,
            ContainerEvent = new ContainerEvent { ContainerId = "c1", Action = "start" },
        });
        (await request.WaitAsync(TimeSpan.FromSeconds(5), Ct)).EnsureSuccessStatusCode();
        Assert.Equal(2ul, (await second.ReceiveAsync()).LinkAck.Received);
    }

    [Fact]
    public async Task A_reset_session_keeps_the_links_requests_for_the_next_session_whose_hello_comes_later()
    {
        // As on a capped host: the agent cancels a stalled session, and the reset reaches the aggregator just before the
        // next session's Hello.
        await using var app = new AggregatorApp();
        var first = await app.EnrollAndConnectAsync(linkId: "link-1", linkAcks: true, linkReportsLost: true, downstreamBudgetBytes: 4000);
        Assert.Equal(0ul, (await first.ReceiveAsync()).LinkAck.Received);

        var request = app.CreateClient().GetAsync($"/api/environments/{first.EnvironmentId}/containers", Ct);
        var command = await first.ReceiveAsync();
        Assert.Equal(ControllerMessage.BodyOneofCase.ListContainers, command.BodyCase);

        await first.DisposeAsync();
        await Task.Delay(300, Ct);
        Assert.False(request.IsCompleted);
        // A command sent meanwhile waits for the next session too.
        var secondRequest = app.CreateClient().GetAsync($"/api/environments/{first.EnvironmentId}/containers", Ct);

        await using var second = await FakeAgent.ConnectAsync(
            app.Gateway, first.Enrollment, "boot-1", linkId: "link-1", linkAcks: true, linkReportsLost: true, downstreamBudgetBytes: 4000);
        await second.SendAsync(new AgentMessage
        {
            LinkSeq = 1,
            Result = new CommandResult { RequestId = command.RequestId, Containers = new ContainerList() },
        });
        (await request.WaitAsync(TimeSpan.FromSeconds(5), Ct)).EnsureSuccessStatusCode();

        var next = await ReceiveCommandAsync(second);
        Assert.Equal(ControllerMessage.BodyOneofCase.ListContainers, next.BodyCase);
        await second.SendAsync(new AgentMessage
        {
            LinkSeq = 2,
            Result = new CommandResult { RequestId = next.RequestId, Containers = new ContainerList() },
        });
        (await secondRequest.WaitAsync(TimeSpan.FromSeconds(5), Ct)).EnsureSuccessStatusCode();
    }

    [Fact]
    public async Task A_reset_session_of_an_agent_that_does_not_report_lost_commands_fails_its_requests_at_once()
    {
        await using var app = new AggregatorApp();
        var agent = await app.EnrollAndConnectAsync(linkId: "link-1", linkAcks: true, downstreamBudgetBytes: 4000);
        Assert.Equal(0ul, (await agent.ReceiveAsync()).LinkAck.Received);

        var request = app.CreateClient().GetAsync($"/api/environments/{agent.EnvironmentId}/containers", Ct);
        await agent.ReceiveAsync();
        await agent.DisposeAsync();

        var response = await request.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Equal(System.Net.HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    /// <summary>The next command, skipping the link's acks and fragments' bookkeeping.</summary>
    private static async Task<ControllerMessage> ReceiveCommandAsync(FakeAgent agent)
    {
        while (true)
        {
            var message = await agent.ReceiveAsync();
            if (message.BodyCase is not (ControllerMessage.BodyOneofCase.LinkAck or ControllerMessage.BodyOneofCase.SessionFull))
            {
                return message;
            }
        }
    }
}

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
}

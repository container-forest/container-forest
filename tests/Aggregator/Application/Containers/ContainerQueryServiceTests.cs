using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Containers;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Environments;

namespace ContainerForest.Aggregator.Application.Tests.Containers;

public class ContainerQueryServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 3, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryUsers users = new();
    private readonly InMemoryEnvironments environments = new();
    private readonly InMemoryRoleAssignments roleAssignments = new();
    private readonly FakeAgentChannel agent = new();
    private readonly FakeCurrentUser currentUser = new();
    private readonly User alice = User.Create("alice", Now);
    private readonly DockerEnvironment environment = DockerEnvironment.Create("prod", isPrivate: true, Now);

    public ContainerQueryServiceTests()
    {
        users.Add(alice);
        currentUser.Id = alice.Id;
        environments.Add(environment);
        roleAssignments.Add(RoleAssignment.ForEnvironment(alice.Id, environment.Id, Role.Editor, Now));
        agent.Containers.Add(new ContainerSnapshot("c1", "web-app-1", ContainerState.Running, "nginx:1.27", null, null, "", null, false));
    }

    [Theory]
    [InlineData(AgentTerminalSupport.Full, true, true)]
    [InlineData(AgentTerminalSupport.WatchOnly, false, true)]
    [InlineData(AgentTerminalSupport.None, false, false)]
    public async Task Terminal_buttons_follow_what_the_agent_opens(AgentTerminalSupport support, bool canExec, bool canAttach)
    {
        agent.TerminalSupport = support;
        var service = new ContainerQueryService(
            new CurrentActor(currentUser, users), environments, new InMemoryStacks(), roleAssignments, agent);

        var container = Assert.Single(await service.ListAsync(environment.Id, TestContext.Current.CancellationToken));

        Assert.Equal((canExec, canAttach), (container.CanExec, container.CanAttach));
    }
}

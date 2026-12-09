using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Containers;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Tests.Containers;

public class ContainerInspectionServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 8, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryUsers users = new();
    private readonly InMemoryEnvironments environments = new();
    private readonly InMemoryStacks stacks = new();
    private readonly InMemoryRoleAssignments roleAssignments = new();
    private readonly FakeAgentChannel agent = new();
    private readonly FakeCurrentUser currentUser = new();
    private readonly ContainerInspectionService service;

    private readonly User alice = User.Create("alice", Now);
    private readonly DockerEnvironment environment = DockerEnvironment.Create("prod", isPrivate: true, Now);

    public ContainerInspectionServiceTests()
    {
        service = new ContainerInspectionService(new CurrentActor(currentUser, users), environments, stacks, roleAssignments, agent);
        users.Add(alice);
        currentUser.Id = alice.Id;
        environments.Add(environment);
        agent.Inspection = new ContainerInspection(
            "c1", "nginx:1.27", "sha256:feed", [], ["nginx"], null, null, null, "always", 0, 0, Now, null, 0,
            [new ContainerPort(80, "tcp", "0.0.0.0", "8080")], [], new Dictionary<string, string>(), ["TOKEN"], [], null);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Viewer_inspects_a_container_found_by_name()
    {
        Grant(Role.Viewer);
        AddContainer("c1", "web-app-1");

        var details = await service.InspectAsync(environment.Id, "web-app-1", Ct);

        Assert.Equal("8080", Assert.Single(details.Ports).HostPort);
        Assert.Equal(["list", "inspect c1"], agent.Calls);
    }

    [Fact]
    public async Task Private_environment_without_a_role_looks_missing_and_the_agent_is_not_contacted()
    {
        AddContainer("c1", "web-app-1");

        await Assert.ThrowsAsync<NotFoundException>(() => service.InspectAsync(environment.Id, "c1", Ct));
        Assert.Empty(agent.Calls);
    }

    [Fact]
    public async Task Stack_role_gives_the_details_of_that_stack_only()
    {
        var web = Stack.Create(
            environment.Id, StackName.Parse("web"), RepositoryId.New(), BranchName.Parse("main"), StackFilePath.Parse("compose.yaml"),
            isSystem: false, Now);
        stacks.Add(web);
        roleAssignments.Add(RoleAssignment.ForStack(alice.Id, web, Role.Viewer, Now));
        AddContainer("c1", "web-app-1", stack: "web");
        AddContainer("c2", "watchtower");

        await service.InspectAsync(environment.Id, "c1", Ct);
        await Assert.ThrowsAsync<NotFoundException>(() => service.InspectAsync(environment.Id, "c2", Ct));

        Assert.Equal(["inspect c1"], agent.Calls.Where(c => c.StartsWith("inspect", StringComparison.Ordinal)));
    }

    private void Grant(Role role) => roleAssignments.Add(RoleAssignment.ForEnvironment(alice.Id, environment.Id, role, Now));

    private void AddContainer(string id, string name, string? stack = null) =>
        agent.Containers.Add(new ContainerSnapshot(id, name, ContainerState.Running, "nginx:1.27", stack, stack is null ? null : "app", "", null));
}

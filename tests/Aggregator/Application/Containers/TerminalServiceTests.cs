using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Containers;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Audit;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Tests.Containers;

public class TerminalServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private readonly InMemoryUsers users = new();
    private readonly FakeAuditTrail audit = new();
    private readonly InMemoryEnvironments environments = new();
    private readonly InMemoryStacks stacks = new();
    private readonly InMemoryRoleAssignments roleAssignments = new();
    private readonly FakeAgentChannel agent = new();
    private readonly FakeCurrentUser currentUser = new();
    private readonly TerminalLimiter limiter = new(new TerminalOptions { MaxSessionsPerUser = 2 });
    private readonly TerminalService service;

    private readonly User alice = User.Create("alice", Now);
    private readonly DockerEnvironment environment = DockerEnvironment.Create("prod", isPrivate: true, Now);

    public TerminalServiceTests()
    {
        service = new TerminalService(
            new CurrentActor(currentUser, users), environments, stacks, roleAssignments, agent, audit, limiter, TimeProvider.System);
        users.Add(alice);
        currentUser.Id = alice.Id;
        environments.Add(environment);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Editor_opens_an_exec_and_its_end_is_audited_without_the_arguments()
    {
        Grant(Role.Editor);
        AddContainer("web-app-1");

        var terminal = await service.OpenExecAsync(environment.Id, "web-app-1", Exec("psql", "-c", "password=hunter2"), Ct);
        await terminal.EndAsync(0, "exited");

        Assert.Equal(["list", "terminal c1"], agent.Calls);
        Assert.Equal(new[] { "psql", "-c", "password=hunter2" }, agent.LastTerminal!.Command);
        Assert.True(agent.Terminal.Disposed);
        Assert.Equal([AuditAction.ContainerExecStarted, AuditAction.ContainerExecEnded], audit.Entries.Select(e => e.Action));
        Assert.All(audit.Entries, e => Assert.DoesNotContain("hunter2", e.Details));
        Assert.Contains("psql (+2 argument(s))", audit.Entries[0].Details);
        Assert.Equal(0, limiter.OpenFor(alice.Id));
    }

    [Fact]
    public async Task Operator_may_not_exec_and_the_refusal_is_audited()
    {
        Grant(Role.Operator);
        AddContainer("web-app-1");

        await Assert.ThrowsAsync<AccessDeniedException>(() => service.OpenExecAsync(environment.Id, "c1", Exec("sh"), Ct));

        Assert.DoesNotContain("terminal c1", agent.Calls);
        Assert.Equal((AuditAction.ContainerExecStarted, AuditOutcome.Denied), (audit.Entries[0].Action, audit.Entries[0].Outcome));
    }

    [Fact]
    public async Task A_token_without_the_exec_right_may_not_exec()
    {
        Grant(Role.Editor);
        AddContainer("web-app-1");
        var (token, _) = ApiToken.Create(alice.Id, "ci", readOnly: false, null, null, Now, canDecryptSecrets: true);
        currentUser.UseToken(token);

        await Assert.ThrowsAsync<AccessDeniedException>(() => service.OpenExecAsync(environment.Id, "c1", Exec("sh"), Ct));
    }

    [Fact]
    public async Task A_token_with_the_exec_right_may_exec()
    {
        Grant(Role.Editor);
        AddContainer("web-app-1");
        var (token, _) = ApiToken.Create(alice.Id, "ops", readOnly: false, null, null, Now, canExec: true);
        currentUser.UseToken(token);

        await service.OpenExecAsync(environment.Id, "c1", Exec("sh"), Ct);
    }

    [Fact]
    public async Task System_containers_have_no_terminal_even_for_an_administrator()
    {
        Grant(Role.EnvironmentAdmin);
        AddContainer("aggregator", isSystem: true);

        await Assert.ThrowsAsync<DomainConflictException>(() => service.OpenExecAsync(environment.Id, "c1", Exec("sh"), Ct));
        Assert.DoesNotContain("terminal c1", agent.Calls);
    }

    [Fact]
    public async Task A_stopped_container_has_no_terminal()
    {
        Grant(Role.Editor);
        AddContainer("web-app-1", state: ContainerState.Exited);

        await Assert.ThrowsAsync<DomainConflictException>(() => service.OpenExecAsync(environment.Id, "c1", Exec("sh"), Ct));
    }

    [Fact]
    public async Task An_invisible_environment_is_not_found_and_the_agent_is_not_asked()
    {
        AddContainer("web-app-1");

        await Assert.ThrowsAsync<NotFoundException>(() => service.OpenExecAsync(environment.Id, "c1", Exec("sh"), Ct));
        Assert.Empty(agent.Calls);
    }

    [Fact]
    public async Task Sessions_beyond_the_limit_are_a_conflict_until_one_ends()
    {
        Grant(Role.Editor);
        AddContainer("web-app-1");
        var first = await service.OpenExecAsync(environment.Id, "c1", Exec("sh"), Ct);
        await service.OpenExecAsync(environment.Id, "c1", Exec("sh"), Ct);

        await Assert.ThrowsAsync<DomainConflictException>(() => service.OpenExecAsync(environment.Id, "c1", Exec("sh"), Ct));

        await first.EndAsync(null, "closed by the user");
        await service.OpenExecAsync(environment.Id, "c1", Exec("sh"), Ct);
    }

    [Theory]
    [InlineData(new string[0], 0)]
    [InlineData(new[] { "" }, 0)]
    [InlineData(new[] { "sh", "a\0b" }, 0)]
    [InlineData(new[] { "sh" }, 5000)]
    public async Task Invalid_requests_never_reach_the_agent(string[] command, int cols)
    {
        Grant(Role.Editor);
        AddContainer("web-app-1");

        await Assert.ThrowsAsync<DomainValidationException>(
            () => service.OpenExecAsync(environment.Id, "c1", new ExecRequest(command, true, true, null, null, cols, 24), Ct));
        Assert.Empty(agent.Calls);
    }

    private static ExecRequest Exec(params string[] command) => new(command, Tty: true, Stdin: true, null, null, 80, 24);

    private void Grant(Role role) => roleAssignments.Add(RoleAssignment.ForEnvironment(alice.Id, environment.Id, role, Now));

    private void AddContainer(string name, ContainerState state = ContainerState.Running, bool isSystem = false) =>
        agent.Containers.Add(new ContainerSnapshot("c1", name, state, "nginx:1.27", null, null, "", null, isSystem));
}

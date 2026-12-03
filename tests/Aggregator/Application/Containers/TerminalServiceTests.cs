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
    private readonly TerminalSessions limiter = new(new TerminalOptions { MaxSessionsPerUser = 2 });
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

    [Fact]
    public async Task Operator_watches_a_console_read_only_and_it_is_audited()
    {
        Grant(Role.Operator);
        AddContainer("web-app-1");

        var terminal = await service.OpenAttachAsync(environment.Id, "web-app-1", new AttachRequest(Input: false, 80, 24), Ct);
        await terminal.EndAsync(null, "closed by the user");

        Assert.Equal((TerminalKind.Attach, false), (agent.LastTerminal!.Kind, agent.LastTerminal.Stdin));
        Assert.Equal([AuditAction.ContainerAttachStarted, AuditAction.ContainerAttachEnded], audit.Entries.Select(e => e.Action));
        Assert.Contains("read-only", audit.Entries[0].Details);
    }

    [Fact]
    public async Task Operator_may_not_type_into_a_console()
    {
        Grant(Role.Operator);
        AddContainer("web-app-1");

        await Assert.ThrowsAsync<AccessDeniedException>(
            () => service.OpenAttachAsync(environment.Id, "c1", new AttachRequest(Input: true, 80, 24), Ct));
        Assert.Equal((AuditAction.ContainerAttachStarted, AuditOutcome.Denied), (audit.Entries[0].Action, audit.Entries[0].Outcome));
    }

    [Fact]
    public async Task Viewer_may_not_watch_a_console()
    {
        Grant(Role.Viewer);
        AddContainer("web-app-1");

        await Assert.ThrowsAsync<AccessDeniedException>(
            () => service.OpenAttachAsync(environment.Id, "c1", new AttachRequest(Input: false, 0, 0), Ct));
    }

    [Fact]
    public async Task A_read_only_token_may_not_watch_a_console()
    {
        Grant(Role.Editor);
        AddContainer("web-app-1");
        var (token, _) = ApiToken.Create(alice.Id, "ro", readOnly: true, null, null, Now);
        currentUser.UseToken(token);
        await Assert.ThrowsAsync<AccessDeniedException>(
            () => service.OpenAttachAsync(environment.Id, "c1", new AttachRequest(Input: false, 0, 0), Ct));
    }

    [Fact]
    public async Task System_containers_cannot_be_watched()
    {
        Grant(Role.Editor);
        AddContainer("forest-aggregator-1", isSystem: true);

        await Assert.ThrowsAsync<DomainConflictException>(
            () => service.OpenAttachAsync(environment.Id, "c1", new AttachRequest(Input: false, 0, 0), Ct));
    }

    [Fact]
    public async Task An_administrator_lists_open_terminals_and_closes_one_with_an_audit_entry()
    {
        Grant(Role.Editor);
        AddContainer("web-app-1");
        var terminal = await service.OpenExecAsync(environment.Id, "c1", Exec("psql", "-c", "select 1"), Ct);
        var root = User.CreateAdministrator("root", Now);
        users.Add(root);
        currentUser.Id = root.Id;
        var admin = NewService();

        var open = Assert.Single(await admin.ListOpenAsync(Ct));
        Assert.Equal(("alice", "prod", "web-app-1", TerminalKind.Exec, true), (open.UserName, open.EnvironmentName, open.ContainerName, open.Kind, open.Input));
        Assert.Equal("psql (+2 argument(s)), tty", open.Details);

        await admin.CloseAsync(open.Id, Ct);

        Assert.True(terminal.CloseRequested.IsCancellationRequested);
        var entry = audit.Entries[^1];
        Assert.Equal((AuditAction.ContainerTerminalClosed, AuditOutcome.Succeeded, "terminal of alice"), (entry.Action, entry.Outcome, entry.Details));

        await terminal.EndAsync(null, "closed by an administrator");
        Assert.Empty(await admin.ListOpenAsync(Ct));
        await Assert.ThrowsAsync<NotFoundException>(() => admin.CloseAsync(open.Id, Ct));
    }

    [Fact]
    public async Task Only_administrators_see_or_close_open_terminals()
    {
        Grant(Role.EnvironmentAdmin);
        AddContainer("web-app-1");
        var terminal = await service.OpenAttachAsync(environment.Id, "c1", new AttachRequest(Input: false, 0, 0), Ct);
        var id = Assert.Single(limiter.List()).Id;

        await Assert.ThrowsAsync<AccessDeniedException>(() => service.ListOpenAsync(Ct));
        await Assert.ThrowsAsync<AccessDeniedException>(() => service.CloseAsync(id, Ct));

        Assert.False(terminal.CloseRequested.IsCancellationRequested);
    }

    private TerminalService NewService() =>
        new(new CurrentActor(currentUser, users), environments, stacks, roleAssignments, agent, audit, limiter, TimeProvider.System);

    private static ExecRequest Exec(params string[] command) => new(command, Tty: true, Stdin: true, null, null, 80, 24);

    private void Grant(Role role) => roleAssignments.Add(RoleAssignment.ForEnvironment(alice.Id, environment.Id, role, Now));

    private void AddContainer(string name, ContainerState state = ContainerState.Running, bool isSystem = false) =>
        agent.Containers.Add(new ContainerSnapshot("c1", name, state, "nginx:1.27", null, null, "", null, isSystem));
}

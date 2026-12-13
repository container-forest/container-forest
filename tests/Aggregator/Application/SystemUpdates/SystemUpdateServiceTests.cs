using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.SystemUpdates;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Audit;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.SystemUpdates;

namespace ContainerForest.Aggregator.Application.Tests.SystemUpdates;

public sealed class SystemUpdateServiceTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private readonly DockerEnvironment environment = DockerEnvironment.Create("central", false, Now);
    private readonly FakeAgentChannel agent = new();
    private readonly InMemoryUpdateRuns runs = new();
    private readonly FakeAuditTrail audit = new();
    private readonly FakeCurrentUser currentUser = new();
    private readonly InMemoryUsers users = new();
    private readonly SystemUpdateService service;

    public SystemUpdateServiceTests()
    {
        var admin = User.CreateAdministrator("admin", Now);
        users.Add(admin);
        currentUser.Id = admin.Id;
        var environments = new InMemoryEnvironments();
        environments.Add(environment);
        var backups = new FakeLocalBackups();
        service = new SystemUpdateService(
            new CurrentActor(currentUser, users),
            new SystemComponentDiscovery(environments, agent, backups),
            new NoReleases(),
            runs,
            backups,
            new SystemUpdateGate(),
            audit,
            new FakeUnitOfWork(),
            new StoppedTime(Now));

        agent.Containers.Add(Container("a1", "aggregator", "forest-aggregator-1"));
        agent.Containers.Add(Container("g1", "agent", "forest-agent-1"));
        agent.Containers.Add(new ContainerSnapshot("x1", "redis-1", ContainerState.Running, "redis:7", "cache", "redis", "Up", Now));
        agent.Inspection = new ContainerInspection(
            "a1", "ghcr.io/container-forest/aggregator:main", "sha256:old", [], [], null, null, null, "unless-stopped", 0, 0, Now, null, 0,
            [], [new ContainerMountPoint("bind", "/srv/forest/data", null, "/data", false)], new Dictionary<string, string>(), [], [], null);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Overview_lists_only_the_parts_of_container_forest()
    {
        var overview = await service.GetOverviewAsync(Ct);

        var host = Assert.Single(overview.Hosts);
        Assert.Equal([SystemComponent.Aggregator, SystemComponent.Agent], host.Components.Select(c => c.Component));
        Assert.Equal("main @ fedcba9", host.Components[0].FromLabel);
        Assert.Equal(ImageTrack.Main, host.Components[0].Track);
        Assert.Equal("/srv/forest/data", host.Components[0].DataHostPath);
        Assert.Equal("/data/backups", overview.BackupDirectory);
    }

    [Fact]
    public async Task A_host_without_recognised_parts_is_reported_as_too_old()
    {
        agent.Containers.Clear();

        var overview = await service.GetOverviewAsync(Ct);

        Assert.Equal(SystemComponentDiscovery.TooOldProblem, Assert.Single(overview.Hosts).Problem);
    }

    [Fact]
    public async Task Start_plans_the_chosen_components_with_the_backup_path_on_the_host()
    {
        var run = await service.StartAsync(new SystemUpdateStart(UpdateChannel.Main, Commit, null, [SystemComponent.Agent], null), Ct);

        var item = Assert.Single(run.Items);
        Assert.Equal(SystemComponent.Agent, item.Component);
        Assert.Equal("main @ 0123456", run.TargetLabel);
        Assert.Equal(environment.Id, run.AggregatorEnvironmentId);
        Assert.Equal("/data/backups/forest-update-20261209-120000.tar.gz", run.BackupPath);
        Assert.Equal("/srv/forest/data/backups/forest-update-20261209-120000.tar.gz", run.BackupHostPath);
        Assert.Equal(AuditAction.SystemUpdateStarted, Assert.Single(audit.Entries).Action);
    }

    [Fact]
    public async Task Only_one_run_is_active_at_a_time()
    {
        await service.StartAsync(new SystemUpdateStart(UpdateChannel.Main, Commit, null, [SystemComponent.Agent], null), Ct);

        await Assert.ThrowsAsync<DomainConflictException>(() =>
            service.StartAsync(new SystemUpdateStart(UpdateChannel.Main, Commit, null, [SystemComponent.Agent], null), Ct));
    }

    [Fact]
    public async Task Only_administrators_update_the_system()
    {
        var user = User.Create("bob", Now);
        users.Add(user);
        currentUser.Id = user.Id;

        await Assert.ThrowsAsync<AccessDeniedException>(() =>
            service.StartAsync(new SystemUpdateStart(UpdateChannel.Main, Commit, null, [SystemComponent.Agent], null), Ct));
        Assert.Null(await runs.FindActiveAsync(Ct));
    }

    private static ContainerSnapshot Container(string id, string component, string name) => new(
        id, name, ContainerState.Running, "ghcr.io/container-forest/" + component + ":main", "forest", component, "Up", Now,
        IsSystem: true, Component: component, ImageRevision: "fedcba9876543210fedcba9876543210fedcba98", ImageVersion: "main");

    private sealed class StoppedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class NoReleases : IReleaseCatalog
    {
        public Task<ReleaseList> GetAsync(string? fromRevision, CancellationToken cancellationToken) =>
            Task.FromResult(new ReleaseList(null, [], [], 0, null));
    }
}

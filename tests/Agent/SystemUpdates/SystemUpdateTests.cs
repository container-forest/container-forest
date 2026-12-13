using ContainerForest.Agent.Commands;
using ContainerForest.Agent.Configuration;
using ContainerForest.Agent.Docker;
using ContainerForest.Agent.SystemUpdates;
using ContainerForest.Contracts.Agent;
using Docker.DotNet.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ContainerForest.Agent.Tests.SystemUpdates;

public sealed class SystemImageReferenceTests
{
    private const string Sha = "9f3e21c4b0a1d2e3f4a5b6c7d8e9f0a1b2c3d4e5";

    [Theory]
    [InlineData("ghcr.io/container-forest/agent:main", "ghcr.io/container-forest/agent", "main", UpdateChannel.Main)]
    [InlineData("ghcr.io/container-forest/agent:latest", "ghcr.io/container-forest/agent", "latest", UpdateChannel.Latest)]
    [InlineData("ghcr.io/container-forest/agent", "ghcr.io/container-forest/agent", "latest", UpdateChannel.Latest)]
    [InlineData("registry.example.com:5000/forest/agent:0.22", "registry.example.com:5000/forest/agent", "0.22", UpdateChannel.Minor)]
    [InlineData("registry.example.com:5000/forest/agent", "registry.example.com:5000/forest/agent", "latest", UpdateChannel.Latest)]
    [InlineData("ghcr.io/container-forest/agent:0.22.1", "ghcr.io/container-forest/agent", "0.22.1", UpdateChannel.Pinned)]
    [InlineData("ghcr.io/container-forest/agent:main@sha256:abc", "ghcr.io/container-forest/agent", "main", UpdateChannel.Pinned)]
    public void Parses_the_repository_tag_and_channel(string reference, string repository, string tag, UpdateChannel channel)
    {
        var parsed = SystemImageReference.Parse(reference);

        Assert.NotNull(parsed);
        Assert.Equal(repository, parsed.Repository);
        Assert.Equal(tag, parsed.Tag);
        Assert.Equal(channel, parsed.Channel);
    }

    [Theory]
    [InlineData("")]
    [InlineData("sha256:0123")]
    [InlineData("Ghcr.io/x")]
    [InlineData("ghcr.io/x y")]
    public void Refuses_what_is_not_a_reference(string reference) => Assert.Null(SystemImageReference.Parse(reference));

    [Theory]
    [InlineData("x:main", Sha, true)]
    [InlineData("x:main", "0.22.1", false)]
    [InlineData("x:latest", "0.22.1", true)]
    [InlineData("x:latest", Sha, false)]
    [InlineData("x:0.22", "0.22.3", true)]
    [InlineData("x:0.22", "0.23.0", false)]
    [InlineData("x:0.22.1", "0.22.2", false)]
    public void Accepts_only_builds_of_its_channel(string reference, string target, bool accepted) =>
        Assert.Equal(accepted, SystemImageReference.Parse(reference)!.Accepts(target));

    [Theory]
    [InlineData("0.22.1", true)]
    [InlineData(Sha, true)]
    [InlineData("main", false)]
    [InlineData("9f3e21c", false)]
    [InlineData("0.22.1\n", false)]
    public void Target_tags_are_immutable_ones(string tag, bool valid) => Assert.Equal(valid, SystemImageReference.IsTargetTag(tag));
}

public sealed class ComponentDetectionTests
{
    [Fact]
    public void Reads_the_component_label_then_the_image_title()
    {
        Assert.Equal("agent", ContainerInfoMapper.ComponentOf(new Dictionary<string, string> { [ContainerInfoMapper.ComponentLabel] = "agent" }));
        Assert.Equal("discord-bot", ContainerInfoMapper.ComponentOf(new Dictionary<string, string> { [ContainerInfoMapper.TitleLabel] = "container-forest-discord-bot" }));
        Assert.Equal("", ContainerInfoMapper.ComponentOf(new Dictionary<string, string> { [ContainerInfoMapper.TitleLabel] = "container-forest-other" }));
        Assert.Equal("", ContainerInfoMapper.ComponentOf(new Dictionary<string, string> { [ContainerInfoMapper.TitleLabel] = "redis" }));
    }

    [Fact]
    public void Reports_the_build_only_for_components()
    {
        var labels = new Dictionary<string, string>
        {
            [ContainerInfoMapper.TitleLabel] = "container-forest-web",
            [ContainerInfoMapper.RevisionLabel] = "abc",
            [ContainerInfoMapper.VersionLabel] = "main",
        };

        var web = ContainerInfoMapper.ToContainerInfo(new ContainerListResponse { ID = "1", Labels = labels });
        var other = ContainerInfoMapper.ToContainerInfo(new ContainerListResponse
        {
            ID = "2",
            Labels = new Dictionary<string, string> { [ContainerInfoMapper.RevisionLabel] = "abc" },
        });

        Assert.Equal(("web", "abc", "main"), (web.Component, web.ImageRevision, web.ImageVersion));
        Assert.Equal(("", ""), (other.Component, other.ImageRevision));
    }

    [Fact]
    public void Finds_the_own_container_by_its_hostname_mount()
    {
        const string Id = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        const string Other = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";
        var mountInfo = string.Join('\n',
            $"812 790 254:1 /var/lib/docker/containers/{Other}/hostname /host/var/lib/docker/containers/{Other}/mounts rw - ext4 /dev/sda1 rw",
            $"800 790 254:1 /var/lib/docker/containers/{Id}/resolv.conf /etc/resolv.conf rw - ext4 /dev/sda1 rw",
            $"801 790 254:1 /var/lib/docker/containers/{Id}/hostname /etc/hostname rw - ext4 /dev/sda1 rw");

        Assert.Equal(Id, OwnContainer.Parse(mountInfo));
        Assert.Null(OwnContainer.Parse($"812 790 254:1 /var/lib/docker/containers/{Other}/hostname /host/x rw - ext4 /dev/sda1 rw"));
    }
}

public sealed class SystemUpdateHandlerTests : IDisposable
{
    private const string Sha = "9f3e21c4b0a1d2e3f4a5b6c7d8e9f0a1b2c3d4e5";
    private const string UpdateId = "0193c0de-0000-7000-8000-000000000001";
    private readonly string root = Path.Combine(Path.GetTempPath(), $"cf-system-update-test-{Guid.NewGuid():N}");
    private readonly FakeSystemUpdateDocker docker = new();
    private readonly RecordingProgress progress = new();
    private readonly AgentOptions options;
    private readonly SystemUpdateStore store;

    public SystemUpdateHandlerTests()
    {
        options = new AgentOptions { DataDirectory = Path.Combine(root, "data") };
        Directory.CreateDirectory(options.DataDirectory);
        store = new SystemUpdateStore(options.DataDirectory);

        docker.Containers["self"] = FakeSystemUpdateDocker.Component(
            "self", "agent", "ghcr.io/container-forest/agent:main", "sha256:agent-old", mounts:
            [
                new SystemMount("bind", "/var/run/docker.sock", "/var/run/docker.sock", false),
                new SystemMount("bind", "/opt/forest-agent", options.DataDirectory, false),
            ]);
        docker.Containers["agg"] = FakeSystemUpdateDocker.Component(
            "agg", "aggregator", "ghcr.io/container-forest/aggregator:main", mounts: [new SystemMount("volume", "forest_aggregator-data", "/data", false)]);
        docker.Containers["web"] = FakeSystemUpdateDocker.Component("web", "web", "ghcr.io/container-forest/web:main");
        docker.Containers["pinned"] = FakeSystemUpdateDocker.Component("pinned", "web", "ghcr.io/container-forest/web:0.21.1");
        docker.Containers["redis"] = FakeSystemUpdateDocker.Component("redis", "", "redis:7") with { Labels = new Dictionary<string, string>() };
        docker.Images[$"ghcr.io/container-forest/aggregator:{Sha}"] = "sha256:agg-new";
        docker.Images[$"ghcr.io/container-forest/web:{Sha}"] = "sha256:web-new";
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static ControllerMessage Message(Action<ControllerMessage> set)
    {
        var message = new ControllerMessage { RequestId = "r1" };
        set(message);
        return message;
    }

    private UpdateSystemContainersHandler Update(string? ownId = "self") => new(
        docker, store, new FixedOwnContainer(ownId), Options.Create(options), TimeProvider.System, NullLogger<UpdateSystemContainersHandler>.Instance);

    private Task<CommandResult> UpdateAsync(params string[] containers) => Update().HandleAsync(
        Message(m => m.UpdateSystemContainers = new UpdateSystemContainers { UpdateId = UpdateId, Tag = Sha, ContainerIds = { containers } }),
        progress,
        Ct);

    [Fact]
    public async Task Pull_takes_the_repository_from_the_container_and_only_the_tag_from_the_aggregator()
    {
        var handler = new PullSystemImageHandler(docker, NullLogger<PullSystemImageHandler>.Instance);

        var result = await handler.HandleAsync(Message(m => m.PullSystemImage = new PullSystemImage { ContainerId = "agg", Tag = Sha }), progress, Ct);

        Assert.Null(result.Error);
        Assert.Equal([$"ghcr.io/container-forest/aggregator:{Sha}"], docker.Pulls);
    }

    [Theory]
    [InlineData("agg", "main")]
    [InlineData("agg", "0.22.1")]
    [InlineData("pinned", "9f3e21c4b0a1d2e3f4a5b6c7d8e9f0a1b2c3d4e5")]
    [InlineData("redis", "9f3e21c4b0a1d2e3f4a5b6c7d8e9f0a1b2c3d4e5")]
    public async Task Pull_refuses_what_the_container_does_not_follow(string container, string tag)
    {
        var handler = new PullSystemImageHandler(docker, NullLogger<PullSystemImageHandler>.Instance);

        var result = await handler.HandleAsync(Message(m => m.PullSystemImage = new PullSystemImage { ContainerId = container, Tag = tag }), progress, Ct);

        Assert.Equal(ErrorCode.InvalidArgument, result.Error?.Code);
        Assert.Empty(docker.Pulls);
    }

    [Fact]
    public async Task Update_writes_the_plan_and_starts_the_helper_from_the_agents_own_image()
    {
        var result = await UpdateAsync("agg", "web");

        Assert.Null(result.Error);
        var helper = Assert.Single(docker.StartedHelpers);
        Assert.Equal("sha256:agent-old", helper.Image);
        Assert.Equal([UpdateHelper.Command, store.PlanPath(UpdateId)], helper.Command);
        Assert.Contains(new SystemMount("bind", "/var/run/docker.sock", "/var/run/docker.sock", false), helper.Mounts);
        Assert.Contains(new SystemMount("bind", "/opt/forest-agent", options.DataDirectory, false), helper.Mounts);
        Assert.Contains(new SystemMount("bind", "/srv/docker/forest", "/srv/docker/forest", true), helper.Mounts);
        Assert.Contains(new SystemMount("volume", "forest_aggregator-data", "/restore/0", false), helper.Mounts);

        var plan = store.ReadPlan(UpdateId)!;
        Assert.Equal(["agg", "web"], plan.Targets.Select(t => t.ContainerId));
        var aggregator = plan.Targets[0];
        Assert.Equal(("forest", "aggregator", "main", Sha, "sha256:old", "/restore/0"),
            (aggregator.Project, aggregator.Service, aggregator.MovingTag, aggregator.TargetTag, aggregator.OldImageId, aggregator.RestoreDirectory));
        Assert.Null(plan.Targets[1].RestoreDirectory);
        Assert.Equal(SystemUpdateState.Running, store.ReadProgress(UpdateId)!.State);
    }

    [Fact]
    public async Task Update_needs_the_build_pulled_first()
    {
        docker.Images.Clear();

        var result = await UpdateAsync("agg");

        Assert.Equal(ErrorCode.InvalidArgument, result.Error?.Code);
        Assert.Empty(docker.StartedHelpers);
    }

    [Fact]
    public async Task Update_refuses_another_agent_and_a_second_update()
    {
        docker.Containers["other-agent"] = FakeSystemUpdateDocker.Component("other-agent", "agent", "ghcr.io/container-forest/agent:main");
        docker.Images[$"ghcr.io/container-forest/agent:{Sha}"] = "sha256:agent-new";
        Assert.Equal(ErrorCode.InvalidArgument, (await UpdateAsync("other-agent")).Error?.Code);

        docker.Helpers.Add(new HelperContainer("h0", "0193c0de-0000-7000-8000-000000000000", Running: true));
        Assert.Equal(ErrorCode.Busy, (await UpdateAsync("web")).Error?.Code);
    }

    [Fact]
    public async Task Update_outside_a_container_fails_clearly()
    {
        var result = await Update(ownId: null).HandleAsync(
            Message(m => m.UpdateSystemContainers = new UpdateSystemContainers { UpdateId = UpdateId, Tag = Sha, ContainerIds = { "web" } }),
            progress,
            Ct);

        Assert.Equal(ErrorCode.CommandFailed, result.Error?.Code);
    }

    [Fact]
    public async Task Status_of_a_helper_that_is_gone_without_finishing_is_failed()
    {
        await UpdateAsync("web");
        docker.Helpers.Clear();
        var handler = new GetSystemUpdateHandler(docker, store, NullLogger<GetSystemUpdateHandler>.Instance);

        var result = await handler.HandleAsync(Message(m => m.GetSystemUpdate = new GetSystemUpdate { UpdateId = UpdateId }), progress, Ct);

        Assert.Equal(SystemUpdateState.Failed, result.SystemUpdate.State);
        Assert.Equal(ErrorCode.NotFound, (await handler.HandleAsync(
            Message(m => m.GetSystemUpdate = new GetSystemUpdate { UpdateId = "0193c0de-0000-7000-8000-00000000000f" }), progress, Ct)).Error?.Code);
    }
}

public sealed class UpdateHelperTests : IDisposable
{
    private const string Sha = "9f3e21c4b0a1d2e3f4a5b6c7d8e9f0a1b2c3d4e5";
    private const string UpdateId = "0193c0de-0000-7000-8000-000000000002";
    private readonly string root = Path.Combine(Path.GetTempPath(), $"cf-update-helper-test-{Guid.NewGuid():N}");
    private readonly FakeSystemUpdateDocker docker = new();
    private readonly FakeComposeRunner compose = new();
    private readonly SystemUpdateStore store;
    private readonly string restore;

    public UpdateHelperTests()
    {
        Directory.CreateDirectory(Path.Combine(root, "data"));
        store = new SystemUpdateStore(Path.Combine(root, "data"));
        restore = Path.Combine(root, "restore");
        Directory.CreateDirectory(restore);
        docker.Images[$"ghcr.io/container-forest/aggregator:{Sha}"] = "sha256:agg-new";
        docker.Images[$"ghcr.io/container-forest/web:{Sha}"] = "sha256:web-new";
        docker.Images["ghcr.io/container-forest/aggregator:main"] = "sha256:agg-old";
        docker.Images["ghcr.io/container-forest/web:main"] = "sha256:web-old";
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static SystemUpdateTarget Target(string component, string? restoreDirectory = null) => new(
        component, "forest-" + component + "-1", component, "forest", component, "/srv/docker/forest", ["/srv/docker/forest/compose.yaml"], [],
        $"ghcr.io/container-forest/{component}", "main", Sha, $"sha256:{component[..3]}-old", "forest-rollback-0193c0de", restoreDirectory);

    /// <summary>The service runs whatever its moving tag names now; <paramref name="healthy"/> decides how the new image does.</summary>
    private void Serve(string component, bool healthy) =>
        docker.Services[component] = () =>
        {
            var image = docker.Images[$"ghcr.io/container-forest/{component}:main"];
            var isNew = image.EndsWith("-new", StringComparison.Ordinal);
            return FakeSystemUpdateDocker.Component(
                component, component, $"ghcr.io/container-forest/{component}:main", image,
                restarts: isNew && !healthy ? 1 : 0, health: "healthy");
        };

    private async Task<int> RunAsync(params SystemUpdateTarget[] targets)
    {
        store.WritePlan(new SystemUpdatePlan(UpdateId, targets, 2, DateTimeOffset.UtcNow));
        var helper = new UpdateHelper(docker, compose, store, TimeProvider.System, NullLogger<UpdateHelper>.Instance)
        {
            PollInterval = TimeSpan.FromMilliseconds(10),
            StableFor = TimeSpan.Zero,
            RollbackTimeout = TimeSpan.FromSeconds(2),
        };
        return await helper.RunAsync(store.PlanPath(UpdateId), Ct);
    }

    [Fact]
    public async Task Updates_each_container_through_its_moving_tag()
    {
        Serve("aggregator", healthy: true);
        Serve("web", healthy: true);

        var exit = await RunAsync(Target("aggregator"), Target("web"));

        Assert.Equal(0, exit);
        var status = store.ReadProgress(UpdateId)!;
        Assert.Equal(SystemUpdateState.Succeeded, status.State);
        Assert.Equal(["aggregator", "web"], status.UpdatedContainerIds);
        Assert.Equal("sha256:agg-new", docker.Images["ghcr.io/container-forest/aggregator:main"]);
        Assert.Contains(("sha256:agg-old", "ghcr.io/container-forest/aggregator:forest-rollback-0193c0de"), docker.Tags);
        Assert.Contains("ghcr.io/container-forest/aggregator:forest-rollback-0193c0de", docker.Untagged);
        Assert.All(compose.Runs, r => Assert.Contains("--no-deps", r.Arguments));
        Assert.Equal(["aggregator", "web"], compose.Runs.Select(r => r.Arguments[^1]));
    }

    [Fact]
    public async Task Rolls_back_an_unhealthy_aggregator_with_its_database_and_leaves_the_rest()
    {
        Serve("aggregator", healthy: false);
        Serve("web", healthy: true);
        var database = Path.Combine(restore, UpdateHelper.DatabaseFile);
        File.WriteAllText(database, "migrated");
        File.WriteAllText(database + "-wal", "new wal");
        File.WriteAllText(database + UpdateHelper.BeforeMigrationSuffix, "before");

        var exit = await RunAsync(Target("aggregator", restore), Target("web"));

        Assert.Equal(1, exit);
        Assert.Equal(SystemUpdateState.RolledBack, store.ReadProgress(UpdateId)!.State);
        Assert.Equal("sha256:agg-old", docker.Images["ghcr.io/container-forest/aggregator:main"]);
        Assert.Equal("before", File.ReadAllText(database));
        Assert.False(File.Exists(database + "-wal"));
        Assert.Equal(["up", "stop", "up"], compose.Runs.Select(r => r.Operation.Split(' ')[^1]));
        Assert.Equal("sha256:web-old", docker.Images["ghcr.io/container-forest/web:main"]);
    }

    [Fact]
    public async Task An_agent_is_healthy_once_it_has_connected_again()
    {
        docker.Images[$"ghcr.io/container-forest/agent:{Sha}"] = "sha256:age-new";
        docker.Images["ghcr.io/container-forest/agent:main"] = "sha256:age-old";
        docker.Services["agent"] = () =>
        {
            var image = docker.Images["ghcr.io/container-forest/agent:main"];
            if (image == "sha256:age-new")
            {
                store.MarkConnected(DateTimeOffset.UtcNow.AddSeconds(1));
            }

            return FakeSystemUpdateDocker.Component("agent", "agent", "ghcr.io/container-forest/agent:main", image);
        };

        Assert.Equal(0, await RunAsync(Target("agent")));
    }
}

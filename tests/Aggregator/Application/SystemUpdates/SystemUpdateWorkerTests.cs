using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Backups;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.SystemUpdates;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.SystemUpdates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace ContainerForest.Aggregator.Application.Tests.SystemUpdates;

public sealed class SystemUpdateWorkerTests
{
    private const string Commit = "0123456789abcdef0123456789abcdef01234567";
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private readonly DockerEnvironment central = DockerEnvironment.Create("central", false, Start);
    private readonly DockerEnvironment edge1 = DockerEnvironment.Create("edge1", false, Start);
    private readonly DockerEnvironment edge2 = DockerEnvironment.Create("edge2", false, Start);
    private readonly InMemoryUpdateRuns runs = new();
    private readonly FakeUnitOfWork unitOfWork = new();
    private readonly FakeSystemUpdateChannel channel = new();
    private readonly FakeLocalBackups backups = new();
    private readonly MovableTime time = new(Start);
    private readonly SystemUpdateWorker worker;

    public SystemUpdateWorkerTests()
    {
        var environments = new InMemoryEnvironments();
        environments.Add(central);
        environments.Add(edge1);
        environments.Add(edge2);
        var services = new Dictionary<Type, object>
        {
            [typeof(IUpdateRunRepository)] = runs,
            [typeof(IUnitOfWork)] = unitOfWork,
            [typeof(SystemComponentDiscovery)] = new SystemComponentDiscovery(environments, new FakeAgentChannel(), backups),
        };
        channel.Saves = () => unitOfWork.Saves;
        worker = new SystemUpdateWorker(
            new Scopes(services),
            channel,
            backups,
            new SystemUpdateGate(),
            new SystemUpdateOptions { AgentParallelism = 1, HealthTimeoutSeconds = 60 },
            time,
            NullLogger<SystemUpdateWorker>.Instance);
    }

    [Fact]
    public async Task The_pull_step_pulls_every_item_and_ends_done()
    {
        var run = Plan();
        run.StartStep(false, time.GetUtcNow());

        await PassUntilAsync(() => run.StepState != UpdateStepState.Running);

        Assert.Equal(UpdateStepState.Done, run.StepState);
        Assert.All(run.Items, i => Assert.Equal(UpdateItemState.Pulled, i.State));
        Assert.Equal(run.Items.Count, channel.Pulls.Count);
        Assert.All(channel.Pulls, p => Assert.EndsWith(":" + Commit, p, StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failed_pull_fails_the_step_with_the_agents_reason()
    {
        var run = Plan();
        channel.PullError = new AgentCommandFailedException(edge1.Id, AgentErrorKind.Unsupported, "unknown command");
        run.StartStep(false, time.GetUtcNow());

        await PassUntilAsync(() => run.StepState != UpdateStepState.Running);

        Assert.Equal(UpdateStepState.Failed, run.StepState);
        Assert.All(run.Items, i => Assert.Contains("too old for self-updates", i.Message));
    }

    [Fact]
    public async Task The_backup_step_writes_the_local_archive()
    {
        var run = AtStep(UpdateStep.Backup);
        run.StartStep(false, time.GetUtcNow());

        await PassUntilAsync(() => run.StepState != UpdateStepState.Running);

        Assert.Equal(UpdateStepState.Done, run.StepState);
        Assert.Equal(42, run.BackupSizeBytes);
        Assert.Equal([run.BackupPath], backups.Written);
    }

    [Fact]
    public async Task The_aggregator_step_records_the_update_before_sending_it_and_follows_it_to_the_end()
    {
        var run = AtStep(UpdateStep.Aggregator);
        run.StartStep(false, time.GetUtcNow());

        await worker.RunOnceAsync(TestContext.Current.CancellationToken);

        var sent = Assert.Single(channel.Started);
        Assert.Equal(central.Id, sent.Environment);
        Assert.True(sent.SavesBefore > 0);
        var item = run.ItemsOfStep().Single();
        Assert.Equal(UpdateItemState.Updating, item.State);
        Assert.Equal(sent.UpdateId, item.AgentUpdateId);

        channel.Statuses[sent.UpdateId] = new AgentUpdateStatus(AgentUpdateState.Running, ["10:00:00 Updating"], []);
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal("10:00:00 Updating", item.Message);

        channel.Statuses[sent.UpdateId] = new AgentUpdateStatus(AgentUpdateState.Succeeded, ["10:00:30 Done."], [item.ContainerId]);
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateItemState.Updated, item.State);
        Assert.Equal(UpdateStepState.Done, run.StepState);
    }

    [Fact]
    public async Task A_rollback_is_recorded_as_such()
    {
        var run = AtStep(UpdateStep.Aggregator);
        run.StartStep(false, time.GetUtcNow());
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        var sent = Assert.Single(channel.Started);

        channel.Statuses[sent.UpdateId] = new AgentUpdateStatus(AgentUpdateState.RolledBack, ["not healthy", "Rolled back."], []);
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);

        var item = run.ItemsOfStep().Single();
        Assert.Equal(UpdateItemState.RolledBack, item.State);
        Assert.Equal("Rolled back.", item.Message);
        Assert.Equal("not healthy\nRolled back.", item.Log);
        Assert.Equal(UpdateStepState.Failed, run.StepState);
    }

    [Fact]
    public async Task Agents_update_a_few_at_a_time_with_the_aggregators_host_last()
    {
        var run = AtStep(UpdateStep.Agents);
        run.StartStep(false, time.GetUtcNow());

        var order = new List<EnvironmentId>();
        for (var pass = 0; pass < 10 && run.StepState == UpdateStepState.Running; pass++)
        {
            await worker.RunOnceAsync(TestContext.Current.CancellationToken);
            Assert.True(run.ItemsOfStep().Count(i => i.State == UpdateItemState.Updating) <= 1);
            foreach (var sent in channel.Started.Skip(order.Count))
            {
                order.Add(sent.Environment);
                channel.Statuses[sent.UpdateId] = new AgentUpdateStatus(AgentUpdateState.Succeeded, [], sent.ContainerIds);
            }
        }

        Assert.Equal(UpdateStepState.Done, run.StepState);
        Assert.Equal(3, order.Count);
        Assert.Equal(central.Id, order[^1]);
    }

    [Fact]
    public async Task A_host_that_does_not_answer_is_waited_for_and_then_given_up()
    {
        var run = AtStep(UpdateStep.Aggregator);
        run.StartStep(false, time.GetUtcNow());
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        channel.StatusError = new AgentOfflineException(central.Id);

        time.Now += TimeSpan.FromMinutes(5);
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal(UpdateItemState.Updating, run.ItemsOfStep().Single().State);

        time.Now += TimeSpan.FromSeconds(60) + SystemUpdateWorker.LostAfter;
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal(UpdateItemState.Failed, run.ItemsOfStep().Single().State);
    }

    [Fact]
    public async Task An_update_the_host_never_heard_of_fails_after_a_minute()
    {
        var run = AtStep(UpdateStep.Aggregator);
        run.StartStep(false, time.GetUtcNow());
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        channel.StatusError = new AgentCommandFailedException(central.Id, AgentErrorKind.NotFound, "no such update");

        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Equal(UpdateItemState.Updating, run.ItemsOfStep().Single().State);

        time.Now += SystemUpdateWorker.UnknownAfter + TimeSpan.FromSeconds(1);
        await worker.RunOnceAsync(TestContext.Current.CancellationToken);
        Assert.Contains("did not start", run.ItemsOfStep().Single().Message);
    }

    [Fact]
    public async Task A_command_the_host_refuses_fails_its_items_at_once()
    {
        var run = AtStep(UpdateStep.Aggregator);
        channel.StartError = new AgentCommandFailedException(central.Id, AgentErrorKind.Busy, "Another update is running.");
        run.StartStep(false, time.GetUtcNow());

        await worker.RunOnceAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UpdateItemState.Failed, run.ItemsOfStep().Single().State);
        Assert.Equal(UpdateStepState.Failed, run.StepState);
    }

    private UpdateRun Plan()
    {
        var run = UpdateRun.Start(
            null,
            "admin",
            UpdateChannel.Main,
            Commit,
            "main @ 0123456",
            central.Id,
            "/data/backups/forest-update.tar.gz",
            null,
            [
                Draft(SystemComponent.Aggregator, central),
                Draft(SystemComponent.Agent, central),
                Draft(SystemComponent.Agent, edge1),
                Draft(SystemComponent.Agent, edge2),
            ],
            time.GetUtcNow());
        runs.Add(run);
        return run;
    }

    private UpdateRun AtStep(UpdateStep step)
    {
        var run = Plan();
        var now = time.GetUtcNow();
        run.StartStep(false, now);
        foreach (var item in run.Items)
        {
            item.PullSucceeded(now);
        }

        run.SettleStep();
        run.Advance(now);
        while (run.Step != step)
        {
            if (run.Step != UpdateStep.Backup)
            {
                run.StartStep(false, now);
                foreach (var item in run.ItemsOfStep())
                {
                    item.UpdateSent(Guid.NewGuid().ToString("D"), item.ContainerId, now);
                    item.UpdateFinished(UpdateItemState.Updated, [], null, now);
                }

                run.SettleStep();
            }

            run.Advance(now);
        }

        return run;
    }

    private async Task PassUntilAsync(Func<bool> done)
    {
        for (var pass = 0; pass < 200 && !done(); pass++)
        {
            await worker.RunOnceAsync(TestContext.Current.CancellationToken);
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    private static UpdateRunItemDraft Draft(SystemComponent component, DockerEnvironment environment) => new(
        component,
        environment.Id,
        environment.Name,
        $"{environment.Name}-{component}".ToLowerInvariant(),
        $"forest-{component}-1".ToLowerInvariant(),
        "forest",
        component.ToString().ToLowerInvariant(),
        $"ghcr.io/container-forest/{component.ToString().ToLowerInvariant()}:main",
        "main @ fedcba9");

    private sealed class MovableTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Scopes(Dictionary<Type, object> services) : IServiceScopeFactory, IServiceScope, IServiceProvider
    {
        public IServiceScope CreateScope() => this;

        public IServiceProvider ServiceProvider => this;

        public object? GetService(Type serviceType) => services.GetValueOrDefault(serviceType);

        public void Dispose()
        {
        }
    }
}

internal sealed class InMemoryUpdateRuns : IUpdateRunRepository
{
    private readonly List<UpdateRun> items = [];

    public void Add(UpdateRun run) => items.Add(run);

    public Task<UpdateRun?> FindAsync(UpdateRunId id, CancellationToken cancellationToken) =>
        Task.FromResult(items.FirstOrDefault(r => r.Id == id));

    public Task<UpdateRun?> FindActiveAsync(CancellationToken cancellationToken) =>
        Task.FromResult(items.LastOrDefault(r => r.IsActive));

    public Task<UpdateRun?> FindLatestAsync(CancellationToken cancellationToken) =>
        Task.FromResult(items.LastOrDefault());
}

internal sealed class FakeSystemUpdateChannel : ISystemUpdateChannel
{
    public List<string> Pulls { get; } = [];

    public List<(EnvironmentId Environment, string UpdateId, IReadOnlyList<string> ContainerIds, int SavesBefore)> Started { get; } = [];

    public Dictionary<string, AgentUpdateStatus> Statuses { get; } = [];

    public Exception? PullError { get; set; }

    public Exception? StartError { get; set; }

    public Exception? StatusError { get; set; }

    public Func<int> Saves { get; set; } = () => 0;

    public Task PullAsync(EnvironmentId environmentId, string containerId, string tag, Action<string> onProgress, CancellationToken cancellationToken)
    {
        lock (Pulls)
        {
            Pulls.Add($"{containerId}:{tag}");
        }

        onProgress("Downloading");
        return PullError is null ? Task.CompletedTask : Task.FromException(PullError);
    }

    public Task StartAsync(
        EnvironmentId environmentId, string updateId, IReadOnlyList<string> containerIds, string tag, TimeSpan healthTimeout, CancellationToken cancellationToken)
    {
        if (StartError is not null)
        {
            return Task.FromException(StartError);
        }

        Started.Add((environmentId, updateId, containerIds, Saves()));
        return Task.CompletedTask;
    }

    public Task<AgentUpdateStatus> GetStatusAsync(EnvironmentId environmentId, string updateId, CancellationToken cancellationToken) =>
        StatusError is not null
            ? Task.FromException<AgentUpdateStatus>(StatusError)
            : Task.FromResult(Statuses.GetValueOrDefault(updateId) ?? new AgentUpdateStatus(AgentUpdateState.Running, [], []));
}

internal sealed class FakeLocalBackups : ILocalBackupWriter
{
    public List<string> Written { get; } = [];

    public string DataDirectory => "/data";

    public Task<long> WriteAsync(string path, CancellationToken cancellationToken)
    {
        Written.Add(path);
        return Task.FromResult(42L);
    }
}

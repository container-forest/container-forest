using System.Collections.Concurrent;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Backups;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Domain.Backups;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.SystemUpdates;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ContainerForest.Aggregator.Application.SystemUpdates;

/// <summary>
/// Carries the active run forward (ADR-0027): one pass every few seconds sends what a running step needs and records
/// what the hosts report. Its state is the database, so an aggregator that replaced the old one continues the run;
/// only pulls and the backup run in memory, and a pass starts them again when they are lost with the process.
/// </summary>
public sealed partial class SystemUpdateWorker(
    IServiceScopeFactory scopes,
    ISystemUpdateChannel channel,
    ILocalBackupWriter backups,
    SystemUpdateGate gate,
    SystemUpdateOptions options,
    TimeProvider time,
    ILogger<SystemUpdateWorker> logger)
{
    /// <summary>How long an update may go unanswered (its host offline) beyond the health timeout before it counts as lost.</summary>
    public static readonly TimeSpan LostAfter = TimeSpan.FromMinutes(10);

    /// <summary>How long a host may not know an update that was sent before it counts as never started.</summary>
    public static readonly TimeSpan UnknownAfter = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<(UpdateRunId Run, int Sequence), PullJob> pulls = new();
    private BackupJob? backup;

    private TimeSpan HealthTimeout => TimeSpan.FromSeconds(options.HealthTimeoutSeconds);

    public async Task RunOnceAsync(CancellationToken cancellationToken)
    {
        using var _ = await gate.EnterAsync(cancellationToken);
        await using var scope = scopes.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var runs = services.GetRequiredService<IUpdateRunRepository>();
        var unitOfWork = services.GetRequiredService<IUnitOfWork>();
        var run = await runs.FindActiveAsync(cancellationToken);
        if (run is null || run.StepState != UpdateStepState.Running)
        {
            return;
        }

        switch (run.Step)
        {
            case UpdateStep.Pull:
                PassPull(run);
                break;
            case UpdateStep.Backup:
                PassBackup(run);
                break;
            case UpdateStep.Aggregator or UpdateStep.Agents or UpdateStep.DiscordBot:
                await PassUpdateAsync(run, services.GetRequiredService<SystemComponentDiscovery>(), unitOfWork, cancellationToken);
                break;
        }

        run.SettleStep();
        await unitOfWork.SaveChangesAsync(cancellationToken);
    }

    private void PassPull(UpdateRun run)
    {
        var now = time.GetUtcNow();
        foreach (var item in run.ItemsOfStep())
        {
            var key = (run.Id, item.Sequence);
            if (item.State == UpdateItemState.Pending || (item.State == UpdateItemState.Pulling && !pulls.ContainsKey(key)))
            {
                pulls[key] = StartPull(run.TargetTag, item);
                item.PullStarted(now);
                continue;
            }

            if (item.State != UpdateItemState.Pulling || !pulls.TryGetValue(key, out var job))
            {
                continue;
            }

            if (!job.Task.IsCompleted)
            {
                if (job.LastLine is { } line)
                {
                    item.PullProgress(line);
                }

                continue;
            }

            pulls.TryRemove(key, out var _);
            if (job.Task.Result is { } problem)
            {
                item.Fail(problem, now);
            }
            else
            {
                item.PullSucceeded(now);
            }
        }
    }

    private PullJob StartPull(string tag, UpdateRunItem item)
    {
        var job = new PullJob();
        job.Task = Task.Run(async () =>
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var discovery = scope.ServiceProvider.GetRequiredService<SystemComponentDiscovery>();
                var containerId = await discovery.FindContainerAsync(item.EnvironmentId, item.Component, item.Project, item.Service, CancellationToken.None)
                    ?? item.ContainerId;
                await channel.PullAsync(item.EnvironmentId, containerId, tag, line => job.LastLine = line, CancellationToken.None);
                return null;
            }
            catch (AgentException exception)
            {
                return Describe(exception);
            }
            catch (Exception exception)
            {
                LogPullFailed(exception, item.ContainerName);
                return "The pull failed; see the aggregator's log.";
            }
        });
        return job;
    }

    private void PassBackup(UpdateRun run)
    {
        if (backup is null || backup.RunId != run.Id)
        {
            backup = StartBackup(run);
            return;
        }

        if (!backup.Task.IsCompleted)
        {
            return;
        }

        var result = backup.Task.Result;
        backup = null;
        if (result.SizeBytes is { } size)
        {
            run.BackupSucceeded(size, result.ObjectKey, result.Message);
        }
        else
        {
            run.BackupFailed(result.Message ?? "The backup failed.");
        }
    }

    private BackupJob StartBackup(UpdateRun run)
    {
        var path = run.BackupPath;
        var upload = run.UploadBackup;
        return new BackupJob(run.Id, Task.Run(async () =>
        {
            long size;
            try
            {
                size = await backups.WriteAsync(path, CancellationToken.None);
            }
            catch (BackupFailedException exception)
            {
                return new BackupResult(null, null, exception.Message);
            }
            catch (Exception exception)
            {
                LogBackupFailed(exception);
                return new BackupResult(null, null, "The backup failed; see the aggregator's log.");
            }

            if (!upload)
            {
                return new BackupResult(size, null, null);
            }

            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var finished = await scope.ServiceProvider.GetRequiredService<BackupRunner>().RunAsync(BackupTrigger.Manual, CancellationToken.None);
                return finished switch
                {
                    null => new BackupResult(size, null, "Not uploaded: another backup was running. The local backup is there."),
                    { Error: { } error } => new BackupResult(size, null, $"Not uploaded: {error} The local backup is there."),
                    _ => new BackupResult(size, finished.ObjectKey, null),
                };
            }
            catch (Exception exception)
            {
                LogBackupFailed(exception);
                return new BackupResult(size, null, "Not uploaded; see the aggregator's log. The local backup is there.");
            }
        }));
    }

    private async Task PassUpdateAsync(
        UpdateRun run, SystemComponentDiscovery discovery, IUnitOfWork unitOfWork, CancellationToken cancellationToken)
    {
        var items = run.ItemsOfStep().ToList();
        foreach (var group in items.Where(i => i.State == UpdateItemState.Updating).GroupBy(i => (i.EnvironmentId, i.AgentUpdateId)).ToList())
        {
            await PollAsync(group.Key.EnvironmentId, group.Key.AgentUpdateId!, group.ToList(), cancellationToken);
        }

        var queued = items.Where(i => i.State == UpdateItemState.Queued).ToList();
        if (queued.Count == 0)
        {
            return;
        }

        IEnumerable<IGrouping<EnvironmentId, UpdateRunItem>> next;
        if (run.Step == UpdateStep.Agents)
        {
            // A few at a time, the aggregator's own host last: the others keep a host that reports to them.
            var updating = items.Count(i => i.State == UpdateItemState.Updating);
            var others = queued.Where(i => i.EnvironmentId != run.AggregatorEnvironmentId).ToList();
            var batch = others.Count > 0
                ? others.Take(Math.Max(0, options.AgentParallelism - updating))
                : updating == 0 ? queued : [];
            next = batch.GroupBy(i => i.EnvironmentId);
        }
        else
        {
            // Every host at once; the aggregator's own last, since sending to it ends this process soon after.
            next = queued.GroupBy(i => i.EnvironmentId).OrderBy(g => g.Key == run.AggregatorEnvironmentId);
        }

        foreach (var group in next.ToList())
        {
            await SendAsync(run.TargetTag, group.Key, group.ToList(), discovery, unitOfWork, cancellationToken);
        }
    }

    private async Task SendAsync(
        string tag,
        EnvironmentId environmentId,
        IReadOnlyList<UpdateRunItem> items,
        SystemComponentDiscovery discovery,
        IUnitOfWork unitOfWork,
        CancellationToken cancellationToken)
    {
        var updateId = Guid.NewGuid().ToString("D");
        try
        {
            var containerIds = new List<string>();
            foreach (var item in items)
            {
                var current = await discovery.FindContainerAsync(environmentId, item.Component, item.Project, item.Service, cancellationToken)
                    ?? item.ContainerId;
                containerIds.Add(current);
                item.UpdateSent(updateId, current, time.GetUtcNow());
            }

            // Recorded first: an aggregator that replaces itself must know what to ask the host about.
            await unitOfWork.SaveChangesAsync(cancellationToken);
            await channel.StartAsync(environmentId, updateId, containerIds, tag, HealthTimeout, cancellationToken);
        }
        catch (AgentException exception)
        {
            foreach (var item in items)
            {
                item.Fail(Describe(exception), time.GetUtcNow());
            }
        }
    }

    private async Task PollAsync(EnvironmentId environmentId, string updateId, IReadOnlyList<UpdateRunItem> items, CancellationToken cancellationToken)
    {
        var now = time.GetUtcNow();
        var sentAt = items.Min(i => i.ChangedAt);
        AgentUpdateStatus status;
        try
        {
            status = await channel.GetStatusAsync(environmentId, updateId, cancellationToken);
        }
        catch (AgentCommandFailedException exception) when (exception.Kind == AgentErrorKind.NotFound)
        {
            // Right after the command a host may not have written the status yet.
            if (now - sentAt > UnknownAfter)
            {
                Fail("The host has no record of this update: it did not start.");
            }

            return;
        }
        catch (AgentCommandFailedException exception) when (exception.Kind == AgentErrorKind.Unsupported)
        {
            Fail(Describe(exception));
            return;
        }
        catch (AgentException)
        {
            // The host is restarting its agent, or the aggregator has just started: ask again on the next pass.
            if (now - sentAt > HealthTimeout + LostAfter)
            {
                Fail($"No answer from the host for {(now - sentAt).TotalMinutes:0} minutes; check it by hand.");
            }

            return;
        }

        foreach (var item in items)
        {
            switch (status.State)
            {
                case AgentUpdateState.Running:
                    item.UpdateProgress(status.Log);
                    break;
                case var _ when status.UpdatedContainerIds.Contains(item.ContainerId):
                    item.UpdateFinished(UpdateItemState.Updated, status.Log, null, now);
                    break;
                case AgentUpdateState.Succeeded:
                    item.UpdateFinished(UpdateItemState.Failed, status.Log, "The host reports the update done, but not of this container.", now);
                    break;
                case AgentUpdateState.RolledBack:
                    item.UpdateFinished(UpdateItemState.RolledBack, status.Log, null, now);
                    break;
                default:
                    item.UpdateFinished(UpdateItemState.Failed, status.Log, null, now);
                    break;
            }
        }

        void Fail(string message)
        {
            foreach (var item in items)
            {
                item.Fail(message, now);
            }
        }
    }

    private static string Describe(AgentException exception) => exception switch
    {
        AgentCommandFailedException { Kind: AgentErrorKind.Unsupported } =>
            "The agent on this host is too old for self-updates; update it by hand once.",
        AgentCommandFailedException { Kind: AgentErrorKind.Busy } => $"The host is busy: {exception.Message}",
        _ => exception.Message,
    };

    [LoggerMessage(Level = LogLevel.Error, Message = "Pulling the new image of {Container} failed")]
    private partial void LogPullFailed(Exception exception, string container);

    [LoggerMessage(Level = LogLevel.Error, Message = "The update's backup failed")]
    private partial void LogBackupFailed(Exception exception);

    private sealed class PullJob
    {
        public Task<string?> Task { get; set; } = null!;

        public volatile string? LastLine;
    }

    private sealed record BackupJob(UpdateRunId RunId, Task<BackupResult> Task);

    /// <param name="SizeBytes">Null when the local backup failed.</param>
    private sealed record BackupResult(long? SizeBytes, string? ObjectKey, string? Message);
}

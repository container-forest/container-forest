using System.Globalization;
using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Audit;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Domain.Audit;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.SystemUpdates;

namespace ContainerForest.Aggregator.Application.SystemUpdates;

/// <param name="Run">The active run, or else the newest finished one; null before the first.</param>
/// <param name="BackupDirectory">Where a run's local backup goes, inside the aggregator's container.</param>
public sealed record SystemUpdateOverview(IReadOnlyList<SystemHost> Hosts, UpdateRun? Run, string BackupDirectory);

/// <param name="Label">For people; by default the version, or "main @ " and the short hash.</param>
/// <param name="ContainerIds">Only these containers of the chosen components; null for all of them.</param>
public sealed record SystemUpdateStart(
    UpdateChannel Channel,
    string Tag,
    string? Label,
    IReadOnlyCollection<SystemComponent> Components,
    IReadOnlyCollection<string>? ContainerIds);

/// <summary>The self-update wizard's actions (ADR-0027). Administrators only; every change is audited.</summary>
public sealed class SystemUpdateService(
    CurrentActor currentActor,
    SystemComponentDiscovery discovery,
    IReleaseCatalog releases,
    IUpdateRunRepository runs,
    ILocalBackupWriter backups,
    SystemUpdateGate gate,
    IAuditTrail audit,
    IUnitOfWork unitOfWork,
    TimeProvider time)
{
    public const string AuditSection = "system-update";
    public const string BackupsDirectoryName = "backups";

    public async Task<SystemUpdateOverview> GetOverviewAsync(CancellationToken cancellationToken)
    {
        await currentActor.GetAdministratorAsync(cancellationToken);
        var hosts = await discovery.DiscoverAsync(cancellationToken);
        var run = await runs.FindActiveAsync(cancellationToken) ?? await runs.FindLatestAsync(cancellationToken);
        return new SystemUpdateOverview(hosts, run, Path.Combine(backups.DataDirectory, BackupsDirectoryName));
    }

    /// <summary>The active run, or else the newest one: what the wizard polls while a step runs.</summary>
    public async Task<UpdateRun?> GetRunAsync(CancellationToken cancellationToken)
    {
        await currentActor.GetAdministratorAsync(cancellationToken);
        return await runs.FindActiveAsync(cancellationToken) ?? await runs.FindLatestAsync(cancellationToken);
    }

    public async Task<ReleaseList> GetReleasesAsync(string? runningRevision, CancellationToken cancellationToken)
    {
        await currentActor.GetAdministratorAsync(cancellationToken);
        return await releases.GetAsync(runningRevision, cancellationToken);
    }

    /// <summary>Plans a run: finds the chosen components on their hosts now. Nothing changes until its first step starts.</summary>
    /// <exception cref="DomainConflictException">Another run is active.</exception>
    public Task<UpdateRun> StartAsync(SystemUpdateStart start, CancellationToken cancellationToken)
    {
        var draft = new AuditDraft(AuditAction.SystemUpdateStarted, new SettingsAuditTarget(AuditSection));
        return audit.RunAsync(draft, async () =>
        {
            var actor = await currentActor.GetAdministratorAsync(cancellationToken);
            using var _ = await gate.EnterAsync(cancellationToken);
            if (await runs.FindActiveAsync(cancellationToken) is not null)
            {
                throw new DomainConflictException("Another update is in progress; finish or cancel it first.");
            }

            if (start.Components.Count == 0)
            {
                throw new DomainValidationException("Choose at least one component.");
            }

            var hosts = await discovery.DiscoverAsync(cancellationToken);
            var chosen = hosts
                .SelectMany(h => h.Components.Select(c => (Host: h, Component: c)))
                .Where(x => start.Components.Contains(x.Component.Component))
                .Where(x => start.ContainerIds is null || start.ContainerIds.Contains(x.Component.ContainerId))
                .OrderBy(x => x.Component.Component)
                .ThenBy(x => x.Host.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (chosen.Count == 0)
            {
                throw new DomainValidationException("None of the chosen components was found on a connected host.");
            }

            var aggregator = hosts.SelectMany(h => h.Components.Select(c => (Host: h, Component: c)))
                .FirstOrDefault(x => x.Component.Component == SystemComponent.Aggregator);
            var now = time.GetUtcNow();
            var fileName = $"forest-update-{now.UtcDateTime.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture)}.tar.gz";
            var label = string.IsNullOrWhiteSpace(start.Label)
                ? start.Channel == UpdateChannel.Main && start.Tag.Length >= 7 ? $"main @ {start.Tag[..7]}" : start.Tag
                : start.Label.Trim();

            var run = UpdateRun.Start(
                actor.User.Id,
                actor.User.UserName,
                start.Channel,
                start.Tag,
                label,
                aggregator.Host?.Id,
                Path.Combine(backups.DataDirectory, BackupsDirectoryName, fileName),
                HostPath(aggregator.Component?.DataHostPath, fileName),
                chosen.Select(x => new UpdateRunItemDraft(
                    x.Component.Component,
                    x.Host.Id,
                    x.Host.Name,
                    x.Component.ContainerId,
                    x.Component.ContainerName,
                    x.Component.Project,
                    x.Component.Service,
                    x.Component.Image,
                    x.Component.FromLabel)),
                now);
            draft.Details = $"{label}: {string.Join(", ", chosen.Select(x => $"{x.Component.ContainerName} on {x.Host.Name}"))}";
            runs.Add(run);
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return run;
        }, cancellationToken);
    }

    /// <summary>Starts the current step, or tries again what failed in it.</summary>
    public Task<UpdateRun> StartStepAsync(UpdateRunId id, bool uploadBackup, CancellationToken cancellationToken) =>
        ChangeAsync(id, AuditAction.SystemUpdateStepStarted, (run, now) =>
        {
            run.StartStep(uploadBackup, now);
            return $"{run.TargetLabel}: {run.Step}";
        }, cancellationToken);

    public Task<UpdateRun> AdvanceAsync(UpdateRunId id, CancellationToken cancellationToken) =>
        ChangeAsync(id, null, (run, now) =>
        {
            run.Advance(now);
            return null;
        }, cancellationToken);

    public Task<UpdateRun> SkipItemAsync(UpdateRunId id, int sequence, CancellationToken cancellationToken) =>
        ChangeAsync(id, AuditAction.SystemUpdateItemSkipped, (run, now) =>
        {
            var item = run.GetItem(sequence);
            run.SkipItem(sequence, now);
            return $"{run.TargetLabel}: {item.ContainerName} on {item.EnvironmentName}";
        }, cancellationToken);

    public Task<UpdateRun> CancelAsync(UpdateRunId id, CancellationToken cancellationToken) =>
        ChangeAsync(id, AuditAction.SystemUpdateCancelled, (run, now) =>
        {
            run.Cancel(now);
            return $"{run.TargetLabel}, at {run.Step}";
        }, cancellationToken);

    /// <param name="deleteBackup">Remove the run's local backup: everything works on the new version.</param>
    public Task<UpdateRun> CompleteAsync(UpdateRunId id, bool deleteBackup, CancellationToken cancellationToken) =>
        ChangeAsync(id, AuditAction.SystemUpdateCompleted, (run, now) =>
        {
            run.Complete(deleteBackup, now);
            if (run.BackupDeleted)
            {
                try
                {
                    File.Delete(run.BackupPath);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    throw new DomainConflictException($"Could not delete the backup: {exception.Message}");
                }
            }

            return $"{run.TargetLabel}{(run.BackupDeleted ? ", local backup deleted" : "")}";
        }, cancellationToken);

    /// <summary>Deletes the local backup of a finished run that kept it.</summary>
    public Task<UpdateRun> DeleteBackupAsync(UpdateRunId id, CancellationToken cancellationToken)
    {
        var draft = new AuditDraft(AuditAction.SystemUpdateCompleted, new SettingsAuditTarget(AuditSection));
        return audit.RunAsync(draft, async () =>
        {
            await currentActor.GetAdministratorAsync(cancellationToken);
            using var _ = await gate.EnterAsync(cancellationToken);
            var run = await runs.FindAsync(id, cancellationToken) ?? throw new NotFoundException(nameof(UpdateRun), id);
            if (run.IsActive || run.BackupSizeBytes is null || run.BackupDeleted)
            {
                throw new DomainConflictException("There is no kept backup of a finished run to delete.");
            }

            File.Delete(run.BackupPath);
            run.MarkBackupDeleted();
            draft.Details = $"{run.TargetLabel}: local backup deleted";
            await unitOfWork.SaveChangesAsync(cancellationToken);
            return run;
        }, cancellationToken);
    }

    private async Task<UpdateRun> ChangeAsync(
        UpdateRunId id, AuditAction? action, Func<UpdateRun, DateTimeOffset, string?> change, CancellationToken cancellationToken)
    {
        async Task<UpdateRun> Work(AuditDraft? draft)
        {
            await currentActor.GetAdministratorAsync(cancellationToken);
            using var _ = await gate.EnterAsync(cancellationToken);
            var run = await runs.FindAsync(id, cancellationToken) ?? throw new NotFoundException(nameof(UpdateRun), id);
            var details = change(run, time.GetUtcNow());
            if (draft is not null)
            {
                draft.Details = details;
            }

            await unitOfWork.SaveChangesAsync(cancellationToken);
            return run;
        }

        if (action is not { } audited)
        {
            return await Work(null);
        }

        var draft = new AuditDraft(audited, new SettingsAuditTarget(AuditSection));
        return await audit.RunAsync(draft, () => Work(draft), cancellationToken);
    }

    private static string? HostPath(string? dataHostPath, string fileName) => dataHostPath switch
    {
        null => null,
        _ when dataHostPath.StartsWith("volume ", StringComparison.Ordinal) => $"{BackupsDirectoryName}/{fileName} in {dataHostPath}",
        _ => $"{dataHostPath.TrimEnd('/')}/{BackupsDirectoryName}/{fileName}",
    };
}

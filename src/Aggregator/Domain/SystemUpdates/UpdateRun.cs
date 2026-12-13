using ContainerForest.Aggregator.Domain.Common;

namespace ContainerForest.Aggregator.Domain.SystemUpdates;

/// <summary>The steps of a run, in order (ADR-0027). A step with nothing to do is passed over.</summary>
public enum UpdateStep
{
    /// <summary>Every host pulls the new images; nothing changes yet.</summary>
    Pull,

    /// <summary>An unencrypted archive of the aggregator's data in its data directory, and optionally the bucket.</summary>
    Backup,

    /// <summary>The aggregator and the panel's web server.</summary>
    Aggregator,

    Agents,
    DiscordBot,

    /// <summary>Everything is done; the run waits for the administrator to keep or delete the local backup.</summary>
    Finish,
}

public enum UpdateStepState
{
    /// <summary>Waiting for the administrator to start it.</summary>
    Ready,
    Running,
    Done,

    /// <summary>Over, with something failed: retry it, skip what failed, or go on.</summary>
    Failed,
}

public enum UpdateRunStatus
{
    Active,
    Completed,
    Cancelled,
}

public enum UpdateItemState
{
    /// <summary>Not pulled yet.</summary>
    Pending,
    Pulling,
    Pulled,

    /// <summary>Its update step has started; it waits for its turn.</summary>
    Queued,

    /// <summary>The agent's helper is replacing it.</summary>
    Updating,
    Updated,

    /// <summary>The new version was not healthy; the old one runs again.</summary>
    RolledBack,
    Failed,

    /// <summary>Left as it is: the administrator chose so, or it cannot take the target.</summary>
    Skipped,
}

/// <summary>
/// One self-update of the system (ADR-0027): what is installed, on which containers, and how far it got. Kept in the
/// database so that it outlives the aggregator it replaces: the new aggregator picks the run up where the old one left it.
/// </summary>
public sealed class UpdateRun : Entity<UpdateRunId>
{
    public const int MaxTagLength = 64;
    public const int MaxLabelLength = 128;
    public const int MaxPathLength = 512;

    private readonly List<UpdateRunItem> items = [];

    private UpdateRun(
        UpdateRunId id,
        UserId? startedBy,
        string startedByName,
        DateTimeOffset createdAt,
        UpdateChannel channel,
        string targetTag,
        string targetLabel,
        EnvironmentId? aggregatorEnvironmentId,
        string backupPath,
        string? backupHostPath)
        : base(id)
    {
        StartedBy = startedBy;
        StartedByName = startedByName;
        CreatedAt = createdAt;
        Channel = channel;
        TargetTag = targetTag;
        TargetLabel = targetLabel;
        AggregatorEnvironmentId = aggregatorEnvironmentId;
        BackupPath = backupPath;
        BackupHostPath = backupHostPath;
        Status = UpdateRunStatus.Active;
        Step = UpdateStep.Pull;
        StepState = UpdateStepState.Ready;
    }

    // For EF Core.
    private UpdateRun()
    {
        StartedByName = null!;
        TargetTag = null!;
        TargetLabel = null!;
        BackupPath = null!;
    }

    public UserId? StartedBy { get; private init; }

    public string StartedByName { get; private init; }

    public DateTimeOffset CreatedAt { get; private init; }

    public DateTimeOffset? FinishedAt { get; private set; }

    public UpdateChannel Channel { get; private init; }

    /// <summary>The immutable tag every host installs: a version, or a full commit hash on <see cref="UpdateChannel.Main"/>.</summary>
    public string TargetTag { get; private init; }

    /// <summary>For people: "0.9.0", or "main @ 1a2b3c4".</summary>
    public string TargetLabel { get; private init; }

    /// <summary>The host of the aggregator: its agent is updated last, so the others are not left without one to report to.</summary>
    public EnvironmentId? AggregatorEnvironmentId { get; private init; }

    public UpdateRunStatus Status { get; private set; }

    public UpdateStep Step { get; private set; }

    public UpdateStepState StepState { get; private set; }

    public DateTimeOffset? StepStartedAt { get; private set; }

    /// <summary>A message about the step as a whole, e.g. why the backup failed.</summary>
    public string? StepMessage { get; private set; }

    /// <summary>Where the local backup goes, inside the aggregator's container.</summary>
    public string BackupPath { get; private init; }

    /// <summary>The same place as the host sees it, when the data directory is a mount the agent reported.</summary>
    public string? BackupHostPath { get; private init; }

    public long? BackupSizeBytes { get; private set; }

    /// <summary>Also upload the backup to the bucket of scheduled backups.</summary>
    public bool UploadBackup { get; private set; }

    public string? BackupObjectKey { get; private set; }

    public bool BackupDeleted { get; private set; }

    public IReadOnlyList<UpdateRunItem> Items => items.OrderBy(i => i.Sequence).ToList();

    public bool IsActive => Status == UpdateRunStatus.Active;

    public static UpdateRun Start(
        UserId? startedBy,
        string startedByName,
        UpdateChannel channel,
        string targetTag,
        string targetLabel,
        EnvironmentId? aggregatorEnvironmentId,
        string backupPath,
        string? backupHostPath,
        IEnumerable<UpdateRunItemDraft> drafts,
        DateTimeOffset now)
    {
        if (!SystemImageTag.IsTarget(channel, targetTag))
        {
            throw new DomainValidationException(channel == UpdateChannel.Main
                ? "A build of main is named by its full commit hash."
                : "A release is named by its version, X.Y.Z.");
        }

        var run = new UpdateRun(
            UpdateRunId.New(), startedBy, startedByName, now, channel, targetTag, Cut(targetLabel, MaxLabelLength),
            aggregatorEnvironmentId, backupPath, backupHostPath);
        var sequence = 0;
        foreach (var draft in drafts)
        {
            var refusal = SystemImageTag.Parse(draft.Image).Refuses(channel, targetTag);
            run.items.Add(new UpdateRunItem(++sequence, draft, refusal is null ? UpdateItemState.Pending : UpdateItemState.Skipped, refusal, now));
        }

        if (run.items.All(i => i.State == UpdateItemState.Skipped))
        {
            throw new DomainValidationException("None of the chosen containers can take this version.");
        }

        return run;
    }

    public UpdateRunItem GetItem(int sequence) =>
        items.SingleOrDefault(i => i.Sequence == sequence) ?? throw new DomainValidationException($"The run has no item {sequence}.");

    /// <summary>The items the current step works on.</summary>
    public IEnumerable<UpdateRunItem> ItemsOfStep() => ItemsOf(Step);

    public IEnumerable<UpdateRunItem> ItemsOf(UpdateStep step) => step switch
    {
        UpdateStep.Pull => items,
        UpdateStep.Aggregator or UpdateStep.Agents or UpdateStep.DiscordBot => items.Where(i => SystemComponents.StepOf(i.Component) == step),
        _ => [],
    };

    /// <summary>Starts the current step, or starts it again after a failure: only what is not done is tried again.</summary>
    public void StartStep(bool uploadBackup, DateTimeOffset now)
    {
        EnsureActive();
        if (StepState is UpdateStepState.Running or UpdateStepState.Done)
        {
            throw new DomainConflictException(StepState == UpdateStepState.Running ? "The step is running." : "The step is done; go on to the next one.");
        }

        if (Step == UpdateStep.Finish)
        {
            throw new DomainConflictException("The run is finished; complete it.");
        }

        foreach (var item in ItemsOfStep())
        {
            item.Requeue(Step, now);
        }

        if (Step == UpdateStep.Backup)
        {
            UploadBackup = uploadBackup;
        }

        StepState = UpdateStepState.Running;
        StepStartedAt = now;
        StepMessage = null;
        SettleStep();
    }

    /// <summary>Moves to the next step with something to do. Allowed after a failure: the administrator decides.</summary>
    public void Advance(DateTimeOffset now)
    {
        EnsureActive();
        if (StepState == UpdateStepState.Running)
        {
            throw new DomainConflictException("Wait for the step to end.");
        }

        if (Step == UpdateStep.Finish)
        {
            throw new DomainConflictException("This is the last step.");
        }

        if (Step == UpdateStep.Pull)
        {
            // What is not on its host cannot be updated.
            foreach (var item in items.Where(i => i.State != UpdateItemState.Pulled))
            {
                item.Skip("not pulled", now);
            }
        }

        do
        {
            Step++;
        }
        while (Step is not (UpdateStep.Backup or UpdateStep.Finish) && !ItemsOfStep().Any(i => i.State != UpdateItemState.Skipped));

        StepState = Step == UpdateStep.Finish ? UpdateStepState.Done : UpdateStepState.Ready;
        StepStartedAt = null;
        StepMessage = null;
    }

    /// <summary>Leaves an item of the current step as it is.</summary>
    public void SkipItem(int sequence, DateTimeOffset now)
    {
        EnsureActive();
        var item = GetItem(sequence);
        if (!ItemsOfStep().Contains(item) || item.State is UpdateItemState.Pulling or UpdateItemState.Updating or UpdateItemState.Updated)
        {
            throw new DomainConflictException($"{item.ContainerName} cannot be skipped now.");
        }

        item.Skip("skipped by an administrator", now);
        SettleStep();
    }

    /// <summary>Sets the step's state from its items once none of them is in progress.</summary>
    public void SettleStep()
    {
        if (StepState is not (UpdateStepState.Running or UpdateStepState.Failed) || Step is UpdateStep.Backup or UpdateStep.Finish)
        {
            return;
        }

        var stepItems = ItemsOfStep().ToList();
        if (stepItems.Any(i => i.IsInProgress))
        {
            return;
        }

        var goal = Step == UpdateStep.Pull ? UpdateItemState.Pulled : UpdateItemState.Updated;
        StepState = stepItems.All(i => i.State == goal || i.State == UpdateItemState.Skipped) ? UpdateStepState.Done : UpdateStepState.Failed;
    }

    public void BackupSucceeded(long sizeBytes, string? objectKey, string? message)
    {
        EnsureStep(UpdateStep.Backup);
        BackupSizeBytes = sizeBytes;
        BackupObjectKey = objectKey;
        StepMessage = message is null ? null : Cut(message, UpdateRunItem.MaxMessageLength);
        StepState = UpdateStepState.Done;
    }

    public void BackupFailed(string message)
    {
        EnsureStep(UpdateStep.Backup);
        StepMessage = Cut(message, UpdateRunItem.MaxMessageLength);
        StepState = UpdateStepState.Failed;
    }

    /// <param name="deleteBackup">The caller removes the file; the run records that it is gone.</param>
    public void Complete(bool deleteBackup, DateTimeOffset now)
    {
        EnsureActive();
        if (Step != UpdateStep.Finish)
        {
            throw new DomainConflictException("The run has steps left; cancel it to stop here.");
        }

        BackupDeleted = deleteBackup && BackupSizeBytes is not null;
        Status = UpdateRunStatus.Completed;
        FinishedAt = now;
    }

    public void Cancel(DateTimeOffset now)
    {
        EnsureActive();
        if (StepState == UpdateStepState.Running)
        {
            throw new DomainConflictException("Wait for the step to end: a host may be in the middle of replacing a container.");
        }

        foreach (var item in items.Where(i => i.State is UpdateItemState.Pending or UpdateItemState.Pulled or UpdateItemState.Queued))
        {
            item.Skip("the run was cancelled", now);
        }

        Status = UpdateRunStatus.Cancelled;
        FinishedAt = now;
    }

    public void MarkBackupDeleted() => BackupDeleted = true;

    private void EnsureActive()
    {
        if (!IsActive)
        {
            throw new DomainConflictException("The run is over.");
        }
    }

    private void EnsureStep(UpdateStep step)
    {
        if (Step != step || StepState != UpdateStepState.Running)
        {
            throw new DomainConflictException($"The {step} step is not running.");
        }
    }

    internal static string Cut(string value, int length) => value.Length > length ? value[..length] : value;
}

/// <summary>A container chosen for a run, as found on its host.</summary>
/// <param name="Image">The reference its compose file names, e.g. "ghcr.io/container-forest/agent:main".</param>
/// <param name="FromLabel">What it runs now, for people: "0.8.2", "main @ 1a2b3c4", or "unknown".</param>
public sealed record UpdateRunItemDraft(
    SystemComponent Component,
    EnvironmentId EnvironmentId,
    string EnvironmentName,
    string ContainerId,
    string ContainerName,
    string? Project,
    string? Service,
    string Image,
    string FromLabel);

/// <summary>One container of a run.</summary>
public sealed class UpdateRunItem
{
    public const int MaxMessageLength = 500;
    public const int MaxLogLength = 16_000;

    internal UpdateRunItem(int sequence, UpdateRunItemDraft draft, UpdateItemState state, string? message, DateTimeOffset now)
    {
        Sequence = sequence;
        Component = draft.Component;
        EnvironmentId = draft.EnvironmentId;
        EnvironmentName = draft.EnvironmentName;
        ContainerId = draft.ContainerId;
        ContainerName = draft.ContainerName;
        Project = draft.Project;
        Service = draft.Service;
        Image = UpdateRun.Cut(draft.Image, UpdateRun.MaxPathLength);
        FromLabel = UpdateRun.Cut(draft.FromLabel, UpdateRun.MaxLabelLength);
        State = state;
        Message = message;
        ChangedAt = now;
    }

    // For EF Core.
    private UpdateRunItem()
    {
        EnvironmentName = null!;
        ContainerId = null!;
        ContainerName = null!;
        Image = null!;
        FromLabel = null!;
    }

    public int Sequence { get; private init; }

    public SystemComponent Component { get; private init; }

    public EnvironmentId EnvironmentId { get; private init; }

    public string EnvironmentName { get; private init; }

    /// <summary>The container when the run was planned; recreating it changes the id, so the service finds it again.</summary>
    public string ContainerId { get; private set; }

    public string ContainerName { get; private init; }

    /// <summary>Its compose project and service.</summary>
    public string? Project { get; private init; }

    public string? Service { get; private init; }

    public string Image { get; private init; }

    public string FromLabel { get; private init; }

    public UpdateItemState State { get; private set; }

    public string? Message { get; private set; }

    /// <summary>The agent's update that replaces it (a lowercase UUID); null before it is sent.</summary>
    public string? AgentUpdateId { get; private set; }

    /// <summary>What the agent's helper wrote, kept when the run is over.</summary>
    public string? Log { get; private set; }

    public DateTimeOffset ChangedAt { get; private set; }

    public bool IsInProgress => State is UpdateItemState.Pending or UpdateItemState.Pulling or UpdateItemState.Queued or UpdateItemState.Updating;

    internal void Requeue(UpdateStep step, DateTimeOffset now)
    {
        var next = (step, State) switch
        {
            (UpdateStep.Pull, UpdateItemState.Failed) => UpdateItemState.Pending,
            (not UpdateStep.Pull, UpdateItemState.Pulled or UpdateItemState.Failed or UpdateItemState.RolledBack) => UpdateItemState.Queued,
            _ => State,
        };
        if (next != State)
        {
            State = next;
            Message = null;
            AgentUpdateId = null;
            ChangedAt = now;
        }
    }

    public void PullStarted(DateTimeOffset now) => Set(UpdateItemState.Pulling, null, now);

    public void PullProgress(string line) => Message = UpdateRun.Cut(line, MaxMessageLength);

    public void PullSucceeded(DateTimeOffset now) => Set(UpdateItemState.Pulled, null, now);

    public void Fail(string message, DateTimeOffset now) => Set(UpdateItemState.Failed, message, now);

    /// <summary>Recorded before the command is sent: an aggregator that dies right after it knows what to ask about.</summary>
    public void UpdateSent(string agentUpdateId, string currentContainerId, DateTimeOffset now)
    {
        AgentUpdateId = agentUpdateId;
        ContainerId = currentContainerId;
        Log = null;
        Set(UpdateItemState.Updating, null, now);
    }

    public void UpdateProgress(IReadOnlyList<string> log)
    {
        Log = JoinLog(log);
        Message = log.Count > 0 ? UpdateRun.Cut(log[^1], MaxMessageLength) : Message;
    }

    /// <param name="state">Updated, RolledBack or Failed.</param>
    public void UpdateFinished(UpdateItemState state, IReadOnlyList<string> log, string? message, DateTimeOffset now)
    {
        Log = JoinLog(log);
        Set(state, message ?? (log.Count > 0 ? log[^1] : null), now);
    }

    internal void Skip(string reason, DateTimeOffset now)
    {
        if (State != UpdateItemState.Skipped)
        {
            Set(UpdateItemState.Skipped, reason, now);
        }
    }

    private void Set(UpdateItemState state, string? message, DateTimeOffset now)
    {
        State = state;
        Message = message is null ? null : UpdateRun.Cut(message, MaxMessageLength);
        ChangedAt = now;
    }

    // The end of the log matters most: the outcome is there.
    private static string JoinLog(IReadOnlyList<string> log)
    {
        var text = string.Join('\n', log);
        return text.Length > MaxLogLength ? text[^MaxLogLength..] : text;
    }
}

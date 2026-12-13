using ContainerForest.Aggregator.Domain.SystemUpdates;

namespace ContainerForest.Aggregator.Api.Contracts;

// The self-update wizard (ADR-0027), for administrators.
//
//   GET  /api/system/update                          -> SystemUpdateOverviewResponse: hosts, components, the current run
//   GET  /api/system/update/releases                 -> SystemReleasesResponse, from GitHub (kept a few minutes)
//   GET  /api/system/update/run                      -> UpdateRunResponse; 404 before the first run
//   POST /api/system/update/runs                     -> UpdateRunResponse; 409 while another run is active
//   POST /api/system/update/runs/{id}/step           -> starts the current step, or tries again what failed in it
//   POST /api/system/update/runs/{id}/advance        -> goes on to the next step
//   POST /api/system/update/runs/{id}/items/{n}/skip -> leaves one container as it is
//   POST /api/system/update/runs/{id}/cancel
//   POST /api/system/update/runs/{id}/complete       -> ends the run, optionally deleting its local backup
//   POST /api/system/update/runs/{id}/delete-backup  -> deletes the local backup of a finished run
//
// - The run lives in the database: while the aggregator replaces itself, requests fail for a while, then the new one
//   answers with the same run. GET /api/info's revision tells the panel which build answers.
// - Steps run in the background; poll the run while its step is Running.

public sealed record SystemComponentResponse(
    SystemComponent Component,
    string ContainerId,
    string ContainerName,
    string? Project,
    string? Service,
    string Image,
    ImageTrack Track,
    string? Revision,
    string? Version,
    string FromLabel,
    bool Running,
    string? DataHostPath);

public sealed record SystemHostResponse(
    Guid EnvironmentId, string Name, bool Online, string? AgentVersion, string? Problem, IReadOnlyList<SystemComponentResponse> Components);

/// <param name="BackupDirectory">Where a run's local backup goes, inside the aggregator's container.</param>
public sealed record SystemUpdateOverviewResponse(
    string Version, string? Revision, IReadOnlyList<SystemHostResponse> Hosts, UpdateRunResponse? Run, string BackupDirectory);

public sealed record MainBuildResponse(string Commit, DateTimeOffset? CommittedAt, string Subject);

public sealed record ReleaseResponse(string Version, string Name, DateTimeOffset? PublishedAt, bool Prerelease, string? Notes, string Url);

public sealed record CommitSummaryResponse(string Commit, string Subject);

/// <param name="MainChanges">The newest commits of main the aggregator does not run yet, newest first.</param>
/// <param name="Problem">Why the list is incomplete; a version or commit can still be typed in.</param>
public sealed record SystemReleasesResponse(
    MainBuildResponse? Main,
    IReadOnlyList<ReleaseResponse> Releases,
    IReadOnlyList<CommitSummaryResponse> MainChanges,
    int MainChangesTotal,
    string? Problem);

/// <param name="Tag">A version X.Y.Z, or the full commit hash of a build of main.</param>
/// <param name="ContainerIds">Only these containers of the chosen components; null for all.</param>
public sealed record StartUpdateRunRequest(
    UpdateChannel Channel, string Tag, string? Label, IReadOnlyList<SystemComponent> Components, IReadOnlyList<string>? ContainerIds);

/// <param name="UploadBackup">The backup step: also upload the archive to the bucket of scheduled backups.</param>
public sealed record StartUpdateStepRequest(bool UploadBackup = false);

public sealed record CompleteUpdateRunRequest(bool DeleteBackup);

public sealed record UpdateRunItemResponse(
    int Sequence,
    SystemComponent Component,
    Guid EnvironmentId,
    string EnvironmentName,
    string ContainerId,
    string ContainerName,
    string Image,
    string FromLabel,
    UpdateItemState State,
    string? Message,
    string? Log,
    DateTimeOffset ChangedAt);

public sealed record UpdateRunResponse(
    Guid Id,
    string StartedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FinishedAt,
    UpdateChannel Channel,
    string TargetTag,
    string TargetLabel,
    UpdateRunStatus Status,
    UpdateStep Step,
    UpdateStepState StepState,
    DateTimeOffset? StepStartedAt,
    string? StepMessage,
    string BackupPath,
    string? BackupHostPath,
    long? BackupSizeBytes,
    bool UploadBackup,
    string? BackupObjectKey,
    bool BackupDeleted,
    IReadOnlyList<UpdateRunItemResponse> Items);

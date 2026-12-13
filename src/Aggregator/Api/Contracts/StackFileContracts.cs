using ContainerForest.Aggregator.Application.Stacks;

namespace ContainerForest.Aggregator.Api.Contracts;

// A stack's Compose tab: its files in git, their services and mounts, what the branch head would change, and which
// deployed files differ on the host. Anyone who sees the stack may read them. Paths are relative to the stack's
// directory; repositoryPath is from the repository root, as the secrets API takes it. Sops files and files the forest
// git filter should have encrypted are listed without content: reveal them through /secrets/reveal.
//
//   GET /api/stacks/{id}/files?commit=           -> StackFileTreeResponse; the deployed commit by default
//   GET /api/stacks/{id}/files/content?path=&commit= -> StackFileContentResponse; text only for kind Text
//   GET /api/stacks/{id}/files/changes           -> StackChangesResponse; deployed commit -> branch head
//   GET /api/stacks/{id}/files/drift             -> StackDriftResponse; asks the agent, which hashes the files

public sealed record StackFileResponse(string Path, string RepositoryPath, long Size, StackFileKind Kind, bool IsExecutable);

public sealed record StackServiceResponse(
    string Name,
    int Line,
    string? Image,
    int ImageLine,
    string? Restart,
    bool HasHealthcheck,
    IReadOnlyList<string> Ports,
    IReadOnlyList<string> Networks,
    IReadOnlyList<StackHostResponse> Hosts);

public sealed record StackHostResponse(string Host, int Line);

public sealed record StackMountResponse(
    string Service,
    string Type,
    string? Source,
    string? Target,
    bool ReadOnly,
    StackMountKind Kind,
    string? RepositoryPath,
    bool IsDirectory,
    int Files,
    int Line);

public sealed record StackNetworkResponse(string Name, bool External);

/// <param name="Merged">The compose file has include, extends or merge keys: services may get more than this shows.</param>
public sealed record StackComposeResponse(
    IReadOnlyList<StackServiceResponse> Services,
    IReadOnlyList<StackMountResponse> Mounts,
    IReadOnlyList<string> Volumes,
    IReadOnlyList<StackNetworkResponse> Networks,
    bool Merged);

/// <param name="Compose">Null when the compose file at the commit is not a YAML mapping.</param>
public sealed record StackFileTreeResponse(
    string Commit,
    string? Subject,
    string Head,
    string? DeployedCommit,
    int? CommitsAhead,
    bool MoreAhead,
    string Directory,
    string ComposeFile,
    IReadOnlyList<StackFileResponse> Files,
    IReadOnlyList<string> Skipped,
    StackComposeResponse? Compose,
    StackFileEditingResponse Editing);

/// <summary>Whether the user may edit the stack's files in the panel (ADR-0028).</summary>
/// <param name="Unavailable">Why nobody can edit them here now, shown to a user who may deploy; null when they can.</param>
/// <param name="NeedsConfirmation">The stack requires signed commits, so committing an edit asks for an identity confirmation.</param>
public sealed record StackFileEditingResponse(bool CanEdit, string? Unavailable, bool NeedsConfirmation);

public sealed record StackFileContentResponse(StackFileResponse File, string Commit, string? Text, FileCommitResponse? LastCommit);

public sealed record StackFileChangeResponse(
    string Path, string RepositoryPath, StackFileChangeKind Change, StackFileKind Kind, string? Before, string? After);

public sealed record StackChangeEffectResponse(string Service, StackChangeEffectKind Kind, string Reason, string? File);

public sealed record StackChangesResponse(
    string? From,
    string To,
    IReadOnlyList<FileCommitResponse> Commits,
    bool MoreCommits,
    IReadOnlyList<StackFileChangeResponse> Files,
    IReadOnlyList<StackChangeEffectResponse> Effects,
    IReadOnlyList<string> NewVolumes,
    bool EffectsPartial);

public sealed record StackDriftFileResponse(string Path, StackDriftState State);

public sealed record StackDriftResponse(
    string? Commit, bool Checked, StackDriftUnavailable? Unavailable, string? Detail, int FilesChecked, IReadOnlyList<StackDriftFileResponse> Files);

/// <param name="Path">Relative to the stack's directory.</param>
/// <param name="Content">The new text; null deletes the file.</param>
public sealed record FileEditItem(string Path, string? Content)
{
    public override string ToString() => $"{nameof(FileEditItem)} {{ Path = {Path}, Delete = {Content is null} }}";
}

/// <param name="BaseCommit">The commit the files were opened at.</param>
/// <param name="DryRun">Only check the edit and return what it would change.</param>
/// <param name="Confirmation">An identity confirmation token; needed to commit on a stack that requires signed commits.</param>
public sealed record EditStackFilesRequest(
    string BaseCommit,
    IReadOnlyList<FileEditItem> Files,
    string? Message = null,
    bool DryRun = false,
    string? Confirmation = null)
{
    public override string ToString() => $"{nameof(EditStackFilesRequest)} {{ BaseCommit = {BaseCommit}, Files = {Files.Count}, DryRun = {DryRun} }}";
}

/// <param name="Committed">False for a dry run.</param>
/// <param name="Head">The branch head the edit was checked against or committed on.</param>
/// <param name="DeploymentId">The deployment queued for the commit; null when a queued or running one deploys it.</param>
/// <param name="Files">What the edit changes against the head.</param>
public sealed record StackFilesEditResponse(
    bool Committed,
    string Head,
    string? Commit,
    Guid? DeploymentId,
    int? DeploymentNumber,
    IReadOnlyList<StackFileChangeResponse> Files,
    IReadOnlyList<StackChangeEffectResponse> Effects,
    IReadOnlyList<string> NewVolumes,
    bool EffectsPartial);

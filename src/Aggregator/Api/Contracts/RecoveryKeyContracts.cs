namespace ContainerForest.Aggregator.Api.Contracts;

// Recovery keys (ADR-0024): age recipients registered by name that may read secrets besides the aggregator's own keys.
// Only the public key is stored. A session needs a fresh identity confirmation to register or remove one.
//
//   GET  /api/recovery-keys                -> RecoveryKeyResponse[]; anyone signed in: keys of every environment and of
//                                             the environments they see, removed ones included
//   POST /api/recovery-keys                -> 201 RecoveryKeyResponse; administrators, or an environment's administrators
//                                             for a key of that environment
//   POST /api/recovery-keys/{id}/remove    -> 204; as POST; the key keeps reading what git holds already
//   POST /api/reencryptions                -> ReencryptionResponse; administrators, or administrators of every environment
//                                             that deploys from a repository; dryRun changes nothing

/// <param name="EnvironmentId">Null for a key of every environment.</param>
/// <param name="CanRemove">The current user may remove it.</param>
public sealed record RecoveryKeyResponse(
    Guid Id,
    string Name,
    string Recipient,
    Guid? EnvironmentId,
    string? EnvironmentName,
    string? Description,
    string CreatedBy,
    DateTimeOffset CreatedAt,
    string? RemovedBy,
    DateTimeOffset? RemovedAt,
    bool CanRemove);

/// <param name="Name">Lowercase letters, digits, '.', '_' and '-'.</param>
/// <param name="Recipient">"age1…": the public key only.</param>
/// <param name="EnvironmentId">The one environment it may read; null for every environment (administrators only).</param>
/// <param name="Confirmation">The token from /api/auth/confirm/*; not needed with an API token.</param>
public sealed record RegisterRecoveryKeyRequest(
    string Name, string Recipient, Guid? EnvironmentId = null, string? Description = null, string? Confirmation = null);

/// <param name="Confirmation">The token from /api/auth/confirm/*; not needed with an API token.</param>
public sealed record RemoveRecoveryKeyRequest(string? Confirmation = null);

/// <param name="RepositoryId">One repository; null for all in the scope.</param>
/// <param name="EnvironmentId">Only repositories stacks of this environment deploy from.</param>
/// <param name="DropUnregistered">Also remove keys nobody registered from the rules.</param>
/// <param name="ExpectedHeads">From the dry run, "repositoryId:branch" → head: a branch that moved since is marked.</param>
public sealed record ReencryptionRequestBody(
    Guid? RepositoryId = null,
    Guid? EnvironmentId = null,
    bool DropUnregistered = false,
    bool DryRun = true,
    IReadOnlyDictionary<string, string>? ExpectedHeads = null);

public sealed record ReencryptionRuleChangeResponse(int Rule, string? PathRegex, IReadOnlyList<string> Added, IReadOnlyList<string> Removed);

public sealed record ReencryptionFileChangeResponse(string Path, bool NewDataKey, IReadOnlyList<string> Added, IReadOnlyList<string> Removed);

public sealed record ReencryptionLeftOutResponse(string Path, string Reason);

/// <param name="Key">"repositoryId:branch", for ExpectedHeads.</param>
/// <param name="Status">UpToDate, Planned (dry run), Committed, Skipped or Failed.</param>
public sealed record ReencryptionBranchResponse(
    string Key,
    Guid RepositoryId,
    string Repository,
    string Branch,
    string? Head,
    Application.Secrets.ReencryptionStatus Status,
    string? Reason,
    IReadOnlyList<ReencryptionRuleChangeResponse> Rules,
    IReadOnlyList<ReencryptionFileChangeResponse> Files,
    IReadOnlyList<ReencryptionLeftOutResponse> LeftOut,
    IReadOnlyList<string> Unregistered,
    string? Commit,
    bool HeadMoved);

/// <param name="RemovedKeys">Removed recovery keys that were still named: they read what git holds already; change those secrets.</param>
public sealed record ReencryptionResponse(bool DryRun, IReadOnlyList<ReencryptionBranchResponse> Branches, IReadOnlyList<string> RemovedKeys);

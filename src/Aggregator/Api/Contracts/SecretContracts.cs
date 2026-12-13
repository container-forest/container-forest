using ContainerForest.Aggregator.Application.Secrets;

namespace ContainerForest.Aggregator.Api.Contracts;

// A stack's SOPS files in the panel (ADR-0020). Paths are from the repository root and must be in the stack's
// directory; content travels as base64.
//
//   GET  /api/stacks/{id}/secrets?commit=              -> StackSecretListResponse; anyone who sees the stack
//   GET  /api/stacks/{id}/secrets/history?path=&limit= -> FileCommitResponse[]; anyone who sees the stack
//   POST /api/stacks/{id}/secrets/reveal               -> RevealedSecretResponse; the stack's deploy permission, a token
//                                                         with the secrets flag or a session with a fresh confirmation;
//                                                         422 when no key of the stack's deployments decrypts the file or
//                                                         its MAC does not match
//   PUT  /api/stacks/{id}/secrets                      -> SecretEditResponse; the deploy permission, a session with a
//                                                         fresh confirmation; 409 when the file changed since the base
//                                                         commit, values would be plain in git without allowPlainValues,
//                                                         or the MAC fails without ignoreMac; 503 when the agent is offline
//
// A missing or invalid confirmation is 403. Responses with plain text are not cached (Cache-Control: no-store), and
// reveal and edit share the per-user "sops" rate limit.

/// <param name="Name">"R2" for an environment key, "R2/app" for a stack key; null for a key the aggregator does not have.</param>
public sealed record SecretRecipientResponse(string Recipient, SecretKeyKind Kind, string? Name);

public sealed record FileCommitResponse(string Commit, string AuthorName, DateTimeOffset When, string Subject);

/// <param name="Decryptable">A recipient is a key a deployment of this stack decrypts with.</param>
/// <param name="Selectors">The file's own settings that encrypt only some values, e.g. "encrypted_regex: ^password$".</param>
/// <param name="MacOnlyEncrypted">The plain values are not covered by the MAC.</param>
public sealed record StackSecretFileResponse(
    string Path,
    string Format,
    IReadOnlyList<SecretRecipientResponse> Recipients,
    bool Decryptable,
    bool PartiallyEncrypted,
    IReadOnlyList<string> Selectors,
    bool MacOnlyEncrypted,
    FileCommitResponse? LastCommit);

/// <param name="Commit">The commit the files are listed at.</param>
/// <param name="Head">The branch head, which an edit goes on top of.</param>
/// <param name="EditUnavailable">Why editing is not possible here, beyond the user's role.</param>
public sealed record StackSecretListResponse(
    string Commit,
    string Head,
    string? DeployedCommit,
    IReadOnlyList<StackSecretFileResponse> Files,
    bool CanReveal,
    bool CanEdit,
    string? EditUnavailable);

/// <param name="Commit">The full SHA to reveal the file at; the branch head when null.</param>
/// <param name="IgnoreMac">Decrypt a file whose MAC does not match, to recover or fix it.</param>
/// <param name="Confirmation">The token from /api/auth/confirm/*; not needed with an API token.</param>
public sealed record RevealSecretRequest(string Path, string? Commit = null, bool IgnoreMac = false, string? Confirmation = null);

/// <summary>A value that is encrypted in git, in UTF-16 characters of the decoded text.</summary>
public sealed record SecretValueRangeResponse(string Path, int Start, int Length);

/// <param name="Content">The plain file, base64.</param>
/// <param name="EncryptedValues">Where the values encrypted in git are in the decoded text; the rest is plain in git too.</param>
/// <param name="Unverified">Decrypted although the file's MAC does not match.</param>
public sealed record RevealedSecretResponse(
    string Path, string Commit, byte[] Content, IReadOnlyList<SecretValueRangeResponse> EncryptedValues, bool Unverified)
{
    public override string ToString() => $"{nameof(RevealedSecretResponse)} {{ Path = {Path}, Commit = {Commit} }}";
}

/// <param name="BaseCommit">The commit the file was revealed at.</param>
/// <param name="Content">The new plain file, base64.</param>
/// <param name="Message">The commit message; "secrets: edit &lt;path&gt;" when empty.</param>
/// <param name="AllowPlainValues">Store values the rule does not encrypt in plain text in git.</param>
/// <param name="IgnoreMac">The file in git fails its MAC and was revealed unverified.</param>
/// <param name="DryRun">Only say what the commit would change.</param>
public sealed record EditSecretRequest(
    string Path,
    string BaseCommit,
    byte[] Content,
    string? Message = null,
    bool AllowPlainValues = false,
    bool IgnoreMac = false,
    bool DryRun = false,
    string? Confirmation = null)
{
    public override string ToString() => $"{nameof(EditSecretRequest)} {{ Path = {Path}, BaseCommit = {BaseCommit} }}";
}

/// <param name="Committed">False for a dry run.</param>
/// <param name="DeploymentId">The deployment queued for the commit; null when a queued or running one deploys it.</param>
/// <param name="BecomingPlain">Values encrypted in git now that the commit stores in plain text.</param>
/// <param name="NewPlain">New values the rule does not encrypt.</param>
/// <param name="EncryptedValues">Where the values the commit encrypts are in the edited plain text; the review masks them.</param>
/// <param name="DeploymentNumber">The queued deployment's number within the stack (the panel's link to it).</param>
public sealed record SecretEditResponse(
    bool Committed,
    string? Commit,
    Guid? DeploymentId,
    IReadOnlyList<string> RecipientsBefore,
    IReadOnlyList<string> RecipientsAfter,
    IReadOnlyList<string> BecomingPlain,
    IReadOnlyList<string> NewPlain,
    IReadOnlyList<SecretValueRangeResponse> EncryptedValues,
    int? DeploymentNumber = null);

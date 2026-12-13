using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Domain.Deployments;

public enum DeploymentStatus
{
    Queued,
    Running,
    Succeeded,
    Failed,
    Cancelled,
}

public enum DeploymentTrigger
{
    Manual,
    Webhook,

    /// <summary>The host rebooted and lost its file secrets (tmpfs); the deployed commit is deployed again.</summary>
    Rehydrate,

    /// <summary>CI called the stack's deploy hook after pushing an image: the branch head is deployed with fresh images.</summary>
    DeployHook,

    /// <summary>The aggregator committed a new image tag (ADR-0015) and deploys exactly that commit.</summary>
    ImageUpdate,

    /// <summary>
    /// A user deploys a commit the stack ran before, not the branch head. Once it succeeds, the stack is held at it:
    /// pushes, the deploy hook and image updates leave it alone until someone deploys the branch again.
    /// </summary>
    Rollback,

    /// <summary>The aggregator committed a secret a user edited in the panel (ADR-0020) and deploys exactly that commit.</summary>
    SecretEdit,

    /// <summary>The aggregator committed plain files a user edited in the panel (ADR-0028) and deploys exactly that commit.</summary>
    FileEdit,
}

/// <summary>Whether someone who may deploy the stack endorsed the deployed content (ADR-0011).</summary>
public enum CommitEndorsement
{
    /// <summary>The stack does not require signed commits, or the pipeline has not reached the check.</summary>
    NotChecked,

    /// <summary>Signed with the signing key of a user who may deploy the stack.</summary>
    Signed,

    /// <summary>Not endorsed by a signature; deployed because a user who may deploy it approved this exact commit.</summary>
    ApprovedUnsigned,

    /// <summary>
    /// An update commit of the aggregator (ADR-0015) on top of endorsed content: its record matches and it changes only
    /// the recorded images. <see cref="Deployment.SignedBy"/> is the signer of the content under the updates, if signed.
    /// </summary>
    ImageUpdate,

    /// <summary>
    /// A secret edit commit of the aggregator (ADR-0020) on top of endorsed content, possibly under image updates: its
    /// record matches and the editor may deploy the stack. <see cref="Deployment.SignedBy"/> is the signer of the content
    /// under the aggregator's commits, if signed.
    /// </summary>
    SecretEdit,

    /// <summary>
    /// A re-encryption commit of the aggregator (ADR-0024) on top of endorsed content, possibly among other aggregator
    /// commits: it changes only recipients, so the content is the parent's and its endorser the chain's root.
    /// </summary>
    Reencryption,

    /// <summary>Rehydration of the commit already running: nothing new is deployed, so it is not checked again.</summary>
    AlreadyDeployed,

    /// <summary>Not endorsed; the deployment failed before the secrets were decrypted.</summary>
    Rejected,

    /// <summary>
    /// A file edit commit of the aggregator (ADR-0028) on top of endorsed content, possibly among other aggregator
    /// commits: its record matches and the editor may deploy the stack. <see cref="Deployment.SignedBy"/> is the signer
    /// of the content under the aggregator's commits, if signed.
    /// </summary>
    FileEdit,
}

/// <summary>Why a commit was not endorsed.</summary>
public enum EndorsementProblem
{
    Unsigned,

    /// <summary>Signed, but not with SSH (GPG, X.509) or in a form the aggregator does not accept.</summary>
    UnsupportedSignature,

    /// <summary>Signed with a key no user has added.</summary>
    UnknownKey,

    /// <summary>The signature does not match the commit or the key.</summary>
    InvalidSignature,

    /// <summary>The key is limited to other environments.</summary>
    KeyOutsideScope,

    /// <summary>The key's user is deactivated or may not deploy the stack.</summary>
    SignerMayNotDeploy,

    /// <summary>An automatic deployment of a commit that does not descend from the deployed one, e.g. after a force-push.</summary>
    NotDescendant,

    /// <summary>An unsigned commit was approved, but the branch has moved on to another commit since.</summary>
    ApprovalOutdated,

    /// <summary>An update commit whose record does not match: other files or values changed, or its parent is not endorsed.</summary>
    ImageUpdateMismatch,

    /// <summary>A secret edit commit whose record does not match, or whose editor may no longer deploy the stack.</summary>
    SecretEditMismatch,

    /// <summary>A re-encryption commit whose record does not match, or whose files no longer decrypt to the parent's plain text.</summary>
    ReencryptionMismatch,

    /// <summary>A file edit commit whose record does not match, or whose editor may no longer deploy the stack.</summary>
    FileEditMismatch,
}

public enum DeploymentLogLevel
{
    Info,
    Warning,
    Error,
}

/// <summary>One line of a deployment log: pipeline messages and the output of docker compose on the agent.</summary>
/// <param name="Sequence">Position in the log, from 0; lines are ordered by it.</param>
public sealed record DeploymentLogLine(int Sequence, DateTimeOffset At, DeploymentLogLevel Level, string Text);

public enum ImagePullPolicy
{
    /// <summary>Pull only images missing on the host (redeploy).</summary>
    Missing,

    /// <summary>Always pull images (redeploy with pull).</summary>
    Always,
}

/// <summary>
/// One run of the deploy pipeline for a stack:
/// Queued → Running → Succeeded | Failed | Cancelled. Finished deployments never change.
/// </summary>
public sealed class Deployment : Entity<DeploymentId>
{
    public const int MaxErrorLength = 2000;
    public const int MaxLogLines = 5000;
    public const int MaxLogLineLength = 2000;
    public const int MaxCommitSubjectLength = 200;

    private readonly List<DeploymentLogLine> log = [];

    private Deployment(
        DeploymentId id,
        StackId stackId,
        DeploymentTrigger trigger,
        UserId? requestedBy,
        string? requestedByName,
        ImagePullPolicy pullPolicy,
        DateTimeOffset queuedAt,
        CommitSha? approvedCommit = null)
        : base(id)
    {
        if (requestedBy is not null && string.IsNullOrWhiteSpace(requestedByName))
        {
            throw new DomainValidationException("A deployment a user started needs the user's name.");
        }

        RequestedByName = requestedByName;
        ApprovedCommit = approvedCommit;
        StackId = stackId;
        Trigger = trigger;
        RequestedBy = requestedBy;
        PullPolicy = pullPolicy;
        QueuedAt = queuedAt;
        Status = DeploymentStatus.Queued;
    }

    // For EF Core.
    private Deployment() { }

    /// <summary>Gives a new deployment its number within the stack; done once, when it is saved.</summary>
    public void AssignNumber(int number)
    {
        if (Number != 0)
        {
            throw new DomainConflictException("The deployment already has a number.");
        }

        if (number <= 0)
        {
            throw new DomainValidationException("A deployment number must be positive.");
        }

        Number = number;
    }

    public StackId StackId { get; private init; }

    /// <summary>
    /// The deployment's number within its stack: 1 for the first, and so on. 0 until it is saved, when the database
    /// gives it the next number (the panel's URLs carry it).
    /// </summary>
    public int Number { get; private set; }

    public DeploymentTrigger Trigger { get; private init; }

    /// <summary>User who started a manual deployment or a rollback; null when no user did (webhook, deploy hook, rehydration).</summary>
    public UserId? RequestedBy { get; private init; }

    /// <summary>
    /// The name of <see cref="RequestedBy"/> at the time, so history reads correctly after the user is renamed or
    /// removed; null when no user started it, and for deployments made before it was recorded whose user is gone.
    /// </summary>
    public string? RequestedByName { get; private init; }

    public ImagePullPolicy PullPolicy { get; private init; }

    public DeploymentStatus Status { get; private set; }

    /// <summary>
    /// The unsigned commit the user who started a manual deployment approved by its SHA: deployed only when the branch
    /// head is still this commit (ADR-0011). Null when nothing was approved.
    /// </summary>
    public CommitSha? ApprovedCommit { get; private init; }

    public CommitEndorsement Endorsement { get; private set; }

    /// <summary>Why the commit was not endorsed; null unless <see cref="Endorsement"/> is Rejected or ApprovedUnsigned.</summary>
    public EndorsementProblem? EndorsementProblem { get; private set; }

    /// <summary>The user whose key signed the commit; null unless it was Signed.</summary>
    public UserId? SignedBy { get; private set; }

    /// <summary>Their name at the time, so history reads correctly after the user is renamed or removed.</summary>
    public string? SignerName { get; private set; }

    /// <summary>"SHA256:…" of the key that signed the commit; null unless it was Signed.</summary>
    public string? SigningKeyFingerprint { get; private set; }

    /// <summary>Commit being deployed; known once the pipeline has fetched the repository.</summary>
    public CommitSha? Commit { get; private set; }

    /// <summary>The first line of the commit's message, cut to <see cref="MaxCommitSubjectLength"/>; null until it is read, and for deployments made before it was recorded.</summary>
    public string? CommitSubject { get; private set; }

    public DateTimeOffset QueuedAt { get; private init; }

    /// <summary>The image update that endorsed the commit, or that queued an <see cref="DeploymentTrigger.ImageUpdate"/>.</summary>
    public ImageUpdateRecordId? ImageUpdateId { get; private set; }

    /// <summary>The secret edit that endorsed the commit, or that queued a <see cref="DeploymentTrigger.SecretEdit"/>.</summary>
    public SecretEditRecordId? SecretEditId { get; private set; }

    /// <summary>The re-encryption commit (ADR-0024) on top of the endorsed content, when one endorsed the commit.</summary>
    public ReencryptionRecordId? ReencryptionId { get; private set; }

    /// <summary>The file edit that endorsed the commit, or that queued a <see cref="DeploymentTrigger.FileEdit"/>.</summary>
    public FileEditRecordId? FileEditId { get; private set; }

    /// <summary>
    /// The deployment found that the commit changes nothing the stack runs: only recipients of sops files whose plain
    /// text is what was deployed (ADR-0024 point 7). It ended without reaching the agent; the stack's deployed commit
    /// moved to it.
    /// </summary>
    public bool Unchanged { get; private set; }

    public DateTimeOffset? StartedAt { get; private set; }

    public DateTimeOffset? FinishedAt { get; private set; }

    /// <summary>Short failure reason. It must not contain secret values; the pipeline masks them first.</summary>
    public string? Error { get; private set; }

    /// <summary>
    /// What the pipeline did, in order. Lines must not contain secret values; the pipeline masks them first.
    /// After <see cref="MaxLogLines"/> lines the rest is dropped and one final line says so.
    /// </summary>
    public IReadOnlyList<DeploymentLogLine> Log => [.. log.OrderBy(line => line.Sequence)];

    public bool IsFinished => Status is DeploymentStatus.Succeeded or DeploymentStatus.Failed or DeploymentStatus.Cancelled;

    public TimeSpan? Duration => StartedAt is { } started && FinishedAt is { } finished ? finished - started : null;

    /// <param name="approvedCommit">An unsigned commit the user approves for a stack that requires signed commits.</param>
    public static Deployment QueueManual(
        StackId stackId,
        UserId requestedBy,
        string requestedByName,
        ImagePullPolicy pullPolicy,
        DateTimeOffset now,
        CommitSha? approvedCommit = null) =>
        new(DeploymentId.New(), stackId, DeploymentTrigger.Manual, requestedBy, requestedByName, pullPolicy, now, approvedCommit);

    public static Deployment QueueFromWebhook(StackId stackId, DateTimeOffset now) =>
        new(DeploymentId.New(), stackId, DeploymentTrigger.Webhook, requestedBy: null, requestedByName: null, ImagePullPolicy.Missing, now);

    /// <summary>
    /// Deploys the branch head and pulls every image again: CI has just pushed a new image under a moving tag, which
    /// a deployment pulling only missing images would not see.
    /// </summary>
    public static Deployment QueueFromDeployHook(StackId stackId, DateTimeOffset now) =>
        new(DeploymentId.New(), stackId, DeploymentTrigger.DeployHook, requestedBy: null, requestedByName: null, ImagePullPolicy.Always, now);

    /// <summary>
    /// Re-deploys <paramref name="commit"/>, the one already running, after the host lost its file secrets in a reboot.
    /// The commit is pinned from the start: the branch may have moved on, and restoring secrets must not deploy
    /// anything nobody asked for. Images are pulled only when missing, as they normally are already there.
    /// </summary>
    public static Deployment QueueRehydrate(StackId stackId, CommitSha commit, DateTimeOffset now) =>
        new(DeploymentId.New(), stackId, DeploymentTrigger.Rehydrate, requestedBy: null, requestedByName: null, ImagePullPolicy.Missing, now)
        {
            Commit = commit,
        };

    /// <summary>
    /// Deploys the update commit the aggregator has just pushed (ADR-0015), not whatever the git server calls the head by
    /// the time the deployment runs. Images are pulled when missing: the tag is new, so the image is.
    /// </summary>
    public static Deployment QueueFromImageUpdate(StackId stackId, CommitSha commit, ImageUpdateRecordId recordId, DateTimeOffset now) =>
        new(DeploymentId.New(), stackId, DeploymentTrigger.ImageUpdate, requestedBy: null, requestedByName: null, ImagePullPolicy.Missing, now)
        {
            Commit = commit,
            ImageUpdateId = recordId,
        };

    /// <summary>
    /// Deploys the secret edit commit the aggregator has just pushed (ADR-0020) for <paramref name="editedBy"/>, pinned
    /// to it as for an image update. Images are pulled only when missing: the edit changed a secret, not an image.
    /// </summary>
    public static Deployment QueueFromSecretEdit(
        StackId stackId, CommitSha commit, SecretEditRecordId recordId, UserId editedBy, string editedByName, DateTimeOffset now) =>
        new(DeploymentId.New(), stackId, DeploymentTrigger.SecretEdit, editedBy, editedByName, ImagePullPolicy.Missing, now)
        {
            Commit = commit,
            SecretEditId = recordId,
        };

    /// <summary>
    /// Deploys the file edit commit the aggregator has just pushed (ADR-0028) for <paramref name="editedBy"/>, pinned to
    /// it as for a secret edit. Images are pulled only when missing; a new image in the compose file is missing anyway.
    /// </summary>
    public static Deployment QueueFromFileEdit(
        StackId stackId, CommitSha commit, FileEditRecordId recordId, UserId editedBy, string editedByName, DateTimeOffset now) =>
        new(DeploymentId.New(), stackId, DeploymentTrigger.FileEdit, editedBy, editedByName, ImagePullPolicy.Missing, now)
        {
            Commit = commit,
            FileEditId = recordId,
        };

    /// <summary>
    /// Deploys <paramref name="commit"/>, one the stack ran before, instead of the branch head. Images are pulled only
    /// when missing: the commit names the images it ran with.
    /// </summary>
    /// <param name="approvedCommit">The commit itself, when the user approves it unsigned for a stack that requires signed commits.</param>
    /// <exception cref="DomainValidationException">An approved commit other than the one rolled back to.</exception>
    public static Deployment QueueRollback(
        StackId stackId, UserId requestedBy, string requestedByName, CommitSha commit, DateTimeOffset now, CommitSha? approvedCommit = null)
    {
        if (approvedCommit is not null && approvedCommit != commit)
        {
            throw new DomainValidationException(
                $"A rollback to {commit.Short} can approve only that commit, not {approvedCommit.Short}.");
        }

        return new(
            DeploymentId.New(), stackId, DeploymentTrigger.Rollback, requestedBy, requestedByName, ImagePullPolicy.Missing, now, approvedCommit)
        {
            Commit = commit,
        };
    }

    /// <summary>True when the deployment must use <see cref="Commit"/> instead of the branch head.</summary>
    public bool IsPinned => Trigger is DeploymentTrigger.Rehydrate or DeploymentTrigger.ImageUpdate or DeploymentTrigger.Rollback
        or DeploymentTrigger.SecretEdit or DeploymentTrigger.FileEdit;

    /// <summary>True for deployments a user started by hand.</summary>
    public bool IsByHand => Trigger is DeploymentTrigger.Manual or DeploymentTrigger.Rollback;

    public void Start(DateTimeOffset now)
    {
        TransitionTo(DeploymentStatus.Running, DeploymentStatus.Queued);
        StartedAt = now;
    }

    public void ResolveCommit(CommitSha commit)
    {
        EnsureStatus(DeploymentStatus.Running);
        if (Commit is not null && Commit != commit)
        {
            throw new DomainConflictException($"Deployment {Id} is already pinned to commit {Commit.Short}.");
        }

        Commit = commit;
    }

    /// <summary>Records the first line of the deployed commit's message, for the panel's history.</summary>
    public void RecordCommitSubject(string? subject)
    {
        EnsureStatus(DeploymentStatus.Running);
        var line = subject?.Split('\n', 2)[0].Trim();
        CommitSubject = string.IsNullOrEmpty(line) ? null
            : line.Length > MaxCommitSubjectLength ? line[..(MaxCommitSubjectLength - 1)] + "…" : line;
    }

    /// <summary>True for deployments nobody started by hand: they must not move a stack off the line of its deployed commit.</summary>
    public bool IsAutomatic => Trigger is DeploymentTrigger.Webhook or DeploymentTrigger.DeployHook or DeploymentTrigger.ImageUpdate;

    public void RecordSigned(UserId signer, string signerName, string keyFingerprint)
    {
        EnsureStatus(DeploymentStatus.Running);
        Endorsement = CommitEndorsement.Signed;
        EndorsementProblem = null;
        SignedBy = signer;
        SignerName = signerName;
        SigningKeyFingerprint = keyFingerprint;
    }

    /// <summary>The commit is an update commit of the aggregator on endorsed content (ADR-0015).</summary>
    /// <param name="signer">Who signed the content under the updates; null when it was approved by its SHA instead.</param>
    public void RecordImageUpdate(ImageUpdateRecordId recordId, (UserId Id, string Name, string Fingerprint)? signer)
    {
        EnsureStatus(DeploymentStatus.Running);
        Endorsement = CommitEndorsement.ImageUpdate;
        EndorsementProblem = null;
        ImageUpdateId = recordId;
        SignedBy = signer?.Id;
        SignerName = signer?.Name;
        SigningKeyFingerprint = signer?.Fingerprint;
    }

    /// <summary>The commit is a secret edit commit of the aggregator on endorsed content (ADR-0020).</summary>
    /// <param name="signer">Who signed the content under the aggregator's commits; null when it was approved by its SHA instead.</param>
    public void RecordSecretEdit(SecretEditRecordId recordId, (UserId Id, string Name, string Fingerprint)? signer)
    {
        EnsureStatus(DeploymentStatus.Running);
        Endorsement = CommitEndorsement.SecretEdit;
        EndorsementProblem = null;
        SecretEditId = recordId;
        SignedBy = signer?.Id;
        SignerName = signer?.Name;
        SigningKeyFingerprint = signer?.Fingerprint;
    }

    /// <summary>The commit is a file edit commit of the aggregator on endorsed content (ADR-0028).</summary>
    /// <param name="signer">Who signed the content under the aggregator's commits; null when it was approved by its SHA instead.</param>
    public void RecordFileEdit(FileEditRecordId recordId, (UserId Id, string Name, string Fingerprint)? signer)
    {
        EnsureStatus(DeploymentStatus.Running);
        Endorsement = CommitEndorsement.FileEdit;
        EndorsementProblem = null;
        FileEditId = recordId;
        SignedBy = signer?.Id;
        SignerName = signer?.Name;
        SigningKeyFingerprint = signer?.Fingerprint;
    }

    /// <summary>The commit is a re-encryption commit of the aggregator on endorsed content (ADR-0024).</summary>
    /// <param name="signer">Who signed the content under the aggregator's commits; null when it was approved by its SHA instead.</param>
    public void RecordReencryption(ReencryptionRecordId recordId, (UserId Id, string Name, string Fingerprint)? signer)
    {
        EnsureStatus(DeploymentStatus.Running);
        Endorsement = CommitEndorsement.Reencryption;
        EndorsementProblem = null;
        ReencryptionId = recordId;
        SignedBy = signer?.Id;
        SignerName = signer?.Name;
        SigningKeyFingerprint = signer?.Fingerprint;
    }

    /// <summary>
    /// The commit changes nothing the stack runs (ADR-0024 point 7): the deployment ends here, before the agent, and
    /// succeeds as soon as <see cref="Succeed"/> is called.
    /// </summary>
    public void MarkUnchanged()
    {
        EnsureStatus(DeploymentStatus.Running);
        if (Trigger != DeploymentTrigger.Webhook)
        {
            throw new DomainConflictException($"Only a push deployment skips an unchanged commit; deployment {Id} is {Trigger}.");
        }

        Unchanged = true;
    }

    /// <summary>The commit is not endorsed by a signature for <paramref name="problem"/>, but it is the approved one.</summary>
    public void RecordApprovedUnsigned(EndorsementProblem problem)
    {
        EnsureStatus(DeploymentStatus.Running);
        if (!IsByHand || ApprovedCommit is null || ApprovedCommit != Commit)
        {
            throw new DomainConflictException($"Deployment {Id} did not approve commit {Commit?.Short}.");
        }

        Endorsement = CommitEndorsement.ApprovedUnsigned;
        EndorsementProblem = problem;
    }

    public void RecordAlreadyDeployed()
    {
        EnsureStatus(DeploymentStatus.Running);
        Endorsement = CommitEndorsement.AlreadyDeployed;
    }

    public void RecordRejected(EndorsementProblem problem)
    {
        EnsureStatus(DeploymentStatus.Running);
        Endorsement = CommitEndorsement.Rejected;
        EndorsementProblem = problem;
    }

    public void Succeed(DateTimeOffset now)
    {
        if (Commit is null)
        {
            throw new DomainConflictException($"Deployment {Id} cannot succeed without a resolved commit.");
        }

        TransitionTo(DeploymentStatus.Succeeded, DeploymentStatus.Running);
        FinishedAt = now;
    }

    public void Fail(string error, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(error))
        {
            throw new DomainValidationException("Failure reason must not be empty.");
        }

        TransitionTo(DeploymentStatus.Failed, DeploymentStatus.Queued, DeploymentStatus.Running);
        Error = error.Length > MaxErrorLength ? error[..MaxErrorLength] : error;
        FinishedAt = now;
    }

    public void AppendLog(DeploymentLogLevel level, string text, DateTimeOffset now)
    {
        if (IsFinished)
        {
            throw new DomainConflictException($"Deployment {Id} is {Status}; its log is closed.");
        }

        if (log.Count > MaxLogLines)
        {
            return;
        }

        if (log.Count == MaxLogLines)
        {
            log.Add(new DeploymentLogLine(log.Count, now, DeploymentLogLevel.Warning, "Log limit reached; further lines are dropped."));
            return;
        }

        var line = text.Length > MaxLogLineLength ? text[..MaxLogLineLength] : text;
        log.Add(new DeploymentLogLine(log.Count, now, level, line));
    }

    public void Cancel(DateTimeOffset now)
    {
        TransitionTo(DeploymentStatus.Cancelled, DeploymentStatus.Queued, DeploymentStatus.Running);
        FinishedAt = now;
    }

    private void TransitionTo(DeploymentStatus target, params ReadOnlySpan<DeploymentStatus> allowedFrom)
    {
        EnsureStatus(allowedFrom, target);
        Status = target;
    }

    private void EnsureStatus(DeploymentStatus expected) => EnsureStatus([expected], target: null);

    private void EnsureStatus(ReadOnlySpan<DeploymentStatus> allowed, DeploymentStatus? target)
    {
        if (allowed.Contains(Status))
        {
            return;
        }

        var action = target is null ? "this operation" : $"moving to {target}";
        throw new DomainConflictException($"Deployment {Id} is {Status}; {action} is not allowed.");
    }
}

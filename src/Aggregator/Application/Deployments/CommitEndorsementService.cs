using System.Text;
using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Images;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Application.Stacks;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Deployments;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.Images;
using ContainerForest.Aggregator.Domain.Repositories;
using ContainerForest.Aggregator.Domain.Secrets;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Deployments;

/// <summary>The user whose signing key signed a commit, as a deployment records it.</summary>
public sealed record CommitSigner(UserId UserId, string UserName, string Fingerprint, SigningKey Key, string Description);

/// <summary>What endorses a commit, or why nothing does.</summary>
/// <param name="Problem">Null when the commit is endorsed.</param>
/// <param name="Detail">Why not, for the deployment log; what endorses it otherwise.</param>
/// <param name="Signer">Who signed the commit or, for an aggregator's commit, the content under the aggregator's commits.</param>
/// <param name="Update">The record of an image update commit; null for any other.</param>
/// <param name="ApprovedRoot">The content under the aggregator's commits was approved by its SHA rather than signed.</param>
/// <param name="SecretEdit">The record of a secret edit commit (ADR-0020); null for any other.</param>
/// <param name="Reencryption">The record of a re-encryption commit (ADR-0024); null for any other.</param>
/// <param name="FileEdit">The record of a file edit commit (ADR-0028); null for any other.</param>
public sealed record CommitEndorsementResult(
    EndorsementProblem? Problem,
    string Detail,
    CommitSigner? Signer = null,
    ImageUpdateRecord? Update = null,
    bool ApprovedRoot = false,
    SecretEditRecord? SecretEdit = null,
    ReencryptionRecord? Reencryption = null,
    FileEditRecord? FileEdit = null)
{
    public bool IsEndorsed => Problem is null;
}

/// <summary>
/// Decides whether someone who may deploy the stack endorsed a commit (ADR-0011): a signature with their key within its
/// environments or, for a commit of the aggregator, a matching record on top of endorsed content: an image update
/// (ADR-0015), a secret edit (ADR-0020), a re-encryption (ADR-0024) or a file edit (ADR-0028), in any order, up to <see cref="MaxUpdateChain"/> in a row.
/// Used by <see cref="Steps.VerifyCommitStep"/> before decrypting secrets, and by the aggregator before committing on a head.
/// </summary>
public sealed class CommitEndorsementService(
    ICommitInspector inspector,
    ICommitSignatureVerifier verifier,
    ISigningKeyRepository keys,
    IUserRepository users,
    IRoleAssignmentRepository roleAssignments,
    IImageUpdateRecordRepository updates,
    ISecretEditRecordRepository secretEdits,
    IDeploymentRepository deployments,
    IComposeImageRewriter rewriter,
    IReencryptionRecordRepository reencryptions,
    IAgeKeyRepository ageKeys,
    ISecretProtector protector,
    ISopsDecryptor sops,
    ISopsConfigReader configs,
    IFileEditRecordRepository fileEdits)
{
    /// <summary>Aggregator's commits in a row before the content under them must be endorsed by a person again.</summary>
    public const int MaxUpdateChain = 100;

    /// <summary>
    /// The record of a commit the aggregator made on this stack, or on its repository's branch (a re-encryption, or an
    /// image update of another stack that leaves this one alone); null for any other commit.
    /// </summary>
    public async Task<IAggregatorCommitRecord?> FindRecordAsync(Stack stack, CommitSha commit, CancellationToken cancellationToken) =>
        (IAggregatorCommitRecord?)await updates.FindByCommitAsync(stack.Id, commit, cancellationToken)
        ?? (IAggregatorCommitRecord?)await secretEdits.FindByCommitAsync(stack.Id, commit, cancellationToken)
        ?? (IAggregatorCommitRecord?)await fileEdits.FindByCommitAsync(stack.Id, commit, cancellationToken)
        ?? (IAggregatorCommitRecord?)await reencryptions.FindByCommitAsync(stack.RepositoryId, commit, cancellationToken)
        ?? await FindNeighbourUpdateAsync(updates, stack, commit, cancellationToken);

    /// <summary>
    /// The record of an image update made for another stack of the repository. Only when the file it changes is outside
    /// this stack's directory: a deployment reads nothing else, so the commit deploys here exactly what its parent does.
    /// </summary>
    public static async Task<ImageUpdateRecord?> FindNeighbourUpdateAsync(
        IImageUpdateRecordRepository updates, Stack stack, CommitSha commit, CancellationToken cancellationToken)
    {
        var directory = stack.ComposePath.Directory;
        return directory.Length > 0
            && await updates.FindInRepositoryAsync(stack.RepositoryId, commit, cancellationToken) is { } update
            && update.StackId != stack.Id
            && !update.ComposePath.Value.StartsWith(directory + "/", StringComparison.Ordinal)
                ? update
                : null;
    }

    /// <summary>
    /// Null when the aggregator may put a commit of its own on <paramref name="head"/>: for a stack that requires
    /// signed commits, the head must be endorsed as an automatic deployment would need it, otherwise the aggregator's
    /// commit would carry content nobody endorsed into a deployment. Otherwise why not.
    /// </summary>
    public async Task<string?> CheckHeadAsync(
        GitRepository repository, DockerEnvironment environment, Stack stack, CommitSha head, CancellationToken cancellationToken)
    {
        if (!stack.RequireSignedCommits)
        {
            return null;
        }

        var result = await EvaluateAsync(repository, environment, stack, head, StackOperation.Redeploy, cancellationToken);
        if (!result.IsEndorsed && !await deployments.WasApprovedAsync(stack.Id, head, cancellationToken))
        {
            return $"The stack requires signed commits and the head of {stack.Branch} is not endorsed ({result.Detail})";
        }

        return await DescendsFromDeployedAsync(repository, stack, head, cancellationToken)
            ? null
            : $"The head {head.Short} of {stack.Branch} does not descend from the deployed commit";
    }

    /// <param name="operation">What the deployment does; the signer must be allowed to.</param>
    public async Task<CommitEndorsementResult> EvaluateAsync(
        GitRepository repository,
        DockerEnvironment environment,
        Stack stack,
        CommitSha commit,
        StackOperation operation,
        CancellationToken cancellationToken)
    {
        var signed = await EvaluateSignatureAsync(repository, environment, stack, commit, operation, cancellationToken);
        if (signed.IsEndorsed || signed.Problem is not (EndorsementProblem.Unsigned or EndorsementProblem.UnknownKey))
        {
            return signed;
        }

        // The aggregator's own key is unknown on purpose: its commits are endorsed by their records, not its signature.
        var record = await FindRecordAsync(stack, commit, cancellationToken);
        return record is null
            ? signed
            : await EvaluateChainAsync(repository, environment, stack, record, operation, cancellationToken);
    }

    private async Task<CommitEndorsementResult> EvaluateChainAsync(
        GitRepository repository,
        DockerEnvironment environment,
        Stack stack,
        IAggregatorCommitRecord first,
        StackOperation operation,
        CancellationToken cancellationToken)
    {
        var problem = ProblemOf(first);
        var what = Describe(first);
        var record = first;
        for (var step = 0; step < MaxUpdateChain; step++)
        {
            var mismatch = record switch
            {
                ImageUpdateRecord update => await CheckDiffAsync(repository, update, cancellationToken),
                SecretEditRecord edit => await CheckSecretEditAsync(repository, environment, stack, edit, operation, cancellationToken),
                ReencryptionRecord reencryption => await CheckReencryptionAsync(repository, stack, reencryption, cancellationToken),
                FileEditRecord edit => await CheckFileEditAsync(repository, environment, stack, edit, operation, cancellationToken),
                _ => $"commit {record.Commit.Short} has a record of an unknown kind",
            };
            if (mismatch is not null)
            {
                return new CommitEndorsementResult(ProblemOf(record), mismatch);
            }

            var parent = record.Parent;
            var signed = await EvaluateSignatureAsync(repository, environment, stack, parent, operation, cancellationToken);
            if (signed.IsEndorsed)
            {
                return Endorsed(first, $"commit {first.Commit.Short} is {what} on {parent.Short}, {signed.Detail}", signed.Signer);
            }

            if (await deployments.WasApprovedAsync(stack.Id, parent, cancellationToken))
            {
                return Endorsed(first, $"commit {first.Commit.Short} is {what} on {parent.Short}, which was approved by its SHA", approvedRoot: true);
            }

            if (signed.Problem is not (EndorsementProblem.Unsigned or EndorsementProblem.UnknownKey)
                || await FindRecordAsync(stack, parent, cancellationToken) is not { } next)
            {
                return new CommitEndorsementResult(
                    problem, $"commit {first.Commit.Short} is {what}, but the content under it is not endorsed: {signed.Detail}");
            }

            record = next;
        }

        return new CommitEndorsementResult(
            problem,
            $"commit {first.Commit.Short} is the last of more than {MaxUpdateChain} commits of the aggregator in a row; " +
            "push a commit signed by someone who may deploy the stack");
    }

    private static CommitEndorsementResult Endorsed(
        IAggregatorCommitRecord first, string detail, CommitSigner? signer = null, bool approvedRoot = false) =>
        new(null, detail, signer, first as ImageUpdateRecord, approvedRoot, first as SecretEditRecord, first as ReencryptionRecord, first as FileEditRecord);

    private static EndorsementProblem ProblemOf(IAggregatorCommitRecord record) => record switch
    {
        SecretEditRecord => EndorsementProblem.SecretEditMismatch,
        ReencryptionRecord => EndorsementProblem.ReencryptionMismatch,
        FileEditRecord => EndorsementProblem.FileEditMismatch,
        _ => EndorsementProblem.ImageUpdateMismatch,
    };

    private static string Describe(IAggregatorCommitRecord record) => record switch
    {
        SecretEditRecord edit => $"a secret edit of {edit.Path} by {edit.EditedByName}",
        ReencryptionRecord reencryption => $"a re-encryption asked for by {reencryption.RequestedByName}",
        FileEditRecord edit => edit.Files.Count == 1
            ? $"a file edit of {edit.Files[0].Path} by {edit.EditedByName}"
            : $"a file edit of {edit.Files.Count} files by {edit.EditedByName}",
        _ => "an image update",
    };

    /// <summary>
    /// Null when the commit changes exactly the recorded blobs (ADR-0024 point 8), .sops.yaml only in its recipients,
    /// and each re-encrypted file of the stack decrypts to the plain text its parent had: the content is the parent's,
    /// so the commit adds nobody to the endorsement. Files outside the stack are bound by their blobs only.
    /// </summary>
    private async Task<string?> CheckReencryptionAsync(
        GitRepository repository, Stack stack, ReencryptionRecord record, CancellationToken cancellationToken)
    {
        var expected = record.Files.ToDictionary(f => f.Path, f => f.BlobSha, StringComparer.Ordinal);
        if (record.SopsConfigBlobSha is { } configBlob)
        {
            expected[ReencryptionRecord.SopsConfigPath] = configBlob;
        }

        var first = expected.Keys.First();
        var diff = await inspector.DiffAsync(repository, record.Commit, first, cancellationToken);
        if (diff is null || diff.Parent != record.Parent)
        {
            return $"commit {record.Commit.Short} is not the recorded re-encryption on {record.Parent.Short}";
        }

        if (!diff.ChangedPaths.ToHashSet(StringComparer.Ordinal).SetEquals(expected.Keys))
        {
            return $"commit {record.Commit.Short} changes other files than the recorded re-encryption";
        }

        var directory = stack.ComposePath.Directory;
        var prefix = directory.Length == 0 ? "" : directory + "/";
        IReadOnlyList<string>? identities = null;
        foreach (var (path, blob) in expected)
        {
            var file = path == first ? diff : await inspector.DiffAsync(repository, record.Commit, path, cancellationToken);
            if (file is null || file.ModeChanged || file.Before is null || file.After is null || GitObjects.BlobSha(file.After) != blob)
            {
                return $"commit {record.Commit.Short} changes {path} beyond the recorded re-encryption";
            }

            if (path == ReencryptionRecord.SopsConfigPath)
            {
                if (!configs.SameExceptRecipients(Encoding.UTF8.GetString(file.Before), Encoding.UTF8.GetString(file.After)))
                {
                    return $"commit {record.Commit.Short} changes .sops.yaml beyond its recipients";
                }

                continue;
            }

            if (!path.StartsWith(prefix, StringComparison.Ordinal))
            {
                continue;
            }

            identities ??= await IdentitiesAsync(stack, cancellationToken);
            var filePath = StackFilePath.Parse(path);
            try
            {
                var before = await sops.DecryptAsync(filePath, file.Before, identities, cancellationToken);
                var after = await sops.DecryptAsync(filePath, file.After, identities, cancellationToken);
                if (!before.AsSpan().SequenceEqual(after))
                {
                    return $"commit {record.Commit.Short} changes the content of {path}, not only its recipients";
                }
            }
            catch (SopsDecryptionException ex)
            {
                return $"commit {record.Commit.Short} re-encrypts {path}, which cannot be compared: {ex.Message}";
            }
        }

        return null;
    }

    private async Task<IReadOnlyList<string>> IdentitiesAsync(Stack stack, CancellationToken cancellationToken)
    {
        var serving = (await ageKeys.ListByEnvironmentAsync(stack.EnvironmentId, cancellationToken)).Where(k => k.Serves(stack));
        var identities = new List<string>();
        foreach (var key in serving)
        {
            try
            {
                identities.Add(protector.Unprotect(SecretPurpose.AgeIdentity, key.ProtectedIdentity));
            }
            catch (SecretUnreadableException)
            {
                // A key whose private part is lost decrypts nothing; the others may.
            }
        }

        return identities;
    }

    /// <summary>
    /// Null when the commit replaces exactly the recorded file with exactly the recorded blob, and its editor may still
    /// deploy the stack (ADR-0020, item 5): the record binds the ciphertext, so it binds the content.
    /// </summary>
    private async Task<string?> CheckSecretEditAsync(
        GitRepository repository,
        DockerEnvironment environment,
        Stack stack,
        SecretEditRecord record,
        StackOperation operation,
        CancellationToken cancellationToken)
    {
        var path = record.Path.Value;
        var diff = await inspector.DiffAsync(repository, record.Commit, path, cancellationToken);
        if (diff is null || diff.Parent != record.Parent)
        {
            return $"commit {record.Commit.Short} is not the recorded secret edit on {record.Parent.Short}";
        }

        if (diff.ChangedPaths.Count != 1 || diff.ChangedPaths[0] != path || diff.ModeChanged || diff.Before is null || diff.After is null
            || GitObjects.BlobSha(diff.After) != record.BlobSha)
        {
            return $"commit {record.Commit.Short} changes more than the recorded content of {path}";
        }

        var editor = await users.FindAsync(record.EditedBy, cancellationToken);
        if (editor is not { IsActive: true })
        {
            return $"commit {record.Commit.Short} is a secret edit by {record.EditedByName}, who is deactivated or removed";
        }

        var assignments = await roleAssignments.ListForUserAsync(editor.Id, cancellationToken);
        return AccessPolicy.CanPerform(Actor.FromUser(editor), environment, stack, assignments, operation)
            ? null
            : $"commit {record.Commit.Short} is a secret edit by {editor.UserName}, who may no longer deploy the stack";
    }

    /// <summary>
    /// Null when the commit changes exactly the recorded files to exactly the recorded blobs (ADR-0028, item 4): a
    /// changed file keeps its mode, a created one is a regular file, a deleted one is gone; and its editor may still
    /// deploy the stack. The record binds the blobs, so it binds the content.
    /// </summary>
    private async Task<string?> CheckFileEditAsync(
        GitRepository repository,
        DockerEnvironment environment,
        Stack stack,
        FileEditRecord record,
        StackOperation operation,
        CancellationToken cancellationToken)
    {
        var first = record.Files[0].Path;
        var diff = await inspector.DiffAsync(repository, record.Commit, first, cancellationToken);
        if (diff is null || diff.Parent != record.Parent)
        {
            return $"commit {record.Commit.Short} is not the recorded file edit on {record.Parent.Short}";
        }

        if (!diff.ChangedPaths.ToHashSet(StringComparer.Ordinal).SetEquals(record.Files.Select(f => f.Path)))
        {
            return $"commit {record.Commit.Short} changes other files than the recorded file edit";
        }

        foreach (var expected in record.Files)
        {
            var file = expected.Path == first ? diff : await inspector.DiffAsync(repository, record.Commit, expected.Path, cancellationToken);
            var matches = file is not null && !file.ModeChanged && expected.BlobSha switch
            {
                null => !file.AfterExists,
                { } blob => file.After is not null && GitObjects.BlobSha(file.After) == blob && (file.Before is not null || file.AfterIsRegular),
            };
            if (!matches)
            {
                return $"commit {record.Commit.Short} changes {expected.Path} beyond the recorded file edit";
            }
        }

        var editor = await users.FindAsync(record.EditedBy, cancellationToken);
        if (editor is not { IsActive: true })
        {
            return $"commit {record.Commit.Short} is a file edit by {record.EditedByName}, who is deactivated or removed";
        }

        var assignments = await roleAssignments.ListForUserAsync(editor.Id, cancellationToken);
        return AccessPolicy.CanPerform(Actor.FromUser(editor), environment, stack, assignments, operation)
            ? null
            : $"commit {record.Commit.Short} is a file edit by {editor.UserName}, who may no longer deploy the stack";
    }

    /// <summary>Null when the commit changes exactly what its record says; otherwise what differs.</summary>
    private async Task<string?> CheckDiffAsync(GitRepository repository, ImageUpdateRecord record, CancellationToken cancellationToken)
    {
        var path = record.ComposePath.Value;
        var diff = await inspector.DiffAsync(repository, record.Commit, path, cancellationToken);
        if (diff is null || diff.Parent != record.Parent)
        {
            return $"commit {record.Commit.Short} is not the recorded image update on {record.Parent.Short}";
        }

        if (diff.ChangedPaths.Count != 1 || diff.ChangedPaths[0] != path || diff.ModeChanged || diff.Before is null || diff.After is null)
        {
            return $"commit {record.Commit.Short} changes more than the image values in {path}";
        }

        // The difference is computed again rather than trusted: the commit must be the parent with exactly these changes.
        var expected = rewriter.Apply(Decode(diff.Before), record.Changes);
        return expected is not null && expected == Decode(diff.After)
            ? null
            : $"commit {record.Commit.Short} changes {path} beyond the recorded image values";
    }

    private static string Decode(byte[] content) => new UTF8Encoding(false, throwOnInvalidBytes: false).GetString(content);

    /// <summary>True when the commit is the deployed one or descends from it; always for a stack never deployed.</summary>
    public async Task<bool> DescendsFromDeployedAsync(GitRepository repository, Stack stack, CommitSha commit, CancellationToken cancellationToken) =>
        stack.DeployedCommit is not { } deployed
        || deployed == commit
        || await inspector.DescendsFromAsync(repository, commit, deployed, cancellationToken);

    /// <summary>The signature check of ADR-0011; also for the parents of update commits.</summary>
    public async Task<CommitEndorsementResult> EvaluateSignatureAsync(
        GitRepository repository,
        DockerEnvironment environment,
        Stack stack,
        CommitSha commit,
        StackOperation operation,
        CancellationToken cancellationToken)
    {
        var data = await inspector.ReadSignatureAsync(repository, commit, cancellationToken);
        if (data is null)
        {
            return new(EndorsementProblem.Unsigned, $"commit {commit.Short} is not signed");
        }

        if (!SshSignature.TryParse(data.Signature, out var signature))
        {
            return SshSignature.IsSshSignature(data.Signature)
                ? new(EndorsementProblem.UnsupportedSignature, $"commit {commit.Short} has an SSH signature with a key type that is not accepted")
                : new(EndorsementProblem.UnsupportedSignature, $"commit {commit.Short} is signed with GPG or X.509; only SSH signatures are checked");
        }

        if (signature.Namespace != SshSignature.GitNamespace)
        {
            return new(EndorsementProblem.InvalidSignature, $"the signature of commit {commit.Short} was not made for git");
        }

        var fingerprint = signature.PublicKey.Fingerprint;
        var key = await keys.FindByFingerprintAsync(fingerprint, cancellationToken);
        if (key is null)
        {
            return new(EndorsementProblem.UnknownKey, $"commit {commit.Short} is signed with key {fingerprint}, which no user has added");
        }

        // Cryptography first: a forged signature must not even get the key's owner named in the log.
        if (!await verifier.VerifyAsync(key.ParsedKey, signature, data.SignedData, cancellationToken))
        {
            return new(EndorsementProblem.InvalidSignature, $"the signature of commit {commit.Short} does not verify with key {fingerprint}");
        }

        var owner = await users.FindAsync(key.UserId, cancellationToken);
        if (owner is not { IsActive: true })
        {
            return new(EndorsementProblem.SignerMayNotDeploy, $"commit {commit.Short} is signed by a deactivated user's key '{key.Name}'");
        }

        var who = $"{owner.UserName}'s key '{key.Name}' ({fingerprint})";
        if (!key.Scope.Reaches(environment.Id))
        {
            return new(EndorsementProblem.KeyOutsideScope, $"commit {commit.Short} is signed with {who}, which is limited to other environments");
        }

        var assignments = await roleAssignments.ListForUserAsync(owner.Id, cancellationToken);
        if (!AccessPolicy.CanPerform(new Actor(owner, key.Scope), environment, stack, assignments, operation))
        {
            return new(EndorsementProblem.SignerMayNotDeploy, $"commit {commit.Short} is signed with {who}, but {owner.UserName} may not deploy the stack");
        }

        var addedBy = key.AddedByAdministrator ? ", added by an administrator" : "";
        return new(null, $"signed with {who}{addedBy}", new CommitSigner(owner.Id, owner.UserName, fingerprint, key, who + addedBy));
    }
}

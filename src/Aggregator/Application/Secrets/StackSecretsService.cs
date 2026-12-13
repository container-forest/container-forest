using System.Text;
using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Audit;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.Images;
using ContainerForest.Aggregator.Application.Repositories;
using ContainerForest.Aggregator.Application.Settings;
using ContainerForest.Aggregator.Application.Stacks;
using ContainerForest.Aggregator.Application.Webhooks;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Audit;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Deployments;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.Repositories;
using ContainerForest.Aggregator.Domain.Secrets;
using ContainerForest.Aggregator.Domain.Stacks;
using Microsoft.Extensions.Logging;

namespace ContainerForest.Aggregator.Application.Secrets;

/// <summary>Whose key a recipient of a secret file is.</summary>
public enum SecretKeyKind
{
    /// <summary>A key of an environment: secrets its stacks share.</summary>
    Environment,

    /// <summary>A key of one stack (ADR-0012).</summary>
    Stack,

    /// <summary>No key the aggregator has and not registered for the stack's environment (ADR-0024): someone's own key.</summary>
    Unknown,

    /// <summary>A registered recovery key (ADR-0024) that applies to the stack's environment.</summary>
    Recovery,

    /// <summary>A recovery key that was registered and has been removed: it still reads this file.</summary>
    RemovedRecovery,
}

/// <param name="Name">"R2" for an environment key, "R2/app" for a stack key, a recovery key's name; null for an unknown key.</param>
public sealed record SecretRecipient(string Recipient, SecretKeyKind Kind, string? Name);

/// <param name="Path">From the repository root.</param>
/// <param name="Format">"yaml", "json", "dotenv", "ini" or "binary", by the extension, as sops chooses it.</param>
/// <param name="Decryptable">A recipient is a key a deployment of this stack decrypts with.</param>
/// <param name="Selectors">The file's own "encrypted_regex"-like settings, when it encrypts only some values.</param>
/// <param name="LastCommit">The newest commit that changed the file, up to the commit listed.</param>
public sealed record StackSecretFile(
    StackFilePath Path,
    string Format,
    IReadOnlyList<SecretRecipient> Recipients,
    bool Decryptable,
    bool PartiallyEncrypted,
    IReadOnlyList<string> Selectors,
    bool MacOnlyEncrypted,
    FileCommit? LastCommit);

/// <param name="Commit">The commit the files are listed at.</param>
/// <param name="Head">The branch head: edits go on top of it.</param>
/// <param name="CanReveal">The current user may reveal the files: they may deploy the stack, with credentials that may decrypt secrets.</param>
/// <param name="CanEdit">The current user may edit the files here; when not, <paramref name="EditUnavailable"/> says why if it is not only the role.</param>
public sealed record StackSecretList(
    CommitSha Commit,
    CommitSha Head,
    CommitSha? DeployedCommit,
    IReadOnlyList<StackSecretFile> Files,
    bool CanReveal,
    bool CanEdit,
    string? EditUnavailable);

/// <param name="EncryptedValues">Where the values that are encrypted in git are in <paramref name="Content"/>; the rest is plain text in git too.</param>
/// <param name="Unverified">Decrypted although the MAC does not match: someone changed the file outside sops.</param>
public sealed record RevealedSecret(
    StackFilePath Path, CommitSha Commit, byte[] Content, IReadOnlyList<SopsValueRange> EncryptedValues, bool Unverified)
{
    public override string ToString() => $"{nameof(RevealedSecret)} {{ Path = {Path}, Commit = {Commit} }}";
}

/// <param name="Path">From the repository root.</param>
/// <param name="BaseCommit">The commit the editor revealed the file at: the edit is refused if the file changed since.</param>
/// <param name="Content">The new plain text.</param>
/// <param name="AllowPlainValues">The editor saw which values will be plain text in git and accepts it (ADR-0020, item 3a).</param>
/// <param name="IgnoreMac">The file in git fails its MAC and the editor saw it unverified; saving encrypts it with a valid one.</param>
/// <param name="DryRun">Only say what the commit would do; nothing is committed.</param>
public sealed record SecretEditRequest(
    StackFilePath Path,
    CommitSha BaseCommit,
    byte[] Content,
    string? Message,
    bool AllowPlainValues,
    bool IgnoreMac,
    bool DryRun,
    string? Confirmation)
{
    public override string ToString() => $"{nameof(SecretEditRequest)} {{ Path = {Path}, BaseCommit = {BaseCommit} }}";
}

/// <param name="Committed">False for a dry run.</param>
/// <param name="DeploymentId">The deployment queued for the commit; null when a running or queued one deploys it.</param>
/// <param name="BecomingPlain">Values encrypted in git now that the commit would store in plain text.</param>
/// <param name="NewPlain">New values the rule does not encrypt.</param>
/// <param name="EncryptedValues">Where the values the commit encrypts are in the edited plain text, so the review can mask them.</param>
/// <param name="DeploymentNumber">The queued deployment's number within the stack; null without one.</param>
public sealed record SecretEditResult(
    bool Committed,
    CommitSha? Commit,
    DeploymentId? DeploymentId,
    IReadOnlyList<string> RecipientsBefore,
    IReadOnlyList<string> RecipientsAfter,
    IReadOnlyList<string> BecomingPlain,
    IReadOnlyList<string> NewPlain,
    IReadOnlyList<SopsValueRange> EncryptedValues,
    int? DeploymentNumber = null);

/// <summary>
/// A stack's SOPS files in the panel (ADR-0020): listing them, revealing one at any commit of its history, and editing
/// it, which the aggregator encrypts, commits with the connection's push token, records and deploys like an image
/// update. Revealing and editing need the stack's deploy permission, the same people as the git filter; a session also
/// needs a fresh identity confirmation, and editing is for sessions only.
/// </summary>
public sealed partial class StackSecretsService(
    CurrentActor currentActor,
    IdentityConfirmations confirmations,
    IEnvironmentRepository environments,
    IStackRepository stacks,
    IRoleAssignmentRepository roleAssignments,
    IGitRepositoryRepository repositories,
    IGitConnectionRepository connections,
    IAgeKeyRepository keys,
    IRecoveryKeyRepository recoveryKeys,
    ISecretEditRecordRepository records,
    IGitSource git,
    ICommitInspector inspector,
    IGitWriter writer,
    ICommitSigner signer,
    AggregatorSigningKeyService signingKeys,
    CommitEndorsementService endorsements,
    ISopsDecryptor decryptor,
    ISopsEncryptor encryptor,
    ISopsConfigReader configs,
    ISopsValueReader values,
    ISecretProtector protector,
    IDeploymentRepository deployments,
    IDeploymentQueue queue,
    PushDeploymentGate gate,
    IAgentChannel agents,
    ImageUpdateLocks locks,
    ImageUpdateOptions commitOptions,
    DeploymentOptions deploymentOptions,
    IUnitOfWork unitOfWork,
    IAuditTrail audit,
    TimeProvider time,
    ILogger<StackSecretsService> logger)
{
    public const string SopsConfigPath = ".sops.yaml";

    public const int MaxHistory = 100;

    public const int MaxMessageLength = 1000;

    /// <summary>Pushes refused because the branch moved, before the edit fails.</summary>
    public const int MaxPushAttempts = ImageUpdateService.MaxPushAttempts;

    /// <summary>The stack's SOPS files at <paramref name="commit"/>, or at the branch head.</summary>
    /// <exception cref="NotFoundException">No such stack visible to the user, or the commit is not on its branch.</exception>
    public async Task<StackSecretList> ListAsync(StackId stackId, CommitSha? commit, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync(stackId, cancellationToken);
        var head = await FetchAsync(loaded, cancellationToken);
        var at = commit ?? head;
        await EnsureOnBranchAsync(loaded, head, at, cancellationToken);

        var directory = loaded.Stack.ComposePath.Directory;
        var snapshot = await git.ReadAsync(loaded.Repository, at, directory, deploymentOptions.MaxBundleBytes, cancellationToken);
        var encrypted = snapshot.Files.Where(f => SopsFile.IsEncrypted(f.Path, f.Content)).ToList();
        var recipients = encrypted.SelectMany(f => SopsFile.AgeRecipients(f.Content)).ToHashSet(StringComparer.Ordinal);
        var known = await keys.FindByRecipientsAsync(recipients, cancellationToken);
        var keyDirectory = await SecretKeyDirectory.LoadAsync(keys, recoveryKeys, environments, stacks, cancellationToken);

        var files = new List<StackSecretFile>();
        foreach (var file in encrypted.OrderBy(f => f.Path.Value, StringComparer.Ordinal))
        {
            var path = InRepository(loaded.Stack, file.Path);
            var fileRecipients = SopsFile.AgeRecipients(file.Content).Order(StringComparer.Ordinal)
                .Select(r => keyDirectory.Classify(r, loaded.Stack.EnvironmentId) switch
                {
                    { Kind: RecipientKind.Environment } c => new SecretRecipient(r, SecretKeyKind.Environment, c.Name),
                    { Kind: RecipientKind.Stack } c => new SecretRecipient(r, SecretKeyKind.Stack, c.Name),
                    { Kind: RecipientKind.Recovery } c => new SecretRecipient(r, SecretKeyKind.Recovery, c.Name),
                    { Kind: RecipientKind.RemovedRecovery } c => new SecretRecipient(r, SecretKeyKind.RemovedRecovery, c.Name),
                    { Kind: RecipientKind.RecoveryOfOtherEnvironment } c => new SecretRecipient(r, SecretKeyKind.Unknown, $"{c.Name} ({c.EnvironmentName})"),
                    _ => new SecretRecipient(r, SecretKeyKind.Unknown, null),
                })
                .ToList();
            var read = ReadValues(file.Path, file.Content);
            var last = await inspector.HistoryAsync(loaded.Repository, at, path.Value, 1, cancellationToken);
            files.Add(new StackSecretFile(
                path,
                SopsFile.FormatName(file.Path),
                fileRecipients,
                known.Any(k => k.Serves(loaded.Stack) && fileRecipients.Any(r => r.Recipient == k.Recipient)),
                read.IsPartial,
                read.Selectors,
                read.MacOnlyEncrypted,
                last.FirstOrDefault()));
        }

        var canReveal = loaded.CanDeploy && loaded.Actor.Scope.CanDecryptSecrets;
        var unavailable = EditUnavailable(loaded);
        return new StackSecretList(at, head, loaded.Stack.DeployedCommit, files, canReveal, loaded.CanDeploy && unavailable is null, unavailable);
    }

    /// <summary>The commits on the stack's branch that changed the file, newest first.</summary>
    public async Task<IReadOnlyList<FileCommit>> HistoryAsync(StackId stackId, StackFilePath path, int limit, CancellationToken cancellationToken)
    {
        var loaded = await LoadAsync(stackId, cancellationToken);
        EnsureInStack(loaded.Stack, path);
        var head = await FetchAsync(loaded, cancellationToken);
        return await inspector.HistoryAsync(loaded.Repository, head, path.Value, Math.Clamp(limit, 1, MaxHistory), cancellationToken);
    }

    /// <summary>Decrypts one of the stack's SOPS files at a commit of its branch (ADR-0020, item 2).</summary>
    /// <param name="commit">Null for the branch head.</param>
    /// <param name="ignoreMac">Decrypt a file whose MAC does not match, for recovering it (ADR-0020, item 3a).</param>
    /// <exception cref="AccessDeniedException">The user may not deploy the stack, or the token may not decrypt secrets.</exception>
    /// <exception cref="IdentityConfirmationRequiredException">A session without a fresh confirmation.</exception>
    /// <exception cref="SopsDecryptionException">No key of the stack's deployments is a recipient, the MAC does not match, or sops failed.</exception>
    public Task<RevealedSecret> RevealAsync(
        StackId stackId, StackFilePath path, CommitSha? commit, bool ignoreMac, string? confirmation, CancellationToken cancellationToken)
    {
        var draft = new AuditDraft(ignoreMac ? AuditAction.SecretRevealedUnverified : AuditAction.SecretRevealed) { Details = path.Value };
        return audit.RunAsync(draft, async () =>
        {
            var loaded = await LoadAsync(stackId, cancellationToken);
            draft.Target = Target(loaded.Stack);
            EnsureInStack(loaded.Stack, path);
            if (!loaded.CanDeploy)
            {
                throw new AccessDeniedException($"Secrets of stack '{loaded.Stack.Name}' are revealed by those who may deploy it.");
            }

            if (!loaded.Actor.Scope.CanDecryptSecrets)
            {
                throw new AccessDeniedException(
                    "This API token may not decrypt secrets. Create one with the right to decrypt secrets or use the panel.");
            }

            if (currentActor.ApiTokenId is null)
            {
                confirmations.Require(confirmation, loaded.Actor.Id);
            }

            var head = await FetchAsync(loaded, cancellationToken);
            var at = commit ?? head;
            await EnsureOnBranchAsync(loaded, head, at, cancellationToken);
            draft.Details = $"{path} at {at.Short}";
            var content = await ReadSecretAsync(loaded, at, path, cancellationToken);
            byte[] plain;
            try
            {
                plain = await decryptor.DecryptAsync(path, content, await IdentitiesAsync(loaded.Stack, cancellationToken), cancellationToken, ignoreMac);
            }
            catch (SopsDecryptionException ex) when (ex.MacMismatch)
            {
                var last = (await inspector.HistoryAsync(loaded.Repository, at, path.Value, 1, cancellationToken)).FirstOrDefault();
                throw new SopsDecryptionException(
                    $"'{path}' was changed outside sops: its MAC does not match" +
                    (last is null ? "" : $" since commit {last.Commit.Short} by {last.AuthorName} ({last.Subject})") +
                    ". Reveal it unverified to see and fix it.",
                    macMismatch: true);
            }

            var read = ReadValues(path, content);
            LogRevealed(loaded.Actor.UserName, path.Value, at.Short, ignoreMac);
            return new RevealedSecret(path, at, plain, values.Locate(path, plain, read.Encrypted), ignoreMac);
        }, cancellationToken);
    }

    /// <summary>
    /// Encrypts the new plain text for the head's .sops.yaml, commits it on the branch head for the editor, pushes it
    /// and deploys exactly that commit (ADR-0020, item 3); with <see cref="SecretEditRequest.DryRun"/>, only says what
    /// the commit would change.
    /// </summary>
    /// <exception cref="DomainConflictException">The file changed since the editor opened it, values would be plain text in git without <see cref="SecretEditRequest.AllowPlainValues"/>, the file fails its MAC without <see cref="SecretEditRequest.IgnoreMac"/>, or the stack is a system stack or held after a rollback.</exception>
    /// <exception cref="AgentOfflineException">The stack's agent is offline; nothing is committed (invariant 7).</exception>
    public Task<SecretEditResult> EditAsync(StackId stackId, SecretEditRequest request, CancellationToken cancellationToken)
    {
        var draft = new AuditDraft(AuditAction.SecretEdited) { Details = request.Path.Value };
        return audit.RunAsync(draft, async () =>
        {
            var loaded = await LoadAsync(stackId, cancellationToken);
            draft.Target = Target(loaded.Stack);
            EnsureInStack(loaded.Stack, request.Path);
            if (!loaded.CanDeploy)
            {
                throw new AccessDeniedException($"Secrets of stack '{loaded.Stack.Name}' are edited by those who may deploy it.");
            }

            if (currentActor.ApiTokenId is not null)
            {
                throw new AccessDeniedException("API tokens cannot edit secrets in the aggregator; use the forest git filter, or the panel.");
            }

            confirmations.Require(request.Confirmation, loaded.Actor.Id);
            if (EditUnavailable(loaded) is { } unavailable)
            {
                throw loaded.Stack.IsSystem || loaded.Stack.HeldCommit is not null
                    ? new DomainConflictException(unavailable)
                    : new DomainValidationException(unavailable);
            }

            if (request.Content.Length > SopsSecretsService.MaxContentBytes)
            {
                throw new DomainValidationException($"A secrets file must be at most {SopsSecretsService.MaxContentBytes / 1024} KiB.");
            }

            if (SopsFile.IsEncrypted(request.Path, request.Content))
            {
                throw new DomainValidationException("The new content is already a sops file; send the plain text.");
            }

            if (!request.DryRun && !agents.IsOnline(loaded.Stack.EnvironmentId))
            {
                throw new AgentOfflineException(loaded.Stack.EnvironmentId);
            }

            using var _ = await locks.EnterAsync(loaded.Stack.Id, cancellationToken);
            var result = await EditAsync(loaded, request, cancellationToken);
            draft.Details = result.Commit is { } sha
                ? $"{request.Path} in {sha.Short}; recipients {Describe(result.RecipientsBefore)} → {Describe(result.RecipientsAfter)}"
                : $"{request.Path} (dry run)";
            return result;
        }, cancellationToken);
    }

    private async Task<SecretEditResult> EditAsync(LoadedStack loaded, SecretEditRequest request, CancellationToken cancellationToken)
    {
        var stack = loaded.Stack;
        var head = await FetchAsync(loaded, cancellationToken);
        var (key, privateKey) = request.DryRun ? default : await signingKeys.GetActiveAsync(cancellationToken);
        for (var attempt = 1; ; attempt++)
        {
            var edit = await PrepareAsync(loaded, request, head, cancellationToken);
            var preview = new SecretEditResult(
                false, null, null, edit.RecipientsBefore, edit.RecipientsAfter, edit.BecomingPlain, edit.NewPlain, edit.EncryptedValues);
            if (request.DryRun)
            {
                return preview;
            }

            if ((edit.BecomingPlain.Count > 0 || edit.NewPlain.Count > 0) && !request.AllowPlainValues)
            {
                var plain = edit.BecomingPlain.Concat(edit.NewPlain).Distinct(StringComparer.Ordinal);
                throw new DomainConflictException(
                    $"These values would be stored in plain text in git: {string.Join(", ", plain)}. " +
                    "Rename them to match the .sops.yaml rule, or confirm that they are no secret.");
            }

            var recordId = SecretEditRecordId.New();
            var subject = string.IsNullOrWhiteSpace(request.Message) ? $"secrets: edit {request.Path}" : request.Message.Trim();
            if (subject.Length > MaxMessageLength)
            {
                throw new DomainValidationException($"The commit message must be at most {MaxMessageLength} characters.");
            }

            var actor = loaded.Actor;
            var commit = await writer.CreateCommitAsync(
                loaded.Repository,
                new GitFileCommit(
                    head, request.Path.Value, edit.Ciphertext, $"{subject}\n\nForest-Secret-Edit: {recordId}\n",
                    actor.UserName, AuthorEmail(actor.Id), time.GetUtcNow(), commitOptions.AuthorName, commitOptions.AuthorEmail),
                data => signer.SignAsync(privateKey!, data, cancellationToken),
                cancellationToken);

            // Saved before the push: the git server's webhook may deploy the commit before the push call even returns.
            var record = SecretEditRecord.Create(
                recordId, stack.Id, commit, head, request.Path, GitObjects.BlobSha(edit.Ciphertext), actor.Id, actor.UserName,
                edit.RecipientsBefore, edit.RecipientsAfter, time.GetUtcNow());
            records.Add(record);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            try
            {
                await writer.PushAsync(loaded.Repository, GitAccessResolver.ForPush(loaded.Connection, protector), commit, stack.Branch, cancellationToken);
            }
            catch (GitPushRejectedException ex) when (attempt < MaxPushAttempts)
            {
                // Someone pushed in between: the edit is made again on their commit if they left this file alone.
                LogRetrying(stack.Name.Value, ex.Message);
                head = await FetchAsync(loaded, cancellationToken);
                continue;
            }
            catch (GitPushRejectedException ex)
            {
                throw new DomainConflictException($"The git server refused the commit {MaxPushAttempts} times: {ex.Message}");
            }

            LogEdited(actor.UserName, request.Path.Value, commit.Short, key!.Fingerprint);
            var deployment = await QueueAsync(stack, commit, record, cancellationToken);
            return preview with { Committed = true, Commit = commit, DeploymentId = deployment?.Id, DeploymentNumber = deployment?.Number };
        }
    }

    /// <summary>
    /// Checks the edit against the head and encrypts it: the file is as the editor saw it, the head is endorsed, the old
    /// file decrypts for this stack (and passes its MAC unless the editor saw it unverified), and the new one would
    /// deploy.
    /// </summary>
    private async Task<PreparedEdit> PrepareAsync(LoadedStack loaded, SecretEditRequest request, CommitSha head, CancellationToken cancellationToken)
    {
        var (stack, path) = (loaded.Stack, request.Path);
        byte[]? before;
        try
        {
            if (!await inspector.DescendsFromAsync(loaded.Repository, head, request.BaseCommit, cancellationToken))
            {
                throw new DomainConflictException($"Commit {request.BaseCommit.Short} is not on {stack.Branch}; open the file again.");
            }

            before = await inspector.ReadFileAsync(loaded.Repository, request.BaseCommit, path.Value, SopsSecretsService.MaxContentBytes, cancellationToken);
        }
        catch (DeploymentFailedException ex)
        {
            throw new DomainConflictException($"The file cannot be read at {request.BaseCommit.Short}: {ex.Message}");
        }

        var current = await inspector.ReadFileAsync(loaded.Repository, head, path.Value, SopsSecretsService.MaxContentBytes, cancellationToken);
        if (current is null || before is null || !current.AsSpan().SequenceEqual(before))
        {
            throw new DomainConflictException(
                current is null
                    ? $"'{path}' no longer exists at the head {head.Short} of {stack.Branch}."
                    : $"'{path}' changed since you opened it; the head of {stack.Branch} is now {head.Short}. Open it again.");
        }

        if (!SopsFile.IsEncrypted(path, current))
        {
            throw new DomainConflictException($"'{path}' is not a sops file at {head.Short}.");
        }

        if (await endorsements.CheckHeadAsync(loaded.Repository, loaded.Environment, stack, head, cancellationToken) is { } problem)
        {
            throw new DomainConflictException($"{problem}; the edit is not made on it.");
        }

        try
        {
            await decryptor.DecryptAsync(path, current, await IdentitiesAsync(stack, cancellationToken), cancellationToken, request.IgnoreMac);
        }
        catch (SopsDecryptionException ex) when (ex.MacMismatch)
        {
            throw new DomainConflictException(
                $"'{path}' in git fails its integrity check (it was changed outside sops). Reveal it unverified, check it, and save it again.");
        }

        var config = await inspector.ReadFileAsync(loaded.Repository, head, SopsConfigPath, SopsSecretsService.MaxConfigBytes, cancellationToken)
            ?? throw new SopsConfigException($"The repository has no {SopsConfigPath} at its root at {head.Short}.");
        var rule = configs.RuleFor(new UTF8Encoding(false, throwOnInvalidBytes: false).GetString(config), path);
        var ruleKeys = await keys.FindByRecipientsAsync(rule.AgeRecipients, cancellationToken);
        if (!ruleKeys.Any(k => k.Serves(stack)))
        {
            throw new SopsEncryptionException(
                $"the {SopsConfigPath} rule for '{path}' encrypts for no key of environment '{loaded.Environment.Name}' or of this stack, " +
                "so the file would not deploy; fix the rule first.");
        }

        var ciphertext = await encryptor.EncryptAsync(path, request.Content, rule, cancellationToken);
        var old = ReadValues(path, current);
        var next = ReadValues(path, ciphertext);
        var nextPaths = next.Paths.ToHashSet(StringComparer.Ordinal);
        var oldPaths = old.Paths.ToHashSet(StringComparer.Ordinal);
        return new PreparedEdit(
            ciphertext,
            SopsFile.AgeRecipients(current).Order(StringComparer.Ordinal).ToList(),
            SopsFile.AgeRecipients(ciphertext).Order(StringComparer.Ordinal).ToList(),
            old.Encrypted.Where(p => nextPaths.Contains(p) && !next.Encrypted.Contains(p)).Order(StringComparer.Ordinal).ToList(),
            next.Paths.Where(p => !oldPaths.Contains(p) && !next.Encrypted.Contains(p)).ToList(),
            values.Locate(path, request.Content, next.Encrypted));
    }

    /// <summary>Deploys the edit commit as the image update service deploys its commits.</summary>
    private async Task<Deployment?> QueueAsync(Stack stack, CommitSha commit, SecretEditRecord record, CancellationToken cancellationToken)
    {
        using var _ = await gate.EnterAsync(cancellationToken);
        switch (await deployments.FindUnfinishedAsync(stack.Id, cancellationToken))
        {
            case { Status: DeploymentStatus.Queued, IsPinned: false }:
            case { } running when running.Commit == commit:
                return null;
            case not null:
                gate.MarkPending(stack.Id, ImagePullPolicy.Missing);
                return null;
        }

        var deployment = Deployment.QueueFromSecretEdit(stack.Id, commit, record.Id, record.EditedBy, record.EditedByName, time.GetUtcNow());
        deployments.Add(deployment);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        queue.Enqueue(deployment.Id);
        return deployment;
    }

    private string? EditUnavailable(LoadedStack loaded)
    {
        if (loaded.Stack.IsSystem)
        {
            return $"System stack '{loaded.Stack.Name}' is changed through its own repository, not here.";
        }

        if (currentActor.ApiTokenId is not null)
        {
            return "Secrets are edited from a panel session, not with an API token.";
        }

        if (loaded.Stack.HeldCommit is { } held)
        {
            // An edit commits on the branch head and deploys it, which would undo the rollback.
            return $"Stack '{loaded.Stack.Name}' is held at commit {held.Short} after a rollback; " +
                "deploy its branch by hand or release the hold before editing its secrets.";
        }

        return loaded.Connection is { HasPushCredential: true }
            ? null
            : loaded.Connection is null
                ? $"Repository '{loaded.Repository.Name}' is public; editing secrets needs a git connection with a push token."
                : $"Connection '{loaded.Connection.Name}' has no push token; an administrator sets one before secrets can be edited here.";
    }

    /// <summary>The private keys a deployment of the stack decrypts with: the environment's and the stack's own (ADR-0012).</summary>
    private async Task<IReadOnlyList<string>> IdentitiesAsync(Stack stack, CancellationToken cancellationToken)
    {
        var serving = (await keys.ListByEnvironmentAsync(stack.EnvironmentId, cancellationToken)).Where(k => k.Serves(stack)).ToList();
        if (serving.Count == 0)
        {
            throw new SopsDecryptionException("the stack's environment has no age key; an administrator creates one first.");
        }

        return serving.Select(k =>
        {
            try
            {
                return protector.Unprotect(SecretPurpose.AgeIdentity, k.ProtectedIdentity);
            }
            catch (SecretUnreadableException)
            {
                throw new SopsDecryptionException(
                    $"the private part of age key {k.Recipient} cannot be decrypted (the aggregator's key ring was lost or changed).");
            }
        }).ToList();
    }

    private async Task<byte[]> ReadSecretAsync(LoadedStack loaded, CommitSha commit, StackFilePath path, CancellationToken cancellationToken)
    {
        var content = await inspector.ReadFileAsync(loaded.Repository, commit, path.Value, SopsSecretsService.MaxContentBytes, cancellationToken)
            ?? throw new NotFoundException("Secret file", path.Value);
        return SopsFile.IsEncrypted(path, content)
            ? content
            : throw new DomainValidationException($"'{path}' is not a sops file at {commit.Short}.");
    }

    private SopsValues ReadValues(StackFilePath path, byte[] ciphertext)
    {
        try
        {
            return values.Read(path, ciphertext);
        }
        catch (SopsDecryptionException)
        {
            return SopsValues.None;
        }
    }

    private async Task<CommitSha> FetchAsync(LoadedStack loaded, CancellationToken cancellationToken)
    {
        try
        {
            return await git.FetchAsync(loaded.Repository, GitAccessResolver.ForFetch(loaded.Connection, protector), loaded.Stack.Branch, cancellationToken);
        }
        catch (DeploymentFailedException ex)
        {
            throw new DomainConflictException(ex.Message);
        }
    }

    private async Task EnsureOnBranchAsync(LoadedStack loaded, CommitSha head, CommitSha commit, CancellationToken cancellationToken)
    {
        bool onBranch;
        try
        {
            onBranch = commit == head || await inspector.DescendsFromAsync(loaded.Repository, head, commit, cancellationToken);
        }
        catch (DeploymentFailedException)
        {
            onBranch = false;
        }

        if (!onBranch)
        {
            throw new NotFoundException("Commit", commit.Value);
        }
    }

    private static void EnsureInStack(Stack stack, StackFilePath path)
    {
        var directory = stack.ComposePath.Directory;
        if (directory.Length > 0 && !path.Value.StartsWith(directory + "/", StringComparison.Ordinal))
        {
            throw new DomainValidationException($"'{path}' is not in the directory of stack '{stack.Name}' ({directory}/).");
        }
    }

    private static StackFilePath InRepository(Stack stack, StackFilePath path)
    {
        var directory = stack.ComposePath.Directory;
        return directory.Length == 0 ? path : StackFilePath.Parse($"{directory}/{path.Value}");
    }

    /// <summary>A git author email for a user, who has none of their own: their id at the aggregator's author domain.</summary>
    private string AuthorEmail(UserId userId)
    {
        var at = commitOptions.AuthorEmail.LastIndexOf('@');
        return $"{userId}@{(at >= 0 ? commitOptions.AuthorEmail[(at + 1)..] : "localhost")}";
    }

    private static string Describe(IReadOnlyList<string> recipients) =>
        recipients.Count == 0 ? "none" : string.Join(", ", recipients.Select(r => r.Length > 12 ? r[..12] + "…" : r));

    private static StackAuditTarget Target(Stack stack) => new(stack.Id, stack.Name.Value, stack.EnvironmentId);

    private async Task<LoadedStack> LoadAsync(StackId stackId, CancellationToken cancellationToken)
    {
        var actor = await currentActor.GetAsync(cancellationToken);
        var stack = await stacks.FindAsync(stackId, cancellationToken);
        var environment = stack is null ? null : await environments.FindAsync(stack.EnvironmentId, cancellationToken);
        var assignments = await roleAssignments.ListForUserAsync(actor.Id, cancellationToken);
        if (stack is null || environment is null || !AccessPolicy.CanSee(actor, environment, stack, assignments))
        {
            throw new NotFoundException("Stack", stackId);
        }

        var repository = await repositories.GetAsync(stack.RepositoryId, cancellationToken);
        var connection = repository.ConnectionId is { } id ? await connections.FindAsync(id, cancellationToken) : null;
        return new LoadedStack(
            actor, stack, environment, repository, connection,
            AccessPolicy.CanPerform(actor, environment, stack, assignments, Permission.Deploy));
    }

    private sealed record LoadedStack(
        Actor Actor, Stack Stack, DockerEnvironment Environment, GitRepository Repository, GitConnection? Connection, bool CanDeploy);

    private sealed record PreparedEdit(
        byte[] Ciphertext,
        IReadOnlyList<string> RecipientsBefore,
        IReadOnlyList<string> RecipientsAfter,
        IReadOnlyList<string> BecomingPlain,
        IReadOnlyList<string> NewPlain,
        IReadOnlyList<SopsValueRange> EncryptedValues);

    // Also in the audit log. Never the content.
    [LoggerMessage(Level = LogLevel.Information, Message = "{User} revealed {Path} at {Commit} (MAC ignored: {IgnoreMac})")]
    private partial void LogRevealed(string user, string path, string commit, bool ignoreMac);

    [LoggerMessage(Level = LogLevel.Information, Message = "{User} edited {Path} in commit {Commit}, signed with the aggregator's key {Fingerprint}")]
    private partial void LogEdited(string user, string path, string commit, string fingerprint);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stack {Stack}: the secret edit commit was refused, trying again on the new head: {Reason}")]
    private partial void LogRetrying(string stack, string reason);
}

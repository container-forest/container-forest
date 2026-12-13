using System.Text;
using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Audit;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.Images;
using ContainerForest.Aggregator.Application.Repositories;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Application.Settings;
using ContainerForest.Aggregator.Application.Webhooks;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Audit;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Deployments;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.Repositories;
using ContainerForest.Aggregator.Domain.Stacks;
using Microsoft.Extensions.Logging;

namespace ContainerForest.Aggregator.Application.Stacks;

/// <summary>A file to change, create or delete.</summary>
/// <param name="Path">Relative to the stack's directory.</param>
/// <param name="Content">The new content; null deletes the file.</param>
public sealed record FileEdit(string Path, string? Content)
{
    public override string ToString() => $"{nameof(FileEdit)} {{ Path = {Path}, Delete = {Content is null} }}";
}

/// <param name="BaseCommit">The commit the editor opened the files at.</param>
/// <param name="DryRun">Only check the edit and say what it would change; nothing is committed.</param>
public sealed record FileEditRequest(
    CommitSha BaseCommit,
    IReadOnlyList<FileEdit> Files,
    string? Message,
    bool DryRun,
    string? Confirmation)
{
    public override string ToString() => $"{nameof(FileEditRequest)} {{ BaseCommit = {BaseCommit}, Files = {Files.Count}, DryRun = {DryRun} }}";
}

/// <param name="Committed">False for a dry run.</param>
/// <param name="Head">The head the edit was checked against, or committed on.</param>
/// <param name="DeploymentId">The deployment queued for the commit; null when a running or queued one deploys it.</param>
/// <param name="Files">What the edit changes, between the head and the edited tree.</param>
/// <param name="EffectsPartial">The edited compose file has include or extends: the effects may be incomplete.</param>
public sealed record FileEditResult(
    bool Committed,
    CommitSha Head,
    CommitSha? Commit,
    DeploymentId? DeploymentId,
    int? DeploymentNumber,
    IReadOnlyList<StackFileChange> Files,
    IReadOnlyList<StackChangeEffect> Effects,
    IReadOnlyList<string> NewVolumes,
    bool EffectsPartial);

/// <summary>
/// Edits a stack's plain files from the panel (ADR-0028): the aggregator commits changes, new files and deletions in
/// the stack's directory as one commit with a <see cref="FileEditRecord"/>, pushes it with the connection's push token
/// and deploys it like an image update. For those who may deploy the stack, from a panel session; on a stack that
/// requires signed commits, with a fresh identity confirmation.
/// </summary>
public sealed partial class StackFileEditService(
    CurrentActor currentActor,
    IdentityConfirmations confirmations,
    IEnvironmentRepository environments,
    IStackRepository stacks,
    IRoleAssignmentRepository roleAssignments,
    IGitRepositoryRepository repositories,
    IGitConnectionRepository connections,
    IFileEditRecordRepository records,
    IGitSource git,
    ICommitInspector inspector,
    IGitWriter writer,
    ICommitSigner signer,
    AggregatorSigningKeyService signingKeys,
    CommitEndorsementService endorsements,
    IComposeOutliner outliner,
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
    ILogger<StackFileEditService> logger)
{
    public const int MaxFileBytes = StackFilesService.MaxTextBytes;

    public const int MaxFiles = FileEditRecord.MaxFiles;

    public const int MaxMessageLength = StackSecretsService.MaxMessageLength;

    public const int MaxPushAttempts = ImageUpdateService.MaxPushAttempts;

    /// <summary>Why nobody can edit the stack's files here now; null when those who may deploy it can.</summary>
    public static string? Unavailable(Stack stack, GitRepository repository, GitConnection? connection, bool apiToken)
    {
        if (stack.IsSystem)
        {
            return $"System stack '{stack.Name}' is changed through its own repository, not here.";
        }

        if (apiToken)
        {
            return "Files are edited from a panel session, not with an API token; the CLI has a clone.";
        }

        if (stack.HeldCommit is { } held)
        {
            // An edit commits on the branch head and deploys it, which would undo the rollback.
            return $"Stack '{stack.Name}' is held at commit {held.Short} after a rollback; " +
                "deploy its branch by hand or release the hold before editing its files.";
        }

        return connection is { HasPushCredential: true }
            ? null
            : connection is null
                ? $"Repository '{repository.Name}' is public; editing files needs a git connection with a push token."
                : $"Connection '{connection.Name}' has no push token; an administrator sets one before files can be edited here.";
    }

    /// <summary>Checks the edit against the branch head and, unless a dry run, commits, pushes and deploys it.</summary>
    /// <exception cref="NotFoundException">No such stack visible to the user.</exception>
    /// <exception cref="AccessDeniedException">The user may not deploy the stack, or acts with an API token.</exception>
    /// <exception cref="DomainValidationException">A path or content is not allowed (ADR-0028, item 1), or the compose file would not be a YAML mapping.</exception>
    /// <exception cref="DomainConflictException">A file changed since the editor opened it, the head is not endorsed, or the stack is a system stack or held.</exception>
    /// <exception cref="AgentOfflineException">The stack's agent is offline; nothing is committed (invariant 7).</exception>
    public Task<FileEditResult> EditAsync(StackId stackId, FileEditRequest request, CancellationToken cancellationToken)
    {
        var draft = new AuditDraft(AuditAction.StackFilesEdited) { Details = Describe(request.Files.Select(f => f.Path).ToList()) };
        return audit.RunAsync(draft, async () =>
        {
            var loaded = await LoadAsync(stackId, cancellationToken);
            draft.Target = new StackAuditTarget(loaded.Stack.Id, loaded.Stack.Name.Value, loaded.Stack.EnvironmentId);
            if (!loaded.CanDeploy)
            {
                throw new AccessDeniedException($"Files of stack '{loaded.Stack.Name}' are edited by those who may deploy it.");
            }

            if (currentActor.ApiTokenId is not null)
            {
                throw new AccessDeniedException("API tokens cannot edit files in the aggregator; push with git, or use the panel.");
            }

            if (Unavailable(loaded.Stack, loaded.Repository, loaded.Connection, false) is { } unavailable)
            {
                throw loaded.Stack.IsSystem || loaded.Stack.HeldCommit is not null
                    ? new DomainConflictException(unavailable)
                    : new DomainValidationException(unavailable);
            }

            var edits = Validate(loaded.Stack, request);
            if (!request.DryRun)
            {
                if (loaded.Stack.RequireSignedCommits)
                {
                    confirmations.Require(request.Confirmation, loaded.Actor.Id);
                }

                if (!agents.IsOnline(loaded.Stack.EnvironmentId))
                {
                    throw new AgentOfflineException(loaded.Stack.EnvironmentId);
                }
            }

            using var _ = await locks.EnterAsync(loaded.Stack.Id, cancellationToken);
            var result = await EditAsync(loaded, request, edits, cancellationToken);
            var paths = Describe(result.Files.Select(f => f.Path).ToList());
            draft.Details = result.Commit is { } sha ? $"{paths} in {sha.Short}" : $"{paths} (dry run)";
            return result;
        }, cancellationToken);
    }

    private async Task<FileEditResult> EditAsync(
        LoadedStack loaded, FileEditRequest request, IReadOnlyList<ParsedEdit> edits, CancellationToken cancellationToken)
    {
        var stack = loaded.Stack;
        var head = await FetchAsync(loaded, cancellationToken);
        var (key, privateKey) = request.DryRun ? default : await signingKeys.GetActiveAsync(cancellationToken);
        for (var attempt = 1; ; attempt++)
        {
            var prepared = await PrepareAsync(loaded, request, edits, head, cancellationToken);
            var preview = new FileEditResult(
                false, head, null, null, null, prepared.Changes, prepared.Effects, prepared.NewVolumes, prepared.EffectsPartial);
            if (request.DryRun)
            {
                return preview;
            }

            var recordId = FileEditRecordId.New();
            var subject = string.IsNullOrWhiteSpace(request.Message)
                ? prepared.Changes.Count == 1 ? $"files: edit {prepared.Changes[0].Path}" : $"files: edit {prepared.Changes.Count} files"
                : request.Message.Trim();
            var actor = loaded.Actor;
            var commit = await writer.CreateCommitAsync(
                loaded.Repository,
                GitFileCommit.Of(
                    head,
                    prepared.Writes,
                    $"{subject}\n\nForest-File-Edit: {recordId}\n",
                    actor.UserName,
                    AuthorEmail(actor.Id),
                    time.GetUtcNow(),
                    commitOptions.AuthorName,
                    commitOptions.AuthorEmail),
                data => signer.SignAsync(privateKey!, data, cancellationToken),
                cancellationToken);

            // Saved before the push: the git server's webhook may deploy the commit before the push call even returns.
            var record = FileEditRecord.Create(
                recordId, stack.Id, commit, head,
                prepared.Writes.Select(w => new EditedFile(w.Path, w.Content is null ? null : GitObjects.BlobSha(w.Content))).ToList(),
                actor.Id, actor.UserName, time.GetUtcNow());
            records.Add(record);
            await unitOfWork.SaveChangesAsync(cancellationToken);

            try
            {
                await writer.PushAsync(loaded.Repository, GitAccessResolver.ForPush(loaded.Connection, protector), commit, stack.Branch, cancellationToken);
            }
            catch (GitPushRejectedException ex) when (attempt < MaxPushAttempts)
            {
                // Someone pushed in between: the edit is made again on their commit if they left these files alone.
                LogRetrying(stack.Name.Value, ex.Message);
                head = await FetchAsync(loaded, cancellationToken);
                continue;
            }
            catch (GitPushRejectedException ex)
            {
                throw new DomainConflictException($"The git server refused the commit {MaxPushAttempts} times: {ex.Message}");
            }

            LogEdited(actor.UserName, stack.Name.Value, prepared.Writes.Count, commit.Short, key!.Fingerprint);
            var deployment = await QueueAsync(stack, commit, record, cancellationToken);
            return preview with
            {
                Committed = true,
                Commit = commit,
                DeploymentId = deployment?.Id,
                DeploymentNumber = deployment?.Number,
            };
        }
    }

    /// <summary>The request's own rules, before git is read: paths, sizes, text, the message.</summary>
    private static List<ParsedEdit> Validate(Stack stack, FileEditRequest request)
    {
        if (request.Files.Count == 0)
        {
            throw new DomainValidationException("The edit changes no files.");
        }

        if (request.Files.Count > MaxFiles)
        {
            throw new DomainValidationException($"An edit changes at most {MaxFiles} files.");
        }

        if (request.Message is { Length: > MaxMessageLength })
        {
            throw new DomainValidationException($"The commit message must be at most {MaxMessageLength} characters.");
        }

        var edits = new List<ParsedEdit>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in request.Files)
        {
            if (!StackFilePath.TryParse(file.Path, out var path))
            {
                throw new DomainValidationException($"'{file.Path}' is not a relative path inside the stack's directory.");
            }

            if (!seen.Add(path.Value))
            {
                throw new DomainValidationException($"'{path}' is in the edit twice.");
            }

            if (path.FileName is GitAttributes.FileName or StackSecretsService.SopsConfigPath)
            {
                throw new DomainValidationException($"'{path}' decides what is encrypted; change it with git.");
            }

            byte[]? content = null;
            if (file.Content is { } text)
            {
                content = new UTF8Encoding(false).GetBytes(text);
                if (content.Length > MaxFileBytes)
                {
                    throw new DomainValidationException($"'{path}' must be at most {MaxFileBytes / 1024} KiB.");
                }

                if (!StackFilesService.IsText(content))
                {
                    throw new DomainValidationException($"'{path}' must be text without NUL characters.");
                }

                if (SopsFile.IsEncrypted(path, content))
                {
                    throw new DomainValidationException($"'{path}' would be a sops file; edit secrets through the secret editor.");
                }
            }

            edits.Add(new ParsedEdit(path.Value, StackFilesService.RepositoryPath(stack, path.Value), content));
        }

        if (edits.FirstOrDefault(e => e.Path == stack.ComposePath.FileName && e.Content is null) is { } compose)
        {
            throw new DomainValidationException($"'{compose.Path}' is the stack's compose file; it cannot be deleted.");
        }

        return edits;
    }

    /// <summary>
    /// Checks the edit against the head: every edited file is as the editor saw it, may be edited here, and the edited
    /// compose file is still a YAML mapping; the head is endorsed. Returns the writes and what they change.
    /// </summary>
    private async Task<PreparedEdit> PrepareAsync(
        LoadedStack loaded, FileEditRequest request, IReadOnlyList<ParsedEdit> edits, CommitSha head, CancellationToken cancellationToken)
    {
        var stack = loaded.Stack;
        GitSnapshot before;
        GitSnapshot current;
        try
        {
            if (request.BaseCommit != head && !await inspector.DescendsFromAsync(loaded.Repository, head, request.BaseCommit, cancellationToken))
            {
                throw new DomainConflictException($"Commit {request.BaseCommit.Short} is not on {stack.Branch}; open the files again.");
            }

            current = await git.ReadAsync(loaded.Repository, head, stack.ComposePath.Directory, deploymentOptions.MaxBundleBytes, cancellationToken);
            before = request.BaseCommit == head
                ? current
                : await git.ReadAsync(loaded.Repository, request.BaseCommit, stack.ComposePath.Directory, deploymentOptions.MaxBundleBytes, cancellationToken);
        }
        catch (DeploymentFailedException ex)
        {
            throw new DomainConflictException($"The stack's directory cannot be read: {ex.Message}");
        }

        var old = StackFilesService.Entries(stack, current);
        var opened = StackFilesService.Entries(stack, before);
        var moved = edits
            .Where(e => !SameContent(opened.GetValueOrDefault(e.Path), old.GetValueOrDefault(e.Path))
                || before.SkippedPaths.Contains(e.Path) != current.SkippedPaths.Contains(e.Path))
            .Select(e => e.Path)
            .ToList();
        if (moved.Count > 0)
        {
            throw new DomainConflictException(
                $"{string.Join(", ", moved.Select(p => $"'{p}'"))} changed since you opened them; the head of {stack.Branch} is now {head.Short}. " +
                "Open them again.");
        }

        var attributes = new GitAttributes((current.OuterAttributes ?? [])
            .Concat(current.Files
                .Where(f => f.Path.FileName == GitAttributes.FileName)
                .Select(f => new GitAttributesFile(Join(stack.ComposePath.Directory, f.Path.Directory), StackFilesService.Decode(f.Content)))));
        var next = new Dictionary<string, StackFilesService.LoadedFile>(old, StringComparer.Ordinal);
        var writes = new List<GitFileChange>();
        var changes = new List<StackFileChange>();
        foreach (var edit in edits)
        {
            var was = old.GetValueOrDefault(edit.Path);
            if (current.SkippedPaths.Contains(edit.Path))
            {
                throw new DomainValidationException($"'{edit.Path}' is a link or a submodule; change it with git.");
            }

            if (was is { Entry.Kind: StackFileKind.Encrypted })
            {
                throw new DomainValidationException($"'{edit.Path}' is a sops file; edit it through the secret editor.");
            }

            if (was is { Entry.Kind: StackFileKind.Unencrypted } || attributes.IsFiltered(edit.RepositoryPath))
            {
                throw new DomainValidationException($"The forest git filter encrypts '{edit.Path}'; it is edited with git, not here.");
            }

            if (was is { Entry.Kind: StackFileKind.Binary or StackFileKind.TooLarge })
            {
                throw new DomainValidationException($"'{edit.Path}' is not a text file the editor shows; change it with git.");
            }

            if (edit.Content is null)
            {
                if (was is null)
                {
                    throw new DomainConflictException($"'{edit.Path}' does not exist at the head {head.Short}.");
                }

                next.Remove(edit.Path);
                writes.Add(new GitFileChange(edit.RepositoryPath, null));
                changes.Add(new StackFileChange(
                    edit.Path, edit.RepositoryPath, StackFileChangeKind.Removed, StackFileKind.Text, StackFilesService.Decode(was.Content), null));
                continue;
            }

            if (was is not null && was.Content.AsSpan().SequenceEqual(edit.Content))
            {
                continue;
            }

            next[edit.Path] = new StackFilesService.LoadedFile(
                new StackFileEntry(edit.Path, edit.RepositoryPath, edit.Content.Length, StackFileKind.Text, was?.Entry.IsExecutable ?? false),
                edit.Content);
            writes.Add(new GitFileChange(edit.RepositoryPath, edit.Content, MayCreate: was is null));
            changes.Add(new StackFileChange(
                edit.Path,
                edit.RepositoryPath,
                was is null ? StackFileChangeKind.Added : StackFileChangeKind.Modified,
                StackFileKind.Text,
                was is null ? null : StackFilesService.Decode(was.Content),
                StackFilesService.Decode(edit.Content)));
        }

        if (writes.Count == 0)
        {
            throw new DomainValidationException("The edit changes nothing at the head.");
        }

        CheckTree(next.Keys.Concat(current.SkippedPaths).ToHashSet(StringComparer.Ordinal), changes);
        var composeName = stack.ComposePath.FileName;
        if (changes.Any(c => c.Path == composeName) && outliner.Outline(StackFilesService.Decode(next[composeName].Content)) is null)
        {
            throw new DomainValidationException($"'{composeName}' would not be a YAML mapping; compose could not read it.");
        }

        if (await endorsements.CheckHeadAsync(loaded.Repository, loaded.Environment, stack, head, cancellationToken) is { } problem)
        {
            throw new DomainConflictException($"{problem}; the edit is not made on it.");
        }

        var (effects, volumes, partial) = StackFilesService.Effects(outliner, stack, old, next, changes);
        return new PreparedEdit(
            writes, changes.OrderBy(c => c.Path, StringComparer.Ordinal).ToList(), effects, volumes, partial);
    }

    /// <summary>A created file must not lie under another file, and no file may lie under it.</summary>
    private static void CheckTree(HashSet<string> paths, List<StackFileChange> changes)
    {
        foreach (var change in changes.Where(c => c.Change == StackFileChangeKind.Added))
        {
            for (var slash = change.Path.IndexOf('/'); slash > 0; slash = change.Path.IndexOf('/', slash + 1))
            {
                if (paths.Contains(change.Path[..slash]))
                {
                    throw new DomainValidationException($"'{change.Path}' would be inside the file '{change.Path[..slash]}'.");
                }
            }

            if (paths.Any(p => p.StartsWith(change.Path + "/", StringComparison.Ordinal)))
            {
                throw new DomainValidationException($"'{change.Path}' is a directory.");
            }
        }
    }

    private static bool SameContent(StackFilesService.LoadedFile? a, StackFilesService.LoadedFile? b) =>
        a is null ? b is null : b is not null && a.Content.AsSpan().SequenceEqual(b.Content) && a.Entry.IsExecutable == b.Entry.IsExecutable;

    /// <summary>Deploys the edit commit as the image update service deploys its commits.</summary>
    private async Task<Deployment?> QueueAsync(Stack stack, CommitSha commit, FileEditRecord record, CancellationToken cancellationToken)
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

        var deployment = Deployment.QueueFromFileEdit(stack.Id, commit, record.Id, record.EditedBy, record.EditedByName, time.GetUtcNow());
        deployments.Add(deployment);
        await unitOfWork.SaveChangesAsync(cancellationToken);
        queue.Enqueue(deployment.Id);
        return deployment;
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

    /// <summary>A git author email for a user, who has none of their own: their id at the aggregator's author domain.</summary>
    private string AuthorEmail(UserId userId)
    {
        var at = commitOptions.AuthorEmail.LastIndexOf('@');
        return $"{userId}@{(at >= 0 ? commitOptions.AuthorEmail[(at + 1)..] : "localhost")}";
    }

    private static string Join(string directory, string path) =>
        directory.Length == 0 ? path : path.Length == 0 ? directory : $"{directory}/{path}";

    private static string Describe(IReadOnlyList<string> paths) =>
        paths.Count <= 5 ? string.Join(", ", paths) : $"{string.Join(", ", paths.Take(5))} and {paths.Count - 5} more";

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
        if (!repository.IsUsableIn(environment.Id, connection))
        {
            throw new DomainConflictException(
                $"Environment '{environment.Name}' may not use repository '{repository.Name}' through its connection.");
        }

        return new LoadedStack(
            actor, stack, environment, repository, connection,
            AccessPolicy.CanPerform(actor, environment, stack, assignments, Permission.Deploy));
    }

    private sealed record LoadedStack(
        Actor Actor, Stack Stack, DockerEnvironment Environment, GitRepository Repository, GitConnection? Connection, bool CanDeploy);

    private sealed record ParsedEdit(string Path, string RepositoryPath, byte[]? Content)
    {
        public override string ToString() => $"{nameof(ParsedEdit)} {{ Path = {Path} }}";
    }

    private sealed record PreparedEdit(
        IReadOnlyList<GitFileChange> Writes,
        IReadOnlyList<StackFileChange> Changes,
        IReadOnlyList<StackChangeEffect> Effects,
        IReadOnlyList<string> NewVolumes,
        bool EffectsPartial);

    [LoggerMessage(Level = LogLevel.Information, Message = "{User} edited {Count} files of stack {Stack} in commit {Commit}, signed with the aggregator's key {Fingerprint}")]
    private partial void LogEdited(string user, string stack, int count, string commit, string fingerprint);

    [LoggerMessage(Level = LogLevel.Information, Message = "Stack {Stack}: the file edit commit was refused, trying again on the new head: {Reason}")]
    private partial void LogRetrying(string stack, string reason);
}

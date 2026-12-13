using System.Text;
using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Audit;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.Images;
using ContainerForest.Aggregator.Application.Repositories;
using ContainerForest.Aggregator.Application.Stacks;
using ContainerForest.Aggregator.Application.Webhooks;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Audit;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.Repositories;
using ContainerForest.Aggregator.Domain.Secrets;
using ContainerForest.Aggregator.Domain.Stacks;
using Microsoft.Extensions.Logging;

namespace ContainerForest.Aggregator.Application.Secrets;

/// <param name="RepositoryId">One repository; null for all that the scope reaches.</param>
/// <param name="EnvironmentId">The repositories stacks of this environment deploy from; null for all.</param>
/// <param name="DropUnregistered">Also take keys nobody registered out of the rules.</param>
/// <param name="ExpectedHeads">"repositoryId:branch" → the head the dry run saw; a branch that moved since is marked.</param>
public sealed record ReencryptionRequest(
    RepositoryId? RepositoryId,
    EnvironmentId? EnvironmentId,
    bool DropUnregistered,
    bool DryRun,
    IReadOnlyDictionary<string, string>? ExpectedHeads = null);

/// <summary>How a rule's recipients change, by key name.</summary>
/// <param name="Rule">From 1, in file order.</param>
public sealed record ReencryptionRuleChange(int Rule, string? PathRegex, IReadOnlyList<string> Added, IReadOnlyList<string> Removed);

/// <param name="NewDataKey">A recipient is removed, so the file gets a new data key (ADR-0024 point 6).</param>
public sealed record ReencryptionFileChange(string Path, bool NewDataKey, IReadOnlyList<string> Added, IReadOnlyList<string> Removed);

public sealed record ReencryptionLeftOut(string Path, string Reason);

public enum ReencryptionStatus
{
    /// <summary>Nothing to change.</summary>
    UpToDate,

    /// <summary>A dry run: these changes would be committed.</summary>
    Planned,

    Committed,

    /// <summary>The branch is not changed, for <see cref="ReencryptionBranchResult.Reason"/>.</summary>
    Skipped,

    Failed,
}

/// <param name="Head">The branch head the plan or commit is on.</param>
/// <param name="Unregistered">Keys in the rules or files nobody registered, by recipient or name.</param>
/// <param name="HeadMoved">The head is not the one the dry run saw: the changes were planned again.</param>
public sealed record ReencryptionBranchResult(
    RepositoryId RepositoryId,
    string Repository,
    string Branch,
    CommitSha? Head,
    ReencryptionStatus Status,
    string? Reason,
    IReadOnlyList<ReencryptionRuleChange> Rules,
    IReadOnlyList<ReencryptionFileChange> Files,
    IReadOnlyList<ReencryptionLeftOut> LeftOut,
    IReadOnlyList<string> Unregistered,
    CommitSha? Commit = null,
    bool HeadMoved = false)
{
    /// <summary>The key of the branch in <see cref="ReencryptionRequest.ExpectedHeads"/>.</summary>
    public string Key => $"{RepositoryId}:{Branch}";
}

/// <param name="RemovedKeys">Removed recovery keys still named somewhere: they read what git holds already.</param>
public sealed record ReencryptionResult(bool DryRun, IReadOnlyList<ReencryptionBranchResult> Branches, IReadOnlyList<string> RemovedKeys);

/// <summary>
/// Brings the repositories stacks deploy from in line with the registered keys (ADR-0024 point 5): each rule of
/// .sops.yaml that names a key of the aggregator gets its owners' newest keys and the recovery keys that apply, loses
/// removed ones (and, on request, unregistered ones), and every sops file under it is re-encrypted for exactly that.
/// One commit per repository branch, with a <see cref="ReencryptionRecord"/>, through the connection's write account.
/// Runs in the request, one branch at a time; a dry run changes nothing.
/// </summary>
public sealed partial class ReencryptionService(
    CurrentActor currentActor,
    IEnvironmentRepository environments,
    IStackRepository stacks,
    IRoleAssignmentRepository roleAssignments,
    IGitRepositoryRepository repositories,
    IGitConnectionRepository connections,
    IAgeKeyRepository ageKeys,
    IRecoveryKeyRepository recoveryKeys,
    IReencryptionRecordRepository records,
    IGitSource git,
    ICommitInspector inspector,
    IGitWriter writer,
    ICommitSigner signer,
    AggregatorSigningKeyService signingKeys,
    CommitEndorsementService endorsements,
    ISopsConfigReader configs,
    ISopsReencryptor reencryptor,
    ISecretProtector protector,
    ImageUpdateOptions commitOptions,
    IUnitOfWork unitOfWork,
    IAuditTrail audit,
    TimeProvider time,
    ILogger<ReencryptionService> logger)
{
    public const string Trailer = "Forest-Reencryption";

    public const int MaxPushAttempts = ImageUpdateService.MaxPushAttempts;

    /// <exception cref="AccessDeniedException">The user may re-encrypt none of the repositories in the scope.</exception>
    public async Task<ReencryptionResult> RunAsync(ReencryptionRequest request, CancellationToken cancellationToken)
    {
        if (request.DryRun)
        {
            return await ExecuteAsync(request, cancellationToken);
        }

        var draft = new AuditDraft(AuditAction.ReencryptionRun, new SettingsAuditTarget("Reencryption"));
        return await audit.RunAsync(draft, async () =>
        {
            var result = await ExecuteAsync(request, cancellationToken);
            draft.Details = $"{result.Branches.Count(b => b.Status == ReencryptionStatus.Committed)} committed, " +
                $"{result.Branches.Count(b => b.Status is ReencryptionStatus.Skipped or ReencryptionStatus.Failed)} skipped or failed" +
                (request.DropUnregistered ? "; unregistered keys dropped" : "");
            return result;
        }, cancellationToken);
    }

    private async Task<ReencryptionResult> ExecuteAsync(ReencryptionRequest request, CancellationToken cancellationToken)
    {
        var actor = await currentActor.GetAsync(cancellationToken);
        if (!request.DryRun && actor.Scope.IsReadOnly)
        {
            throw new AccessDeniedException("A read-only token cannot re-encrypt repositories.");
        }

        var directory = await SecretKeyDirectory.LoadAsync(ageKeys, recoveryKeys, environments, stacks, cancellationToken);
        var branches = await BranchesAsync(actor, request, cancellationToken);
        var results = new List<ReencryptionBranchResult>();
        foreach (var branch in branches)
        {
            var result = await BranchAsync(actor, directory, branch, request, cancellationToken);
            if (!request.DryRun && result.Status is ReencryptionStatus.Committed or ReencryptionStatus.Failed)
            {
                await audit.RecordAsync(
                    result.Status == ReencryptionStatus.Committed ? AuditAction.ReencryptionCommitted : AuditAction.ReencryptionFailed,
                    result.Status == ReencryptionStatus.Committed ? AuditOutcome.Succeeded : AuditOutcome.Failed,
                    new FileAuditTarget($"{branch.Repository.Name}@{branch.Branch}"),
                    result.Commit is { } commit ? $"{commit.Short}: {result.Files.Count} file(s)" : result.Reason,
                    cancellationToken);
            }

            results.Add(result);
        }

        var removed = results.SelectMany(r => r.Unregistered).Where(n => n.StartsWith("removed recovery key", StringComparison.Ordinal))
            .Concat(results.SelectMany(r => r.Rules.SelectMany(c => c.Removed).Concat(r.Files.SelectMany(f => f.Removed)))
                .Where(n => n.StartsWith("removed recovery key", StringComparison.Ordinal)))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        return new ReencryptionResult(request.DryRun, results, removed);
    }

    /// <summary>
    /// The repository branches stacks deploy from, in the scope, that the user may re-encrypt: an administrator any, an
    /// environment's administrator those only stacks of environments they administer deploy from.
    /// </summary>
    private async Task<List<RepositoryBranch>> BranchesAsync(Actor actor, ReencryptionRequest request, CancellationToken cancellationToken)
    {
        var assignments = await roleAssignments.ListForUserAsync(actor.Id, cancellationToken);
        var all = new List<(Stack Stack, DockerEnvironment Environment)>();
        foreach (var environment in await environments.ListAsync(cancellationToken))
        {
            all.AddRange((await stacks.ListByEnvironmentAsync(environment.Id, cancellationToken)).Select(s => (s, environment)));
        }

        var byRepository = all.GroupBy(s => s.Stack.RepositoryId).ToList();
        var inScope = byRepository
            .Where(g => request.RepositoryId is null || g.Key == request.RepositoryId)
            .Where(g => request.EnvironmentId is null || g.Any(s => s.Environment.Id == request.EnvironmentId))
            .ToList();
        if (request.RepositoryId is { } wanted && inScope.Count == 0)
        {
            throw new NotFoundException("Repository with stacks", wanted);
        }

        var allowed = inScope.Where(g => actor.IsAdmin || g.All(s => EnvironmentAdministration.CanAdminister(actor, s.Environment, assignments))).ToList();
        if (allowed.Count == 0 && inScope.Count > 0)
        {
            throw new AccessDeniedException(
                "Re-encrypting a repository is for administrators, or for administrators of every environment that deploys from it.");
        }

        var branches = new List<RepositoryBranch>();
        foreach (var group in allowed)
        {
            var repository = await repositories.GetAsync(group.Key, cancellationToken);
            var connection = repository.ConnectionId is { } id ? await connections.FindAsync(id, cancellationToken) : null;
            foreach (var onBranch in group.GroupBy(s => s.Stack.Branch.Value, StringComparer.Ordinal))
            {
                branches.Add(new RepositoryBranch(repository, connection, BranchName.Parse(onBranch.Key), onBranch.ToList()));
            }
        }

        return branches.OrderBy(b => b.Repository.Name.ToString(), StringComparer.OrdinalIgnoreCase).ThenBy(b => b.Branch.Value, StringComparer.Ordinal).ToList();
    }

    private async Task<ReencryptionBranchResult> BranchAsync(
        Actor actor, SecretKeyDirectory directory, RepositoryBranch branch, ReencryptionRequest request, CancellationToken cancellationToken)
    {
        var expected = request.ExpectedHeads?.GetValueOrDefault($"{branch.Repository.Id}:{branch.Branch}");
        for (var attempt = 1; ; attempt++)
        {
            Plan plan;
            try
            {
                plan = await PlanAsync(directory, branch, request.DropUnregistered, cancellationToken);
            }
            catch (Exception ex) when (ex is DeploymentFailedException or SopsConfigException or DomainException)
            {
                return Result(branch, null, ReencryptionStatus.Failed, ex.Message, null);
            }

            var moved = expected is not null && plan.Head.Value != expected;
            if (plan.Skipped is not null || !plan.HasChanges || request.DryRun)
            {
                var status = plan.Skipped is not null ? ReencryptionStatus.Skipped
                    : plan.HasChanges ? ReencryptionStatus.Planned
                    : ReencryptionStatus.UpToDate;
                return Result(branch, plan.Head, status, plan.Skipped, plan) with { HeadMoved = moved };
            }

            try
            {
                var committed = await CommitAsync(actor, directory, branch, plan, cancellationToken);
                if (committed is null)
                {
                    return Result(branch, plan.Head, ReencryptionStatus.UpToDate, null, plan) with { HeadMoved = moved };
                }

                return Result(branch, plan.Head, ReencryptionStatus.Committed, null, committed.Value.Plan) with
                {
                    Commit = committed.Value.Commit,
                    HeadMoved = moved,
                };
            }
            catch (GitPushRejectedException ex) when (attempt < MaxPushAttempts)
            {
                LogRetrying(branch.Repository.Name.ToString(), branch.Branch.Value, ex.Message);
                moved = true;
                expected = null;
            }
            catch (GitPushRejectedException ex)
            {
                return Result(branch, plan.Head, ReencryptionStatus.Failed, $"the git server refused the commit {MaxPushAttempts} times: {ex.Message}", plan);
            }
            catch (Exception ex) when (ex is DeploymentFailedException or SopsConfigException or DomainException)
            {
                return Result(branch, plan.Head, ReencryptionStatus.Failed, ex.Message, plan);
            }
        }
    }

    /// <summary>What the branch head needs (ADR-0024 point 5.1 and 5.2), without changing anything.</summary>
    private async Task<Plan> PlanAsync(SecretKeyDirectory directory, RepositoryBranch branch, bool dropUnregistered, CancellationToken cancellationToken)
    {
        var head = await git.FetchAsync(branch.Repository, GitAccessResolver.ForFetch(branch.Connection, protector), branch.Branch, cancellationToken);
        string? skipped = branch.Connection is not { HasPushCredential: true }
            ? branch.Connection is null
                ? "the repository is public; re-encrypting needs a git connection with a push token ('forest secrets sync' in a clone instead)"
                : $"connection '{branch.Connection.Name}' has no push token ('forest secrets sync' in a clone instead)"
            : null;
        foreach (var (stack, environment) in branch.Stacks)
        {
            skipped ??= await endorsements.CheckHeadAsync(branch.Repository, environment, stack, head, cancellationToken);
        }

        var configBytes = await inspector.ReadFileAsync(branch.Repository, head, ReencryptionRecord.SopsConfigPath, SopsSecretsService.MaxContentBytes, cancellationToken);
        if (configBytes is null)
        {
            return new Plan(head, skipped ?? "the branch has no .sops.yaml", "", [], new Dictionary<int, List<string>>(), [], [], [], []);
        }

        var config = Encoding.UTF8.GetString(configBytes);
        var rules = configs.ReadRules(config);
        var targets = new Dictionary<int, List<string>>();
        var ruleChanges = new List<ReencryptionRuleChange>();
        var unregistered = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var rule in rules)
        {
            var own = rule.AgeRecipients.Select(directory.OwnKey).OfType<(AgeKey Key, string Owner)>().ToList();
            if (own.Count == 0 || rule.HasOtherKeys)
            {
                // Not a rule the aggregator serves, or one it cannot write for: left as it is.
                continue;
            }

            var newest = own.Select(o => directory.NewestOfOwner(o.Key)).DistinctBy(k => k.Id).ToList();
            var environmentsOfRule = newest.Select(k => k.EnvironmentId).Distinct().ToList();
            var recovery = directory.RecoveryKeysFor(environmentsOfRule);
            var target = new List<string>();
            foreach (var recipient in rule.AgeRecipients)
            {
                if (directory.OwnKey(recipient) is { } mine)
                {
                    var replacement = directory.NewestOfOwner(mine.Key).Recipient;
                    if (!target.Contains(replacement))
                    {
                        target.Add(replacement);
                    }

                    continue;
                }

                var kind = ClassifyForRule(directory, recipient, environmentsOfRule);
                if (kind.Kind == RecipientKind.Recovery)
                {
                    target.Add(recipient);
                }
                else if (kind.Kind != RecipientKind.RemovedRecovery)
                {
                    unregistered.Add(Name(kind));
                    if (!dropUnregistered)
                    {
                        target.Add(recipient);
                    }
                }
            }

            target.AddRange(newest.Select(k => k.Recipient).Concat(recovery.Select(k => k.Recipient)).Where(r => !target.Contains(r)).ToList());
            targets[rule.Index] = target;
            var added = target.Except(rule.AgeRecipients).ToList();
            var removed = rule.AgeRecipients.Except(target).ToList();
            if (added.Count > 0 || removed.Count > 0)
            {
                ruleChanges.Add(new ReencryptionRuleChange(
                    rule.Index + 1, rule.PathRegex,
                    added.Select(r => Name(ClassifyForRule(directory, r, environmentsOfRule))).ToList(),
                    removed.Select(r => Name(ClassifyForRule(directory, r, environmentsOfRule))).ToList()));
            }
        }

        var fileChanges = new List<(ReencryptionFileChange Change, RepositoryFile File, IReadOnlyList<string> Target)>();
        var leftOut = new List<ReencryptionLeftOut>();
        foreach (var file in await inspector.ReadFilesAsync(branch.Repository, head, SopsSecretsService.MaxContentBytes, cancellationToken))
        {
            if (!StackFilePath.TryParse(file.Path, out var path) || !SopsFile.IsEncrypted(path, file.Content))
            {
                continue;
            }

            int? index;
            try
            {
                index = configs.RuleIndexFor(config, file.Path);
            }
            catch (SopsConfigException ex)
            {
                leftOut.Add(new ReencryptionLeftOut(file.Path, ex.Message));
                continue;
            }

            if (index is not { } ruleIndex || !targets.TryGetValue(ruleIndex, out var target))
            {
                continue;
            }

            var current = SopsFile.AgeRecipients(file.Content);
            if (current.SetEquals(target))
            {
                continue;
            }

            if (!current.Any(r => directory.OwnKey(r) is not null))
            {
                leftOut.Add(new ReencryptionLeftOut(file.Path, "it is encrypted for none of the aggregator's keys; someone who can decrypt it runs 'forest secrets sync'"));
                continue;
            }

            if (SopsFile.OtherMasterKeys(path, file.Content) is { Count: > 0 } other)
            {
                leftOut.Add(new ReencryptionLeftOut(file.Path, $"it is also encrypted for {string.Join(", ", other)} keys, which the aggregator does not use"));
                continue;
            }

            var environmentsOfFile = target.Select(directory.OwnKey).OfType<(AgeKey Key, string Owner)>().Select(o => o.Key.EnvironmentId).Distinct().ToList();
            var removedFromFile = current.Except(target).ToList();
            fileChanges.Add((
                new ReencryptionFileChange(
                    file.Path,
                    removedFromFile.Count > 0,
                    target.Except(current).Select(r => Name(ClassifyForRule(directory, r, environmentsOfFile))).ToList(),
                    removedFromFile.Select(r => Name(ClassifyForRule(directory, r, environmentsOfFile))).ToList()),
                file,
                target));
        }

        return new Plan(
            head, skipped, config, rules, targets, ruleChanges, fileChanges, leftOut, [.. unregistered]);
    }

    /// <summary>Re-encrypts the planned files and commits them with the new .sops.yaml; null when nothing changed after all.</summary>
    private async Task<(CommitSha Commit, Plan Plan)?> CommitAsync(
        Actor actor, SecretKeyDirectory directory, RepositoryBranch branch, Plan plan, CancellationToken cancellationToken)
    {
        var changed = new List<GitFileChange>();
        var recorded = new List<ReencryptedFile>();
        var done = new List<ReencryptionFileChange>();
        var leftOut = plan.LeftOut.ToList();
        foreach (var (change, file, target) in plan.FileChanges)
        {
            var identities = SopsFile.AgeRecipients(file.Content).Select(directory.OwnKey).OfType<(AgeKey Key, string Owner)>()
                .Select(o => Unprotect(o.Key)).OfType<string>().ToList();
            try
            {
                var content = await reencryptor.ReencryptAsync(
                    StackFilePath.Parse(file.Path), file.Content, identities, target, change.NewDataKey, cancellationToken);
                changed.Add(new GitFileChange(file.Path, content));
                recorded.Add(new ReencryptedFile(file.Path, GitObjects.BlobSha(content), change.NewDataKey));
                done.Add(change);
            }
            catch (SopsDecryptionException ex)
            {
                leftOut.Add(new ReencryptionLeftOut(file.Path, ex.Message));
            }
        }

        string? configBlob = null;
        if (plan.RuleChanges.Count > 0)
        {
            var updated = configs.WithRecipients(
                plan.Config,
                plan.Targets.Where(t => plan.RuleChanges.Any(c => c.Rule == t.Key + 1)).ToDictionary(t => t.Key, t => (IReadOnlyList<string>)t.Value));
            var bytes = Encoding.UTF8.GetBytes(updated);
            changed.Add(new GitFileChange(ReencryptionRecord.SopsConfigPath, bytes));
            configBlob = GitObjects.BlobSha(bytes);
        }

        if (changed.Count == 0)
        {
            return null;
        }

        var reason = Reason(plan.RuleChanges, done);
        var recordId = ReencryptionRecordId.New();
        var (_, privateKey) = await signingKeys.GetActiveAsync(cancellationToken);
        var message = new StringBuilder("secrets: re-encrypt for the registered keys\n\n")
            .Append(reason).Append("\n\nAsked for by ").Append(actor.UserName).Append(" (ADR-0024). The plain text is unchanged.\n\n")
            .Append(Deployments.Steps.SkipUnchangedStep.Trailer).Append(": true\n")
            .Append(Trailer).Append(": ").Append(recordId).Append('\n')
            .ToString();
        var commit = await writer.CreateCommitAsync(
            branch.Repository,
            new GitFileCommit(
                plan.Head, changed[0].Path, changed[0].Content!, message, commitOptions.AuthorName, commitOptions.AuthorEmail, time.GetUtcNow(),
                OtherFiles: changed.Skip(1).ToList()),
            data => signer.SignAsync(privateKey, data, cancellationToken),
            cancellationToken);

        // Saved before the push: the git server's webhook may deploy the commit before the push call even returns.
        records.Add(ReencryptionRecord.Create(
            recordId, branch.Repository.Id, branch.Branch, commit, plan.Head, recorded, configBlob, actor.Id, actor.UserName, reason,
            time.GetUtcNow()));
        await unitOfWork.SaveChangesAsync(cancellationToken);
        await writer.PushAsync(
            branch.Repository, GitAccessResolver.ForPush(branch.Connection, protector), commit, branch.Branch, cancellationToken);
        LogCommitted(branch.Repository.Name.ToString(), branch.Branch.Value, commit.Short, recorded.Count);
        return (commit, plan with { FileChanges = plan.FileChanges.Where(f => done.Contains(f.Change)).ToList(), LeftOut = leftOut });
    }

    private string? Unprotect(AgeKey key)
    {
        try
        {
            return protector.Unprotect(SecretPurpose.AgeIdentity, key.ProtectedIdentity);
        }
        catch (SecretUnreadableException)
        {
            return null;
        }
    }

    // A recovery key of one of the rule's environments is registered for the rule; one of another environment is not.
    private static ClassifiedRecipient ClassifyForRule(SecretKeyDirectory directory, string recipient, IReadOnlyList<EnvironmentId> environmentsOfRule)
    {
        var classified = directory.Classify(recipient, null);
        if (classified.Kind != RecipientKind.Recovery)
        {
            return classified;
        }

        var keys = directory.RecoveryKeysFor(environmentsOfRule);
        return keys.Any(k => k.Recipient == recipient) ? classified : classified with { Kind = RecipientKind.RecoveryOfOtherEnvironment };
    }

    private static string Name(ClassifiedRecipient recipient) => recipient.Kind switch
    {
        RecipientKind.Environment or RecipientKind.Stack => recipient.Name!,
        RecipientKind.Recovery => $"recovery key {recipient.Name}",
        RecipientKind.RecoveryOfOtherEnvironment => $"recovery key {recipient.Name} (of {recipient.EnvironmentName ?? "another environment"})",
        RecipientKind.RemovedRecovery => $"removed recovery key {recipient.Name}",
        _ => recipient.Recipient,
    };

    private static string Reason(IReadOnlyList<ReencryptionRuleChange> rules, IReadOnlyList<ReencryptionFileChange> files)
    {
        var added = rules.SelectMany(r => r.Added).Concat(files.SelectMany(f => f.Added)).Distinct(StringComparer.Ordinal).ToList();
        var removed = rules.SelectMany(r => r.Removed).Concat(files.SelectMany(f => f.Removed)).Distinct(StringComparer.Ordinal).ToList();
        var parts = new List<string>();
        if (added.Count > 0)
        {
            parts.Add("added " + string.Join(", ", added));
        }

        if (removed.Count > 0)
        {
            parts.Add("removed " + string.Join(", ", removed));
        }

        return parts.Count == 0 ? "recipients brought in line with .sops.yaml" : string.Join("; ", parts);
    }

    private static ReencryptionBranchResult Result(RepositoryBranch branch, CommitSha? head, ReencryptionStatus status, string? reason, Plan? plan) =>
        new(
            branch.Repository.Id,
            branch.Repository.Name.ToString(),
            branch.Branch.Value,
            head,
            status,
            reason,
            plan?.RuleChanges ?? [],
            plan?.FileChanges.Select(f => f.Change).ToList() ?? [],
            plan?.LeftOut ?? [],
            plan?.Unregistered ?? []);

    private sealed record RepositoryBranch(
        GitRepository Repository, GitConnection? Connection, BranchName Branch, IReadOnlyList<(Stack Stack, DockerEnvironment Environment)> Stacks);

    private sealed record Plan(
        CommitSha Head,
        string? Skipped,
        string Config,
        IReadOnlyList<SopsConfigRule> Rules,
        IReadOnlyDictionary<int, List<string>> Targets,
        IReadOnlyList<ReencryptionRuleChange> RuleChanges,
        IReadOnlyList<(ReencryptionFileChange Change, RepositoryFile File, IReadOnlyList<string> Target)> FileChanges,
        IReadOnlyList<ReencryptionLeftOut> LeftOut,
        IReadOnlyList<string> Unregistered)
    {
        public bool HasChanges => RuleChanges.Count > 0 || FileChanges.Count > 0;
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Re-encrypted {Repository}@{Branch} in commit {Commit}: {Files} file(s)")]
    private partial void LogCommitted(string repository, string branch, string commit, int files);

    [LoggerMessage(Level = LogLevel.Information, Message = "The re-encryption commit on {Repository}@{Branch} was refused, trying again on the new head: {Reason}")]
    private partial void LogRetrying(string repository, string branch, string reason);
}

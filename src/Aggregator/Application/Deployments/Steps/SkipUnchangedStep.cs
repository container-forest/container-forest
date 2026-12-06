using System.Text.RegularExpressions;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Domain.Deployments;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Deployments.Steps;

/// <summary>
/// Ends a push deployment without reaching the agent when the commits since the deployed one only re-encrypt (ADR-0024
/// point 7): each carries <c>Forest-Reencrypt: true</c>, and in the stack's files only sops files and <c>.sops.yaml</c>
/// changed, the sops files decrypting to exactly the plain text that runs, <c>.sops.yaml</c> only in its recipients.
/// The trailer only asks for the check; whatever fails it deploys as usual. Runs after <see cref="SopsDecryptStep"/>.
/// </summary>
public sealed partial class SkipUnchangedStep(
    ICommitInspector inspector,
    ISopsDecryptor sops,
    ISopsConfigReader configs) : IDeployStep
{
    public const string Trailer = "Forest-Reencrypt";

    /// <summary>Commits since the deployed one that are checked; more than that just deploy.</summary>
    public const int MaxCommits = 50;

    public string Name => "Check for re-encryption only";

    /// <summary>Whether a commit message carries <c>Forest-Reencrypt: true</c>.</summary>
    public static bool HasTrailer(string message) => TrailerLine().IsMatch(message);

    public async Task ExecuteAsync(DeployContext context, CancellationToken cancellationToken)
    {
        var (deployment, stack) = (context.Deployment, context.Stack);
        if (deployment.Trigger != DeploymentTrigger.Webhook || stack.DeployedCommit is not { } deployed
            || deployment.Commit is not { } commit || deployed == commit)
        {
            return;
        }

        var messages = await inspector.MessagesSinceAsync(context.Repository, commit, deployed, MaxCommits, cancellationToken);
        if (messages is not { Count: > 0 } || !messages.All(HasTrailer))
        {
            if (messages?.Any(HasTrailer) == true)
            {
                context.Info($"Not every commit since {deployed.Short} carries '{Trailer}: true'; deploying.");
            }

            return;
        }

        var reason = await WhyDeployAsync(context, deployed, commit, cancellationToken);
        if (reason is not null)
        {
            context.Info($"The commits since {deployed.Short} say they only re-encrypt, but {reason}; deploying.");
            return;
        }

        deployment.MarkUnchanged();
        context.Info(
            $"Commit {commit.Short} only re-encrypts what {deployed.Short} deployed: every secret decrypts to the same plain text. " +
            "Nothing is sent to the agent; the stack now counts as running this commit.");
    }

    private async Task<string?> WhyDeployAsync(DeployContext context, CommitSha deployed, CommitSha commit, CancellationToken cancellationToken)
    {
        if (!await inspector.DescendsFromAsync(context.Repository, commit, deployed, cancellationToken))
        {
            return $"{commit.Short} does not descend from the deployed commit";
        }

        var directory = context.Stack.ComposePath.Directory;
        var prefix = directory.Length == 0 ? "" : directory + "/";
        var changed = (await inspector.ChangedPathsAsync(context.Repository, deployed, commit, cancellationToken))
            .Where(p => p.Path.StartsWith(prefix, StringComparison.Ordinal) || IsOuterAttributes(p.Path, directory))
            .ToList();
        foreach (var change in changed)
        {
            if (change.Other)
            {
                return $"'{change.Path}' was added, removed, renamed or changed its mode";
            }

            var inStack = StackFilePath.Parse(change.Path[prefix.Length..]);
            if (inStack.FileName == ".gitattributes" || IsOuterAttributes(change.Path, directory))
            {
                return $"'{change.Path}' changed";
            }

            var before = await inspector.ReadFileAsync(
                context.Repository, deployed, change.Path, SopsSecretsService.MaxContentBytes, cancellationToken);
            var after = context.Source.Files.FirstOrDefault(f => f.Path == inStack);
            if (before is null || after is null)
            {
                return $"'{change.Path}' cannot be compared";
            }

            if (inStack.FileName == ".sops.yaml")
            {
                if (!configs.SameExceptRecipients(Text(before), Text(after.Content)))
                {
                    return $"'{change.Path}' changed more than its recipients";
                }

                continue;
            }

            if (!after.IsSecret || !SopsFile.IsEncrypted(inStack, before) || context.DecryptionIdentities is not { } identities)
            {
                return $"'{change.Path}' is not a sops file";
            }

            try
            {
                var plain = await sops.DecryptAsync(inStack, before, identities, cancellationToken);
                if (!plain.AsSpan().SequenceEqual(after.Content))
                {
                    return $"'{change.Path}' has new values";
                }
            }
            catch (SopsDecryptionException)
            {
                return $"'{change.Path}' cannot be decrypted at {deployed.Short} with the stack's keys";
            }
        }

        return null;
    }

    // A .gitattributes in a directory above the stack's applies to its files too (GitSnapshot.OuterAttributes).
    private static bool IsOuterAttributes(string path, string directory)
    {
        if (!path.EndsWith(".gitattributes", StringComparison.Ordinal) || (path.Length > 14 && path[^15] != '/'))
        {
            return false;
        }

        var parent = path.Length == 14 ? "" : path[..^15];
        return directory.Length > 0 && (parent.Length == 0 || directory.StartsWith(parent + "/", StringComparison.Ordinal));
    }

    private static string Text(byte[] content) => System.Text.Encoding.UTF8.GetString(content);

    [GeneratedRegex(@"^Forest-Reencrypt:[ \t]*true[ \t]*\r?$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex TrailerLine();
}

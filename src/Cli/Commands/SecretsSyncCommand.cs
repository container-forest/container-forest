using System.CommandLine;
using ContainerForest.Cli.Secrets;

namespace ContainerForest.Cli.Commands;

/// <summary>
/// <c>forest secrets sync</c> (ADR-0021 point 6): brings git and this clone in line with .gitattributes, .sops.yaml and
/// the aggregator. Line endings (what 'fix-eol' did), rotated keys in the rules, files encrypted for other keys or
/// selectors than their rule's (what 'updatekeys' did, for the files that need it), and a report of rules that
/// disagree with the stacks. <c>--check</c> changes nothing and fails when something would change.
/// </summary>
internal sealed class SecretsSyncCommand(string name = "sync", bool everyFile = false)
    : ForestCommand(name, "Bring the secret files in line: LF line endings, rotated keys, files encrypted again for their rules.")
{
    private readonly Argument<string[]> files = new("file") { Description = "Only these secret files; all by default.", Arity = ArgumentArity.ZeroOrMore };

    private readonly Option<bool> all = new("--all") { Description = "Encrypt every decrypted file again, up to date or not (a new data key)." };

    private readonly Option<bool> check = new("--check") { Description = "Change nothing; fail if something would change (for CI)." };

    public override bool NeedsConnection => false;

    public override bool UsesConnectionIfSignedIn => true;

    protected override void Configure(Command command)
    {
        command.Add(files);
        command.Add(all);
        command.Add(check);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context)
    {
        var tree = GitWorkTree.Open(context.Host.WorkingDirectory);
        var dryRun = context.Value(check);
        var tracked = tree.TrackedFiles();
        var filtered = tree.Filtered(tracked);
        var requested = context.Value(files) is { Length: > 0 } given
            ? tree.Filtered(given.Select(f => SecretsFiles.InRepository(tree, context.Host.WorkingDirectory, f)).ToList())
            : filtered;

        var (lines, crlf) = LineEndings(tree, filtered, dryRun, context);

        var config = LoadConfig(tree, context);
        AggregatorKeys? keys = context.HasConnection ? await AggregatorKeys.LoadAsync(context) : null;
        var rotated = config is not null && keys is not null ? Rotate(config, keys, context) : 0;
        if (rotated > 0 && !dryRun)
        {
            await File.WriteAllTextAsync(SopsConfigEditing.PathIn(tree), config!.ToString(), context.CancellationToken);
        }

        var stale = config is null
            ? []
            : requested.Select(p => (Path: p, Reason: SecretsRules.Staleness(config, p, tree.IndexBlob(p)))).Where(f => f.Reason is not null).ToList();
        foreach (var (path, reason) in stale)
        {
            context.Output.Note(reason == NoRule
                ? $"{path} matches no rule in .sops.yaml, so it cannot be encrypted: 'forest secrets access set <directory> --for <environment>[/<stack>]'."
                : $"{path} is not up to date with its rule ({reason}).");
        }

        var unencryptable = stale.Where(f => f.Reason == NoRule).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);

        var disagreements = config is not null && keys is not null
            ? SecretsRules.NoteDisagreements(config, keys.StackDirectories(tree, context.Output.Note), keys, context.Output)
            : 0;
        if (keys is null)
        {
            context.Output.Note("Not signed in: rotated keys and the stacks' keys were not checked ('forest login').");
        }

        if (dryRun)
        {
            var changes = lines + crlf + rotated + stale.Count;
            if (changes == 0)
            {
                context.Output.Done($"{filtered.Count} secret file(s) in line with .gitattributes and .sops.yaml.");
                return ExitCodes.Ok;
            }

            throw new CliException($"{changes} change(s) needed: run 'forest secrets sync' and commit.");
        }

        // A file without a rule would make the clean filter, and so the whole 'git add', fail.
        var targets = (context.Value(all) || everyFile ? requested : stale.Select(f => f.Path)).Where(p => !unencryptable.Contains(p)).ToList();
        var (done, skipped) = Reencryption.Run(tree, targets);
        Reencryption.NoteSkipped(tree, skipped, context.Output);
        context.Output.Done(
            $"{lines} line(s) of .gitattributes keep LF now, {crlf} file(s) staged without CRLF, {rotated} key(s) rotated in .sops.yaml, " +
            $"{done.Count} file(s) encrypted again{(disagreements > 0 ? $"; {disagreements} rule(s) to decide on (above)" : "")}.");
        if (lines + crlf + rotated + done.Count > 0)
        {
            context.Output.Note("Commit .gitattributes, .sops.yaml and the staged files.");
        }

        return ExitCodes.Ok;
    }

    private const string NoRule = "no rule";

    // A .sops.yaml the CLI cannot read stops only the rule checks: line endings need no rules.
    private static SopsConfigFile? LoadConfig(GitWorkTree tree, CommandContext context)
    {
        if (!File.Exists(SopsConfigEditing.PathIn(tree)))
        {
            return null;
        }

        try
        {
            return SopsConfigEditing.Load(tree);
        }
        catch (CliException exception)
        {
            context.Output.Note($"{exception.Message} Keys and files are not checked against it.");
            return null;
        }
    }

    // What 'fix-eol' did: eol=lf on the forest lines of the root .gitattributes (git otherwise converts the ciphertext
    // to CRLF before smudge where core.autocrlf is on), CRLF ciphertext staged without CR, and the clone reread.
    private static (int Lines, int Crlf) LineEndings(GitWorkTree tree, IReadOnlyList<string> filtered, bool dryRun, CommandContext context)
    {
        var attributes = Path.Combine(tree.Root, SecretsFiles.Attributes);
        var lines = 0;
        if (File.Exists(attributes))
        {
            (var text, lines) = SecretsFiles.WithLineEndings(File.ReadAllText(attributes));
            if (lines > 0 && !dryRun)
            {
                File.WriteAllText(attributes, text);
            }
        }

        foreach (var path in SecretsFiles.WithoutLineEndings(tree, filtered).Where(_ => !dryRun))
        {
            context.Output.Note($"{path}: another .gitattributes puts it under the filter without eol=lf; add eol=lf there yourself.");
        }

        // The content itself, not 'git add': that would also stage uncommitted changes to the plain text.
        var crlf = 0;
        foreach (var path in filtered)
        {
            var blob = tree.IndexBlob(path);
            if (SopsFiles.IsEncrypted(path, blob) && SopsFiles.HasCrLf(blob))
            {
                crlf++;
                if (!dryRun)
                {
                    tree.StageContent(path, SopsFiles.WithoutCr(blob));
                }
            }
        }

        if (!dryRun)
        {
            GitSetupCommand.Report(GitFilterSetup.Refresh(tree), context.Output);
        }

        return (lines, crlf);
    }

    // A rule's key of an environment or stack that has a newer key gets the newer one; other keys stay.
    private static int Rotate(SopsConfigFile config, AggregatorKeys keys, CommandContext context)
    {
        var rotated = 0;
        foreach (var rule in config.Rules)
        {
            var renewed = rule.AgeRecipients
                .Select(r => keys.OwnerByRecipient.TryGetValue(r, out var owner) && keys.NewestByOwner[owner] != r ? keys.NewestByOwner[owner] : r)
                .Distinct()
                .ToList();
            var changed = renewed.Except(rule.AgeRecipients).ToList();
            if (changed.Count > 0)
            {
                context.Output.Note($"{SopsConfigEditing.Describe(rule)}: newer key(s) of {string.Join(", ", keys.Owners(changed))}.");
                rule.SetAge(renewed, []);
                rotated += changed.Count;
            }
        }

        return rotated;
    }
}

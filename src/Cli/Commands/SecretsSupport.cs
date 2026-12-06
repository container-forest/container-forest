using System.CommandLine;
using System.Text.RegularExpressions;
using ContainerForest.Cli.Api.Generated.Models;
using ContainerForest.Cli.Output;
using ContainerForest.Cli.Secrets;

namespace ContainerForest.Cli.Commands;

/// <summary>What the secrets commands share besides .gitattributes (<see cref="SecretsFiles"/>): keys, rules, re-encryption.</summary>
internal static class SecretsRules
{
    /// <summary>The start of a .sops.yaml the commands write.</summary>
    public const string NewConfig = """
        # Written by forest (ADR-0010, ADR-0021): the first rule whose path_regex matches a file applies.
        # The aggregator decrypts a file only for those who may deploy the environments or stacks whose keys it is encrypted for.
        creation_rules:

        """;

    /// <summary>The repository's .sops.yaml, or a new empty one when there is none.</summary>
    public static (SopsConfigFile Config, bool Existed) LoadOrNew(GitWorkTree tree) =>
        File.Exists(SopsConfigEditing.PathIn(tree))
            ? (SopsConfigEditing.Load(tree), true)
            : (SopsConfigFile.Parse(NewConfig), false);

    /// <summary>"R2", "R2/app" or "R2,L1/app", repeated: each an environment or a stack with its own key.</summary>
    public static async Task<(IReadOnlyList<string> Names, IReadOnlyList<string> Recipients)> ResolveTargetsAsync(
        CommandContext context, IEnumerable<string> targets)
    {
        var names = new List<string>();
        var recipients = new List<string>();
        foreach (var target in targets.SelectMany(t => t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)))
        {
            var (name, recipient) = await SecretsFiles.ResolveKeyAsync(context, target);
            names.Add(name);
            recipients.Add(recipient);
        }

        return names.Count > 0
            ? (names.Distinct().ToList(), recipients.Distinct().ToList())
            : throw new CliException("Name an environment or a stack: --for <environment>[/<stack>].", ExitCodes.Usage);
    }

    /// <summary>
    /// The --recovery option of 'init' and 'access set' is gone (ADR-0024): recovery keys are registered on the aggregator,
    /// and the commands add them where they apply. Kept hidden so that a script that passes it learns what to do instead.
    /// </summary>
    public static Option<string[]> RemovedRecoveryOption() => new("--recovery") { Hidden = true, Description = "Removed: see 'forest recovery-key add'." };

    /// <exception cref="CliException">The removed --recovery was given.</exception>
    public static void RefuseRecovery(string[]? keys)
    {
        if (keys is { Length: > 0 })
        {
            throw new CliException(
                "--recovery is gone (ADR-0024): an administrator registers the key on the aggregator with " +
                "'forest recovery-key add <name> <age1…> [--env <environment>]', and 'forest secrets sync' then adds it to the rules here.",
                ExitCodes.Usage);
        }
    }

    /// <summary>The protected files a rule encrypts (sops' first match), of the given ones.</summary>
    public static IReadOnlyList<string> FilesOf(SopsConfigFile config, SopsConfigFile.Rule rule, IEnumerable<string> files) =>
        files.Where(f => ReferenceEquals(config.RuleFor(f), rule)).ToList();

    /// <summary>
    /// Why a file in git is out of date with its rule (ADR-0021 point 6a): "keys", "selectors" or "no rule"; null when
    /// it is up to date or not encrypted.
    /// </summary>
    public static string? Staleness(SopsConfigFile config, string path, byte[] inGit)
    {
        if (!SopsFiles.IsEncrypted(path, inGit))
        {
            return null;
        }

        var rule = config.RuleFor(path);
        if (rule is null)
        {
            return "no rule";
        }

        if (!SopsFiles.MetadataRecipients(inGit).SetEquals(rule.AgeRecipients))
        {
            return "keys";
        }

        return SopsMetadata.Selectors(path, inGit).SameAs(rule.Selectors) ? null : "selectors";
    }

    /// <summary>
    /// Notes the stack directories whose rule does not encrypt for their keys (ADR-0021 points 3 and 6.4): access
    /// decisions, so only the command to run is printed.
    /// </summary>
    /// <returns>How many disagree.</returns>
    public static int NoteDisagreements(SopsConfigFile config, IReadOnlyList<StackDirectory> directories, AggregatorKeys keys, CliOutput output)
    {
        var count = 0;
        foreach (var directory in directories)
        {
            var rule = config.RuleFor(directory.Directory + ".env");
            var fix = $"forest secrets access set {(directory.Directory.Length == 0 ? "." : directory.Directory)} --for {string.Join(',', directory.Owners)}";
            if (rule is null)
            {
                output.Note($"No rule covers {directory.Label}, which {string.Join(", ", directory.Owners)} deploy from: {fix}");
                count++;
            }
            else if (!directory.Recipients.All(rule.AgeRecipients.Contains))
            {
                var current = keys.Owners(rule.AgeRecipients);
                output.Note(
                    $"{directory.Label} is for {(current.Count > 0 ? string.Join(", ", current) : "no environment you can see")}, " +
                    $"but {string.Join(", ", directory.Owners)} deploy from it: {fix}");
                count++;
            }
        }

        return count;
    }

    public static string Describe(SopsConfigFile.Rule rule) => SopsConfigEditing.Describe(rule);

    /// <summary>Says which recovery keys a rule got or lost, and which keys in it nobody registered (ADR-0024 point 4).</summary>
    public static void NoteRecoveryChanges(
        AggregatorKeys keys, IReadOnlyList<string> added, IReadOnlyList<string> dropped, IReadOnlyList<string> unregistered, CliOutput output)
    {
        if (added.Count > 0)
        {
            output.Note($"Also for {string.Join(", ", added.Select(keys.Describe))}: registered on the aggregator for these environments.");
        }

        if (dropped.Count > 0)
        {
            output.Note(
                $"No longer for {string.Join(", ", dropped.Select(keys.Describe))}. It still reads what git holds already: change those secrets.");
        }

        if (unregistered.Count > 0)
        {
            output.Note(
                $"Kept {unregistered.Count} key(s) nobody registered ({string.Join(", ", unregistered.Select(keys.Describe))}); " +
                "--drop-unregistered removes them, or an administrator registers them with 'forest recovery-key add'.");
        }
    }
}

/// <summary>Encrypts files again for their rules through the clean filter and stages them (ADR-0021 point 1).</summary>
internal static class Reencryption
{
    /// <returns>The files re-encrypted and staged, and those left as they are: not decrypted here, or no filter in this clone.</returns>
    public static (IReadOnlyList<string> Done, IReadOnlyList<string> Skipped) Run(GitWorkTree tree, IReadOnlyList<string> paths)
    {
        // Without the filter git would stage the plain text as it is.
        if (paths.Count == 0 || tree.GetConfig("filter.forest.process") is null)
        {
            return ([], paths);
        }

        var decrypted = paths.Where(p => tree.WorkTreeFile(p) is { } content && !SopsFiles.IsEncrypted(p, content)).ToList();

        // Forgotten first: the filter git starts for 'add' reads the cache from disk.
        var cache = FilterCache.Open(tree.GitDirectory);
        cache.Forget(decrypted);
        cache.Save();
        tree.Renormalize(decrypted);
        return (decrypted, paths.Except(decrypted).ToList());
    }

    public static void NoteSkipped(GitWorkTree tree, IReadOnlyList<string> skipped, CliOutput output)
    {
        if (skipped.Count == 0)
        {
            return;
        }

        output.Note(tree.GetConfig("filter.forest.process") is null
            ? $"{skipped.Count} file(s) not re-encrypted: the forest filter is not on in this clone ('forest git setup'), then 'forest secrets sync'."
            : $"{string.Join(", ", skipped)}: not decrypted in this clone, so still encrypted for the old keys; " +
              "someone who can decrypt it runs 'forest secrets sync'.");
    }
}

/// <summary>
/// The flags that say which values a rule encrypts (ADR-0021 point 6a), one per sops parameter. sops takes one
/// selector per rule, so the command line may give only one of them.
/// </summary>
internal sealed class SelectorOptions
{
    private readonly (Option<string> Option, string Key, bool IsRegex)[] selectors =
    [
        (new("--encrypted-regex") { Description = "Encrypt only the keys matching this regex (sops encrypted_regex)." }, "encrypted_regex", true),
        (new("--unencrypted-regex") { Description = "Encrypt every key except those matching this regex (sops unencrypted_regex)." }, "unencrypted_regex", true),
        (new("--encrypted-suffix") { Description = "Encrypt only the keys ending in this suffix (sops encrypted_suffix)." }, "encrypted_suffix", false),
        (new("--unencrypted-suffix") { Description = "Encrypt every key except those ending in this suffix (sops unencrypted_suffix)." }, "unencrypted_suffix", false),
        (new("--encrypted-comment-regex") { Description = "Encrypt only the values after a comment matching this regex (sops encrypted_comment_regex)." }, "encrypted_comment_regex", true),
        (new("--unencrypted-comment-regex") { Description = "Encrypt every value except those after a comment matching this regex (sops unencrypted_comment_regex)." }, "unencrypted_comment_regex", true),
    ];

    private readonly Option<bool> macOnly = new("--mac-only-encrypted") { Description = "The MAC covers only the encrypted values (sops mac_only_encrypted)." };

    private readonly Option<bool> encryptAll = new("--encrypt-all") { Description = "Remove the selectors: every value is encrypted." };

    public void AddTo(Command command)
    {
        foreach (var (option, _, _) in selectors)
        {
            command.Add(option);
        }

        command.Add(macOnly);
        command.Add(encryptAll);
    }

    /// <exception cref="CliException">Two selectors, --encrypt-all with another, an empty value or a regex that does not compile.</exception>
    public SelectorChange Read(CommandContext context)
    {
        var given = selectors.Where(s => context.Value(s.Option) is not null).ToList();
        if (given.Count > 1)
        {
            throw new CliException(
                $"sops takes one selector per rule: {string.Join(" and ", given.Select(s => s.Option.Name))} cannot go together.", ExitCodes.Usage);
        }

        var all = context.Value(encryptAll);
        var mac = context.Value(macOnly);
        if (all && (given.Count > 0 || mac))
        {
            throw new CliException("--encrypt-all removes the selectors; it goes with no other selector flag.", ExitCodes.Usage);
        }

        if (given is not [var (option, key, isRegex)])
        {
            return new SelectorChange(null, null, mac, all);
        }

        var value = context.Value(option)!;
        if (value.Length == 0)
        {
            throw new CliException($"{option.Name} needs a value; --encrypt-all removes the selectors.", ExitCodes.Usage);
        }

        if (isRegex)
        {
            try
            {
                _ = new Regex(value, RegexOptions.None, TimeSpan.FromSeconds(1));
            }
            catch (ArgumentException exception)
            {
                throw new CliException($"{option.Name}: '{value}' is not a regular expression: {exception.Message}", ExitCodes.Usage);
            }
        }

        return new SelectorChange(key, value, mac, all);
    }
}

/// <summary>The --for option of the secrets commands: environments and stacks with their own keys.</summary>
internal static class ForOption
{
    public static Option<string[]> Create(string description, params string[] aliases) =>
        new("--for", aliases) { Description = description, AllowMultipleArgumentsPerToken = false };
}

/// <summary>The newest key of an environment or of one of its stacks.</summary>
internal static class SecretsKeys
{
    /// <summary>The newest key of the environment, or of one of its stacks (ADR-0012): the one new files are encrypted for.</summary>
    internal static async Task<string> RecipientAsync(CommandContext context, EnvironmentResponse environment, StackResponse? stack = null)
    {
        var keys = await context.Api.ListAgeKeysAsync(environment.Id!.Value, context.CancellationToken);
        return keys.FirstOrDefault(k => k.StackId == stack?.Id)?.Recipient
            ?? throw new CliException(
                stack is null
                    ? $"Environment '{environment.Name}' has no age key; an administrator creates one: forest env key create -e {environment.Name}."
                    : $"Stack '{stack.Name}' has no age key of its own; an administrator of the environment creates one: " +
                      $"forest env key create -e {environment.Name} --stack {stack.Name}.",
                ExitCodes.Failed);
    }
}

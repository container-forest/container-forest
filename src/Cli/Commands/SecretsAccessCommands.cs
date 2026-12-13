using System.CommandLine;
using System.Text.Json;
using System.Text.Json.Serialization;
using ContainerForest.Cli.Output;
using ContainerForest.Cli.Secrets;

namespace ContainerForest.Cli.Commands;

/// <summary>Reads and writes the .sops.yaml of the repository the command runs in.</summary>
internal static class SopsConfigEditing
{
    public static string PathIn(GitWorkTree tree) => Path.Combine(tree.Root, SecretsFiles.SopsConfig);

    /// <exception cref="CliException">There is no .sops.yaml, or it is not in a form the commands can edit.</exception>
    public static SopsConfigFile Load(GitWorkTree tree)
    {
        var path = PathIn(tree);
        return File.Exists(path)
            ? SopsConfigFile.Parse(File.ReadAllText(path))
            : throw new CliException("There is no .sops.yaml here: run 'forest secrets init' first.", ExitCodes.Usage);
    }

    public static string Describe(SopsConfigFile.Rule rule) =>
        rule.PathRegex is null ? "(every other file)" : SopsConfigFile.Rule.AsPrefix(rule.PathRegex) ?? $"/{rule.PathRegex}/";

    /// <summary>
    /// The prefix of a directory the user typed: from the repository root, with a trailing slash (r2 would also match
    /// r2-old/); "." for the rule without path_regex.
    /// </summary>
    public static string Prefix(string typed)
    {
        var prefix = PathPrefix(typed).TrimEnd('/');
        return prefix.Length == 0 ? "" : prefix + "/";
    }

    /// <summary>
    /// A path prefix as git names paths: forward slashes, no leading slash and no "." segments, so that .\app\ and
    /// ./app/ (shell completion on Windows and Unix) give app/. sops matches path_regex against such paths, so a rule
    /// for ./app/ would match no file.
    /// </summary>
    /// <exception cref="CliException">The prefix has a ".." segment.</exception>
    public static string PathPrefix(string typed)
    {
        var segments = typed.Replace('\\', '/').Split('/').Where(s => s is not ("" or ".")).ToList();
        if (segments.Contains(".."))
        {
            throw new CliException($"{typed}: give the path from the repository root, without '..'.", ExitCodes.Usage);
        }

        var trailing = typed.EndsWith('/') || typed.EndsWith('\\') || typed.EndsWith("/.", StringComparison.Ordinal) || typed.EndsWith("\\.", StringComparison.Ordinal);
        var prefix = string.Join('/', segments);
        return prefix.Length > 0 && trailing ? prefix + "/" : prefix;
    }

    /// <summary>What the user types to name a rule: its prefix, or "." for the rule without path_regex.</summary>
    public static string Argument(SopsConfigFile.Rule rule) => rule.PathRegex is null ? "." : Describe(rule);
}

/// <summary>
/// <c>forest secrets access [list]</c> (ADR-0021 point 5): the creation rules of .sops.yaml in the order sops tries
/// them, who their keys belong to (of those you can see), which values they encrypt and how many protected files each
/// has.
/// </summary>
internal sealed class SecretsAccessListCommand(string name = "list")
    : ForestCommand(name, "Show who can read the secrets of each directory: the rules of .sops.yaml.")
{
    protected override async Task<int> ExecuteAsync(CommandContext context)
    {
        var tree = GitWorkTree.Open(context.Host.WorkingDirectory);
        var config = SopsConfigEditing.Load(tree);
        var keys = await AggregatorKeys.LoadAsync(context);
        var protectedFiles = tree.Filtered(tree.TrackedFiles());
        var rules = config.Rules.Select(r => new SopsRuleStatus(
                SopsConfigEditing.Describe(r),
                r.PathRegex,
                keys.Owners(r.AgeRecipients),
                keys.OtherCount(r.AgeRecipients),
                r.OtherKeyTypes,
                r.Selectors.Describe(),
                SecretsRules.FilesOf(config, r, protectedFiles).Count))
            .ToList();

        if (context.Output.IsJson)
        {
            await context.Output.Out.WriteLineAsync(JsonSerializer.Serialize(rules, SecretsAccessJsonContext.Default.ListSopsRuleStatus));
            return ExitCodes.Ok;
        }

        var table = new Table("FILES", "READABLE BY", "UNREGISTERED KEYS", "ENCRYPTS", "PROTECTED FILES");
        foreach (var rule in rules)
        {
            var other = rule.OtherAgeKeys.ToString(System.Globalization.CultureInfo.InvariantCulture);
            table.AddRow(
                rule.Files,
                string.Join(", ", rule.Environments),
                rule.OtherKeyTypes.Count > 0 ? $"{other} + {string.Join(", ", rule.OtherKeyTypes)}" : other,
                rule.Encrypts,
                rule.ProtectedFiles.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        table.Render(context.Output.Out);
        foreach (var rule in rules.Where(r => r.OtherKeyTypes.Count > 0))
        {
            context.Output.Note($"{rule.Files}: the aggregator encrypts only with age keys; this rule works with local sops only.");
        }

        foreach (var rule in config.Rules)
        {
            var unregistered = keys.Unregistered(rule.AgeRecipients);
            if (unregistered.Count > 0)
            {
                context.Output.Note(
                    $"{SopsConfigEditing.Describe(rule)}: {string.Join(", ", unregistered.Select(keys.Describe))} " +
                    $"{(unregistered.Count == 1 ? "is" : "are")} registered nowhere: deployments warn about it, and refuse it under an Enforce policy. " +
                    "An administrator registers it ('forest recovery-key add'), or " +
                    $"'forest secrets access set {SopsConfigEditing.Argument(rule)} --for {string.Join(',', keys.Owners(rule.AgeRecipients).Where(o => !o.Contains(' ')))} --drop-unregistered' removes it.");
            }
        }

        return ExitCodes.Ok;
    }
}

/// <summary>
/// <c>forest secrets access set &lt;dir&gt; --for …</c> (ADR-0021 point 5): the files under a directory are for these
/// environments or stacks. Changes the keys of the directory's rule (and nothing else in it), or adds a rule before the
/// first one it overlaps; then encrypts the files it covers again and stages them.
/// </summary>
internal sealed class SecretsAccessSetCommand()
    : ForestCommand("set", "Say who can read a directory's secrets: its .sops.yaml rule, and its files encrypted again.")
{
    private readonly Argument<string> directory = new("directory") { Description = "A directory from the repository root, e.g. r2/; '.' for every file no other rule takes." };

    private readonly Option<string[]> targets = ForOption.Create(
        "An environment or <environment>/<stack> (a stack with its own key, ADR-0012); repeat or separate with commas.");

    private readonly Option<string[]> recovery = SecretsRules.RemovedRecoveryOption();

    private readonly Option<bool> dropUnregistered = new("--drop-unregistered")
    {
        Description = "Also remove the keys nobody registered (no environment's, no stack's, no recovery key) from the rule.",
    };

    private readonly SelectorOptions selectors = new();

    protected override void Configure(Command command)
    {
        targets.Required = true;
        command.Add(directory);
        command.Add(targets);
        command.Add(recovery);
        command.Add(dropUnregistered);
        selectors.AddTo(command);
    }

    protected override Task<int> ExecuteAsync(CommandContext context)
    {
        SecretsRules.RefuseRecovery(context.Value(recovery));
        return SetAsync(context, context.Value(directory), context.Value(targets)!, context.Value(dropUnregistered), selectors.Read(context));
    }

    /// <summary>Also what the old 'rule add &lt;prefix&gt;=&lt;target&gt;' does.</summary>
    internal static async Task<int> SetAsync(
        CommandContext context, string typed, IReadOnlyList<string> owners, bool dropUnregistered, SelectorChange change)
    {
        var tree = GitWorkTree.Open(context.Host.WorkingDirectory);
        var (config, _) = SecretsRules.LoadOrNew(tree);
        var prefix = SopsConfigEditing.Prefix(typed);
        var (names, recipients) = await SecretsRules.ResolveTargetsAsync(context, owners);
        var keys = await AggregatorKeys.LoadAsync(context);
        var rule = config.FindPrefixRule(prefix);

        // The rule's keys that are no aggregator key stay, unless removed from the register (ADR-0024 point 4) or dropped.
        var others = rule?.AgeRecipients.Where(k => !keys.OwnerByRecipient.ContainsKey(k)).ToList() ?? [];
        var (target, added, dropped) = keys.WithRecoveryKeys(recipients, others, names, dropUnregistered);
        if (rule is not null)
        {
            rule.SetAge(target, names);
            if (!change.IsEmpty)
            {
                rule.SetSelectors(change.ApplyTo(rule.Selectors));
            }
        }
        else
        {
            config.AddPrefixRule(prefix, names, target, change.IsEmpty ? null : change.ApplyTo(SopsSelectors.All));
            rule = config.FindPrefixRule(prefix)!;
        }

        await File.WriteAllTextAsync(SopsConfigEditing.PathIn(tree), config.ToString(), context.CancellationToken);
        var position = config.Rules.ToList().IndexOf(rule);
        var before = position + 1 < config.Rules.Count ? $", before {SopsConfigEditing.Describe(config.Rules[position + 1])}" : "";
        context.Output.Done(
            $"Files under {(prefix.Length == 0 ? "the repository" : prefix)} are for {string.Join(", ", names)} now " +
            $"(rule {position + 1} of {config.Rules.Count}{before}, encrypts {rule.Selectors.Describe()}).");
        SecretsRules.NoteRecoveryChanges(keys, added, dropped, keys.Unregistered(target), context.Output);

        var (done, skipped) = Reencryption.Run(tree, SecretsRules.FilesOf(config, rule, tree.Filtered(tree.TrackedFiles())));
        Reencryption.NoteSkipped(tree, skipped, context.Output);
        context.Output.Note($"Commit .sops.yaml{(done.Count > 0 ? $" and the {done.Count} file(s) encrypted again and staged" : "")}.");
        return ExitCodes.Ok;
    }
}

/// <summary>
/// <c>forest secrets access remove &lt;dir&gt;</c>: drops the rule for a directory; its files fall to the next rule that
/// matches them and are encrypted again for it. Refused when a protected file would match no rule.
/// </summary>
internal sealed class SecretsAccessRemoveCommand(string name = "remove") : ForestCommand(name, "Remove the .sops.yaml rule of a directory; its files go to the next rule.")
{
    private readonly Argument<string> directory = new("directory") { Description = "The directory of the rule, as 'access list' shows it; '.' for the rule without path_regex." };

    public override bool NeedsConnection => false;

    protected override void Configure(Command command) => command.Add(directory);

    protected override async Task<int> ExecuteAsync(CommandContext context)
    {
        var tree = GitWorkTree.Open(context.Host.WorkingDirectory);
        var config = SopsConfigEditing.Load(tree);
        var prefix = SopsConfigEditing.Prefix(context.Value(directory));
        var rule = config.FindPrefixRule(prefix)
            ?? (prefix.EndsWith('/') ? config.FindPrefixRule(prefix.TrimEnd('/')) : null)
            ?? throw new CliException($"No rule in .sops.yaml is for {(prefix.Length == 0 ? "every other file" : prefix)}; see 'forest secrets access list'.", ExitCodes.Usage);
        var affected = SecretsRules.FilesOf(config, rule, tree.Filtered(tree.TrackedFiles()));
        config.Remove(rule);
        var orphans = affected.Where(p => config.RuleFor(p) is null).ToList();
        if (orphans.Count > 0)
        {
            throw new CliException(
                $"{string.Join(", ", orphans)} would match no rule and could not be encrypted any more: set another rule for them first.", ExitCodes.Failed);
        }

        await File.WriteAllTextAsync(SopsConfigEditing.PathIn(tree), config.ToString(), context.CancellationToken);
        context.Output.Done($"Removed the rule for {SopsConfigEditing.Describe(rule)}.");
        if (config.Rules.Count == 0)
        {
            context.Output.Note("No rules are left: files under the filter cannot be encrypted until there is one.");
        }

        var (done, skipped) = Reencryption.Run(tree, affected);
        Reencryption.NoteSkipped(tree, skipped, context.Output);
        context.Output.Note($"Commit .sops.yaml{(done.Count > 0 ? $" and the {done.Count} file(s) encrypted again for their next rule" : "")}.");
        return ExitCodes.Ok;
    }
}

/// <summary>The old <c>forest secrets rule add &lt;prefix&gt;=&lt;target&gt;</c>, now <c>access set &lt;prefix&gt; --for &lt;target&gt;</c>.</summary>
internal sealed class SecretsRuleAddCommand() : ForestCommand("add", "Add a rule to .sops.yaml: files under a path are for one environment.")
{
    private readonly Argument<string> rule = new("rule") { Description = "<path prefix>=<environment>, or =<environment>/<stack>." };

    private readonly Option<string[]> recovery = SecretsRules.RemovedRecoveryOption();

    protected override void Configure(Command command)
    {
        command.Add(rule);
        command.Add(recovery);
    }

    protected override Task<int> ExecuteAsync(CommandContext context)
    {
        SecretsRules.RefuseRecovery(context.Value(recovery));
        var (prefix, target) = context.Value(rule).Split('=', 2) is [var p, var e] && SopsConfigEditing.PathPrefix(p).Length > 0 && e.Length > 0
            ? (SopsConfigEditing.PathPrefix(p), e)
            : throw new CliException($"{context.Value(rule)}: expected <path prefix>=<environment> or <environment>/<stack>.", ExitCodes.Usage);
        return SecretsAccessSetCommand.SetAsync(context, prefix, [target], dropUnregistered: false, new SelectorChange(null, null, false, false));
    }
}

/// <param name="Files">The path prefix, "(every other file)" or the regex.</param>
/// <param name="Environments">Environments and stacks you can see whose keys the rule encrypts for.</param>
/// <param name="OtherAgeKeys">Age keys that are no key of a visible environment: personal or recovery keys.</param>
/// <param name="OtherKeyTypes">pgp, kms and the like, which only local sops uses.</param>
/// <param name="Encrypts">"all", or the rule's selectors (ADR-0021 point 6a).</param>
/// <param name="ProtectedFiles">How many files under the filter the rule encrypts.</param>
internal sealed record SopsRuleStatus(
    string Files, string? PathRegex, IReadOnlyList<string> Environments, int OtherAgeKeys, IReadOnlyList<string> OtherKeyTypes, string Encrypts, int ProtectedFiles);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<SopsRuleStatus>))]
internal sealed partial class SecretsAccessJsonContext : JsonSerializerContext;

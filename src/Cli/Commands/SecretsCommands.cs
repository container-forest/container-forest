using System.CommandLine;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ContainerForest.Cli.Output;
using ContainerForest.Cli.Secrets;

namespace ContainerForest.Cli.Commands;

/// <summary>The .gitattributes lines the secrets commands write.</summary>
internal static class SecretsFiles
{
    public const string Attributes = ".gitattributes";
    public const string SopsConfig = ".sops.yaml";

    /// <summary>
    /// eol=lf: git converts line endings before smudge, and with core.autocrlf (the default of Git for Windows) the
    /// ciphertext would reach sops with CRLF, which it cannot read. eol=lf keeps LF in the work tree and in git.
    /// </summary>
    public const string FilterAttributes = "filter=forest diff=forest eol=lf";

    /// <summary>What versions before eol=lf wrote; still recognised as the commands' own lines.</summary>
    public const string LegacyFilterAttributes = "filter=forest diff=forest";

    /// <summary>Default patterns: dotenv files and anything in a secrets directory, at any depth.</summary>
    public static readonly string[] DefaultPatterns = [".env", "**/secrets/**"];

    /// <summary>
    /// Appends the lines .gitattributes does not have yet, after giving eol=lf to the forest lines it has; returns how
    /// many lines were added.
    /// </summary>
    public static int AddAttributes(GitWorkTree tree, IEnumerable<string> patterns, string comment)
    {
        var path = Path.Combine(tree.Root, Attributes);
        var original = File.Exists(path) ? File.ReadAllText(path) : "";
        var (existing, _) = WithLineEndings(original);
        var present = existing.Split('\n').Select(l => l.Trim()).ToHashSet(StringComparer.Ordinal);
        var lines = patterns.Select(p => $"{p} {FilterAttributes}").Where(l => !present.Contains(l)).ToList();
        if (lines.Count == 0)
        {
            if (existing != original)
            {
                File.WriteAllText(path, existing);
            }

            return 0;
        }

        var text = new StringBuilder(existing);
        if (existing.Length > 0 && !existing.EndsWith('\n'))
        {
            text.Append('\n');
        }

        text.Append("# ").Append(comment).Append('\n');
        foreach (var line in lines)
        {
            text.Append(line).Append('\n');
        }

        File.WriteAllText(path, text.ToString());
        return lines.Count;
    }

    /// <exception cref="CliException">The filter is not set up in this clone.</exception>
    public static void EnsureFilterSetUp(GitWorkTree tree)
    {
        if (tree.GetConfig("filter.forest.process") is null)
        {
            throw new CliException("The forest filter is not on in this clone: run 'forest git setup' first.", ExitCodes.Usage);
        }
    }

    /// <summary>
    /// .gitattributes text with eol=lf added to each line that puts files under the forest filter and says nothing of
    /// line endings itself (eol=, -text or binary); returns how many lines changed. Comments and other lines stay.
    /// </summary>
    public static (string Text, int Changed) WithLineEndings(string text)
    {
        var filter = $"filter={GitWorkTree.FilterDriver}";
        var lines = text.Split('\n');
        var changed = 0;
        for (var i = 0; i < lines.Length; i++)
        {
            var body = lines[i].TrimEnd('\r');
            var tokens = body.Split([' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
            if (tokens.Length < 2 || tokens[0].StartsWith('#') || !tokens.Contains(filter)
                || tokens.Skip(1).Any(t => t.StartsWith("eol=", StringComparison.Ordinal) || t is "-text" or "binary"))
            {
                continue;
            }

            lines[i] = body.TrimEnd() + " eol=lf" + lines[i][body.Length..];
            changed++;
        }

        return (string.Join('\n', lines), changed);
    }

    /// <summary>
    /// Of the files under the filter, those git may convert to CRLF in the work tree: .gitattributes gives them
    /// neither eol=lf nor -text, so core.autocrlf decides, and the ciphertext reaches sops with CR.
    /// </summary>
    public static IReadOnlyList<string> WithoutLineEndings(GitWorkTree tree, IReadOnlyList<string> filtered)
    {
        var textUnset = tree.Attribute(filtered, "text").Where(a => a.Value == "unset").Select(a => a.Path).ToHashSet(StringComparer.Ordinal);
        return tree.Attribute(filtered, "eol").Where(a => a.Value != "lf" && !textUnset.Contains(a.Path)).Select(a => a.Path).ToList();
    }

    /// <summary>Notes the files under the filter that .gitattributes does not keep in LF, with what to do.</summary>
    public static void NoteLineEndings(GitWorkTree tree, IReadOnlyList<string> filtered, CliOutput output)
    {
        var exposed = WithoutLineEndings(tree, filtered);
        if (exposed.Count > 0)
        {
            output.Note(
                $"{exposed.Count} secret file(s) have no eol=lf in .gitattributes ({exposed[0]}{(exposed.Count > 1 ? ", …" : "")}): " +
                "with core.autocrlf (Git for Windows) git gives them CRLF, which sops cannot read. Run 'forest secrets sync' " +
                "and commit .gitattributes.");
        }
    }

    /// <summary>
    /// Takes files out from under the filter: drops the line 'forest secrets add' or 'adopt' wrote for a file, and
    /// for a file a pattern covers, adds a line that unsets the filter for it. Puts .gitattributes back when a file is
    /// still under the filter afterwards (a .gitattributes deeper in the tree sets it).
    /// </summary>
    /// <param name="explicitly">
    /// Write the unsetting line for every file, not only for those a pattern covers: the file goes into git as plain
    /// text, and 'secrets check' lets a former sops file through only when .gitattributes says so (ADR-0021 point 7).
    /// </param>
    /// <exception cref="CliException">A file is still under the filter.</exception>
    public static void RemoveAttributes(GitWorkTree tree, IReadOnlyList<string> paths, string comment, bool explicitly = false)
    {
        var path = Path.Combine(tree.Root, Attributes);
        var original = File.Exists(path) ? File.ReadAllText(path) : "";
        var own = paths.SelectMany(p => new[] { $"/{p} {FilterAttributes}", $"/{p} {LegacyFilterAttributes}" }).ToHashSet(StringComparer.Ordinal);
        var lines = original.Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        lines.RemoveAll(l => own.Contains(l.Trim()));
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            text.Append(line).Append('\n');
        }

        File.WriteAllText(path, text.ToString());
        var covered = explicitly ? paths : tree.Filtered(paths);
        if (covered.Count > 0)
        {
            text.Append("# ").Append(comment).Append('\n');
            foreach (var file in covered)
            {
                text.Append('/').Append(file).Append(" -filter -diff\n");
            }

            File.WriteAllText(path, text.ToString());
        }

        var still = tree.Filtered(paths);
        if (still.Count > 0)
        {
            File.WriteAllText(path, original);
            throw new CliException(
                $"{string.Join(", ", still)}: another .gitattributes puts it under the filter; edit that one yourself.", ExitCodes.Failed);
        }
    }

    /// <summary>"prod" or "prod/web": an environment's key, or the own key of one of its stacks (ADR-0012).</summary>
    public static async Task<(string Name, string Recipient)> ResolveKeyAsync(CommandContext context, string target)
    {
        var slash = target.IndexOf('/', StringComparison.Ordinal);
        var environment = await context.Api.ResolveEnvironmentAsync(slash < 0 ? target : target[..slash], null, context.CancellationToken);
        if (slash < 0)
        {
            return (environment.Name!, await SecretsKeys.RecipientAsync(context, environment));
        }

        var stack = await context.Api.FindStackAsync(environment, target[(slash + 1)..], context.CancellationToken);
        return ($"{environment.Name}/{stack.Name}", await SecretsKeys.RecipientAsync(context, environment, stack));
    }

    /// <summary>A path the user typed, relative to the working directory, as a path in the repository.</summary>
    public static string InRepository(GitWorkTree tree, string workingDirectory, string path)
    {
        var relative = Path.GetRelativePath(tree.Root, Path.GetFullPath(path, workingDirectory)).Replace('\\', '/');
        return relative.StartsWith("../", StringComparison.Ordinal) || relative == ".."
            ? throw new CliException($"{path} is outside the repository.", ExitCodes.Usage)
            : relative;
    }
}

/// <summary>
/// <c>forest secrets init</c> (ADR-0021 point 3). Without a .sops.yaml it writes one with a rule per directory that
/// stacks you can see deploy from this repository, plus .gitattributes, and turns the filter on. With one (a fresh
/// clone, or sops files from before), it puts the sops files under the filter, turns it on and only reports rules that
/// disagree with the stacks.
/// </summary>
internal sealed class SecretsInitCommand(string name = "init")
    : ForestCommand(name, "Set secrets up here: .sops.yaml from the stacks that deploy this repository, .gitattributes, the forest filter.")
{
    private readonly Option<string[]> targets = ForOption.Create(
        "Encrypt every file not matched by a --rule for these instead of looking the stacks up: an environment or " +
        "<environment>/<stack>; repeat or separate with commas.",
        "--env", "-e");

    private readonly Option<string[]> rules = new("--rule")
    {
        Description = "Files under a path prefix are for one environment, or one stack with its own key: --rule stacks/prod/=prod, --rule stacks/prod/web/=prod/web. Repeat for each.",
    };

    private readonly Option<string[]> recovery = SecretsRules.RemovedRecoveryOption();

    private readonly Option<string[]> patterns = new("--pattern")
    {
        Description = $"A .gitattributes pattern of files to encrypt; repeat for several. Default: {string.Join(", ", SecretsFiles.DefaultPatterns)}.",
    };

    private readonly Option<bool> force = new("--force") { Description = "Write .sops.yaml again even if there is one." };

    private readonly SelectorOptions selectors = new();

    public override bool NeedsConnection => false;

    public override bool UsesConnectionIfSignedIn => true;

    protected override void Configure(Command command)
    {
        command.Add(targets);
        command.Add(rules);
        command.Add(recovery);
        command.Add(patterns);
        command.Add(force);
        selectors.AddTo(command);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context)
    {
        var tree = GitWorkTree.Open(context.Host.WorkingDirectory);
        SecretsRules.RefuseRecovery(context.Value(recovery));
        var change = selectors.Read(context);
        var written = !File.Exists(SopsConfigEditing.PathIn(tree)) || context.Value(force);
        var recoveryRegistered = true;
        if (written)
        {
            if (!context.HasConnection)
            {
                throw new CliException("Writing .sops.yaml needs the environments' keys: sign in with 'forest login' first.", ExitCodes.Usage);
            }

            recoveryRegistered = await WriteConfigAsync(context, tree, change.IsEmpty ? null : change.ApplyTo(SopsSelectors.All));
        }
        else if ((context.Value(rules) ?? []).Length > 0 || (context.Value(targets) ?? []).Length > 0 || !change.IsEmpty)
        {
            throw new CliException(
                ".sops.yaml exists already: change its rules with 'forest secrets access set', or write it again with --force.", ExitCodes.Usage);
        }

        var added = SecretsFiles.AddAttributes(
            tree,
            written ? (context.Value(patterns) is { Length: > 0 } custom ? custom : SecretsFiles.DefaultPatterns) : [],
            "Secrets the forest git filter keeps encrypted in git (ADR-0010).");
        added += Adopt(tree, context.Output);

        var contextName = context.HasConnection ? context.Connection.ContextName : GitSetupCommand.CurrentContextName(context);
        var refreshed = GitFilterSetup.Apply(tree, contextName, GitFilterSetup.Executable(), context.Output);
        context.Output.Done(
            $"{(written ? "Wrote .sops.yaml and" : "Kept .sops.yaml;")} {added} line(s) of .gitattributes; " +
            $"the forest filter is on ({refreshed.Decrypted} of {refreshed.Total} secret file(s) decrypted).");
        GitSetupCommand.Report(refreshed, context.Output);

        if (!written && context.HasConnection)
        {
            var keys = await AggregatorKeys.LoadAsync(context);
            SecretsRules.NoteDisagreements(SopsConfigEditing.Load(tree), keys.StackDirectories(tree, context.Output.Note), keys, context.Output);
        }

        if (written || added > 0)
        {
            context.Output.Note($"Commit {(written ? ".sops.yaml and " : "")}.gitattributes; files that match them are encrypted when you git add them.");
        }

        if (written && !recoveryRegistered)
        {
            context.Output.Note(
                "No recovery key is registered for these environments, so only the aggregator can decrypt these files: keep its data " +
                "volume backed up, or have an administrator register one ('forest recovery-key add') and run 'forest secrets sync'.");
        }

        return ExitCodes.Ok;
    }

    /// <returns>Whether every rule got at least one recovery key.</returns>
    private async Task<bool> WriteConfigAsync(CommandContext context, GitWorkTree tree, SopsSelectors? selected)
    {
        var config = SopsConfigFile.Parse(SecretsRules.NewConfig);
        var keys = await AggregatorKeys.LoadAsync(context);
        var everyRuleRecoverable = true;
        IReadOnlyList<string> Recovery(IReadOnlyList<string> owners)
        {
            var applying = keys.RecoveryFor(owners).Select(k => k.Recipient!).ToList();
            everyRuleRecoverable &= applying.Count > 0;
            if (applying.Count > 0)
            {
                context.Output.Note($"{string.Join(", ", owners)}: also for {string.Join(", ", applying.Select(keys.Describe))}.");
            }

            return applying;
        }

        foreach (var rule in context.Value(rules) ?? [])
        {
            var (prefix, target) = rule.Split('=', 2) is [var p, var e] && p.Length > 0 && e.Length > 0
                ? (SopsConfigEditing.PathPrefix(p), e)
                : throw new CliException($"--rule {rule}: expected <path prefix>=<environment> or <environment>/<stack>.", ExitCodes.Usage);
            var (name, recipient) = await SecretsFiles.ResolveKeyAsync(context, target);
            config.AddPrefixRule(prefix, [name], [recipient, .. Recovery([name])], selected);
        }

        if (context.Value(targets) is { Length: > 0 } named)
        {
            var (names, recipients) = await SecretsRules.ResolveTargetsAsync(context, named);
            config.AddPrefixRule("", names, [.. recipients, .. Recovery(names)], selected);
            NoteShared(names, "every other file", context.Output);
        }
        else if ((context.Value(rules) ?? []).Length == 0)
        {
            var directories = keys.StackDirectories(tree, context.Output.Note);
            foreach (var directory in directories)
            {
                config.AddPrefixRule(directory.Directory, directory.Owners, [.. directory.Recipients, .. Recovery(directory.Owners)], selected);
                context.Output.Note($"{directory.Label} → {string.Join(", ", directory.Owners)}");
                NoteShared(directory.Owners, directory.Label, context.Output);
            }

            if (directories.Count == 0)
            {
                var environment = await context.Api.ResolveEnvironmentAsync(null, context.Connection.DefaultEnvironment, context.CancellationToken);
                config.AddPrefixRule("", [environment.Name!], [await SecretsKeys.RecipientAsync(context, environment), .. Recovery([environment.Name!])], selected);
                context.Output.Note(
                    $"No stack you can see deploys from this repository (by its remotes), so every file is for '{environment.Name}'. " +
                    "Once the stacks exist: forest secrets access set <directory> --for <environment>[/<stack>].");
            }
        }

        await File.WriteAllTextAsync(SopsConfigEditing.PathIn(tree), config.ToString(), context.CancellationToken);
        return everyRuleRecoverable;
    }

    private static void NoteShared(IReadOnlyList<string> owners, string files, CliOutput output)
    {
        if (owners.Count > 1)
        {
            output.Note(
                $"{files} is encrypted for {string.Join(", ", owners)}: anyone who may deploy one of them can read it. " +
                "Use separate directories or --rule to keep their secrets apart.");
        }
    }

    // The sops files of the repository that are not under the filter yet ('adopt' before ADR-0021).
    private static int Adopt(GitWorkTree tree, CliOutput output)
    {
        var tracked = tree.TrackedFiles();
        var filtered = tree.Filtered(tracked).ToHashSet(StringComparer.Ordinal);
        var encrypted = tracked
            .Where(p => !filtered.Contains(p) && tree.WorkTreeFile(p) is { } content && SopsFiles.IsEncrypted(p, content))
            .ToList();

        var skipped = encrypted.Where(p => p.Any(char.IsWhiteSpace)).ToList();
        foreach (var path in skipped)
        {
            output.Note($"{path}: a name with spaces needs a quoted pattern; add it to .gitattributes yourself.");
        }

        return SecretsFiles.AddAttributes(tree, encrypted.Except(skipped).Select(p => "/" + p), "SOPS files put under the filter by 'forest secrets init' (ADR-0021).");
    }
}

/// <summary>
/// <c>forest secrets protect &lt;path|pattern&gt;…</c> (ADR-0021 point 4): the files are encrypted in git from the next
/// commit. Writes .gitattributes, and a .sops.yaml rule for the stack that deploys them when no rule covers them yet.
/// </summary>
internal sealed class SecretsProtectCommand(string name = "protect")
    : ForestCommand(name, "Keep files encrypted in git: .gitattributes, and a .sops.yaml rule for their stack when none covers them.")
{
    private readonly Argument<string[]> files = new("path") { Description = "Files, or quoted patterns such as 'r2/**/*.env'.", Arity = ArgumentArity.OneOrMore };

    private readonly Option<string[]> targets = ForOption.Create(
        "Who the files are for when no rule covers them: an environment or <environment>/<stack>. Default: the stack that deploys their directory.");

    private readonly SelectorOptions selectors = new();

    public override bool NeedsConnection => false;

    public override bool UsesConnectionIfSignedIn => true;

    protected override void Configure(Command command)
    {
        command.Add(files);
        command.Add(targets);
        selectors.AddTo(command);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context)
    {
        var tree = GitWorkTree.Open(context.Host.WorkingDirectory);
        SecretsFiles.EnsureFilterSetUp(tree);
        var entries = context.Value(files).Select(f => Entry(tree, context.Host.WorkingDirectory, f)).ToList();
        foreach (var (line, _) in entries.Where(e => e.Line.Any(char.IsWhiteSpace)))
        {
            throw new CliException($"{line}: a name with spaces needs a quoted pattern; add it to .gitattributes yourself.", ExitCodes.Usage);
        }

        var change = selectors.Read(context);
        var (config, existed) = SecretsRules.LoadOrNew(tree);
        var named = context.Value(targets) is { Length: > 0 } given ? given : null;
        (IReadOnlyList<string> Names, IReadOnlyList<string> Recipients)? forTargets = named is null ? null : await SecretsRules.ResolveTargetsAsync(RequireConnection(context), named);
        AggregatorKeys? keys = null;
        var rulesAdded = 0;
        foreach (var (_, sample) in entries)
        {
            if (config.RuleFor(sample) is { } rule)
            {
                var refusal = Disagreement(rule, sample, forTargets, change);
                if (refusal is null)
                {
                    continue;
                }

                // A rule wider than the file's directory stays as it is: the directory gets a rule of its own.
                keys ??= forTargets is null ? null : await AggregatorKeys.LoadAsync(RequireConnection(context));
                AddNarrowerRule(tree, config, rule, sample, entries, forTargets, change, keys, refusal, context.Output);
                rulesAdded++;
                continue;
            }

            keys ??= await AggregatorKeys.LoadAsync(RequireConnection(context));
            string prefix;
            IReadOnlyList<string> names;
            IReadOnlyList<string> recipients;
            if (forTargets is { } chosen)
            {
                prefix = sample[..(sample.LastIndexOf('/') + 1)];
                (names, recipients) = chosen;
            }
            else
            {
                var directory = StackDirectory.Containing(keys.StackDirectories(tree, context.Output.Note), sample)
                    ?? throw new CliException($"No stack you can see deploys {sample}: say who it is for with --for <environment>[/<stack>].", ExitCodes.Usage);
                (prefix, names, recipients) = (directory.Directory, directory.Owners, directory.Recipients);
            }

            var recovery = keys.RecoveryFor(names).Select(k => k.Recipient!).ToList();
            config.AddPrefixRule(prefix, names, [.. recipients, .. recovery], change.IsEmpty ? null : change.ApplyTo(SopsSelectors.All));
            if (recovery.Count > 0)
            {
                context.Output.Note($"The new rule is also for {string.Join(", ", recovery.Select(keys.Describe))}.");
            }
            rulesAdded++;
            context.Output.Note($"Files under {(prefix.Length == 0 ? "the repository" : prefix)} are for {string.Join(", ", names)} now: a new rule in .sops.yaml.");
        }

        if (rulesAdded > 0)
        {
            await File.WriteAllTextAsync(SopsConfigEditing.PathIn(tree), config.ToString(), context.CancellationToken);
        }

        var tracked = tree.TrackedFiles();
        var before = tree.Filtered(tracked).ToHashSet(StringComparer.Ordinal);
        var added = SecretsFiles.AddAttributes(tree, entries.Select(e => e.Line), "Protected by 'forest secrets protect' (ADR-0021).");
        var inGit = tree.Filtered(tracked)
            .Where(p => !before.Contains(p) || entries.Any(e => e.Sample == p))
            .Where(p => !SopsFiles.IsEncrypted(p, tree.IndexBlob(p)))
            .ToList();
        foreach (var path in inGit)
        {
            context.Output.Note($"{path} is already in git in plain text: change that secret once the encrypted file is committed.");
        }

        // Stage the tracked ones through the clean filter now, so the next commit has them encrypted.
        tree.Renormalize(inGit);
        var commit = rulesAdded > 0 ? ".gitattributes and .sops.yaml" : ".gitattributes";
        context.Output.Done($"{added} line(s) added to .gitattributes{(rulesAdded > 0 ? $", {rulesAdded} rule(s) to .sops.yaml" : "")}; " +
            $"commit {commit}{(inGit.Count > 0 ? " with the encrypted files" : "")}.");
        if (!existed && rulesAdded == 0)
        {
            context.Output.Note("There is no .sops.yaml: these files cannot be encrypted until there is a rule for them.");
        }

        return ExitCodes.Ok;
    }

    private static CommandContext RequireConnection(CommandContext context) =>
        context.HasConnection
            ? context
            : throw new CliException(
                "No .sops.yaml rule covers these files, and finding who they are for needs the aggregator: sign in with 'forest login'.", ExitCodes.Usage);

    // An existing rule is used as it is when it agrees with --for and the selector flags; otherwise the refusal to show
    // when the file's directory cannot get a rule of its own.
    private static string? Disagreement(SopsConfigFile.Rule rule, string sample, (IReadOnlyList<string> Names, IReadOnlyList<string> Recipients)? forTargets, SelectorChange change)
    {
        var rulePath = SecretsRules.Describe(rule);
        var setCommand = $"forest secrets access set {(rule.PathRegex is null ? "." : rulePath)}";
        if (forTargets is { } chosen && !chosen.Recipients.All(rule.AgeRecipients.Contains))
        {
            return $"{sample} falls under the rule for {rulePath}, which is not for {string.Join(", ", chosen.Names)}; changing it changes every " +
                $"file under it: {setCommand} --for {string.Join(',', chosen.Names)}.";
        }

        if (!change.IsEmpty && !change.ApplyTo(rule.Selectors).SameAs(rule.Selectors))
        {
            return $"{sample} falls under the rule for {rulePath}, which encrypts {rule.Selectors.Describe()}; changing it changes every file " +
                $"under it: {setCommand} with the selector flags.";
        }

        return null;
    }

    // A rule for the file's directory, put before the wider rule it falls under: for the --for targets or the wider rule's
    // keys, with the wider rule's selectors changed by the flags. Refused when the directory has a rule already, is the
    // repository root, or holds protected files the wider rule encrypts now: they would change their keys or selectors.
    private static void AddNarrowerRule(
        GitWorkTree tree,
        SopsConfigFile config,
        SopsConfigFile.Rule wider,
        string sample,
        IReadOnlyList<(string Line, string Sample)> entries,
        (IReadOnlyList<string> Names, IReadOnlyList<string> Recipients)? forTargets,
        SelectorChange change,
        AggregatorKeys? keys,
        string refusal,
        CliOutput output)
    {
        var prefix = sample[..(sample.LastIndexOf('/') + 1)];
        if (prefix.Length == 0 || config.FindPrefixRule(prefix) is not null)
        {
            throw new CliException(refusal, ExitCodes.Usage);
        }

        var protectedFiles = tree.Filtered(tree.TrackedFiles())
            .Where(f => entries.All(e => e.Sample != f))
            .Select(f => (Path: f, Rule: config.RuleFor(f)))
            .ToList();
        var (names, recipients) = forTargets is { } chosen
            ? (chosen.Names, [.. chosen.Recipients, .. keys!.RecoveryFor(chosen.Names).Select(k => k.Recipient!)])
            : (wider.CommentedOwners, wider.AgeRecipients);
        config.AddPrefixRule(prefix, names, recipients, change.ApplyTo(wider.Selectors));
        var moved = protectedFiles.Where(f => !ReferenceEquals(config.RuleFor(f.Path), f.Rule)).Select(f => f.Path).ToList();
        if (moved.Count > 0)
        {
            throw new CliException(
                $"{refusal} A rule of its own for {prefix} would also take {string.Join(", ", moved.Take(3))}" +
                $"{(moved.Count > 3 ? $" and {moved.Count - 3} more" : "")}: forest secrets access set {prefix} --for <environment> " +
                "with the selector flags encrypts them again for it.",
                ExitCodes.Usage);
        }

        var rule = config.FindPrefixRule(prefix)!;
        output.Note(
            $"{sample} falls under the rule for {SecretsRules.Describe(wider)}, which stays as it is: files under {prefix} have a rule of their own now " +
            $"({(names.Count > 0 ? $"for {string.Join(", ", names)}, " : "")}encrypts {rule.Selectors.Describe()}).");
    }

    // A file as a '/path' line and itself; a pattern as a line and a path it would match, for finding its rule.
    private static (string Line, string Sample) Entry(GitWorkTree tree, string workingDirectory, string argument)
    {
        if (argument.IndexOfAny(['*', '?', '[']) < 0)
        {
            var path = SecretsFiles.InRepository(tree, workingDirectory, argument);
            return ("/" + path, path);
        }

        var segments = argument.Replace('\\', '/').Split('/');
        var literal = segments.TakeWhile(s => s.IndexOfAny(['*', '?', '[']) < 0).Count();
        var directory = literal == 0 ? "" : SecretsFiles.InRepository(tree, workingDirectory, string.Join('/', segments[..literal]));
        directory = directory is "." or "" ? "" : directory + "/";
        var rest = string.Join('/', segments[literal..]);
        var sample = System.Text.RegularExpressions.Regex.Replace(rest.Replace("**/", "", StringComparison.Ordinal), @"\[[^\]]*\]|[*?]", "x");
        return ($"/{directory}{rest}", directory + sample);
    }
}

/// <summary>
/// <c>forest secrets unprotect &lt;file&gt;…</c>: takes files out from under the filter. By default git keeps them as the
/// sops files they are, and the clone gets the ciphertext back (edit them with sops from now on); with
/// <c>--plain</c> the decrypted text is staged for the next commit, for a file that turned out to be no secret.
/// .sops.yaml stays: its rule may serve other files.
/// </summary>
internal sealed class SecretsUnprotectCommand(string name = "unprotect")
    : ForestCommand(name, "Take files out from under the forest filter: kept encrypted in git, or with --plain committed as plain text.")
{
    private readonly Argument<string[]> files = new("file") { Description = "Files under the filter.", Arity = ArgumentArity.OneOrMore };

    private readonly Option<bool> plain = new("--plain") { Description = "Stage the decrypted text: the file is no secret any more (needs --yes)." };

    private readonly Option<bool> yes = Confirmation.Option();

    public override bool NeedsConnection => false;

    protected override void Configure(Command command)
    {
        command.Add(files);
        command.Add(plain);
        command.Add(yes);
    }

    protected override Task<int> ExecuteAsync(CommandContext context)
    {
        var tree = GitWorkTree.Open(context.Host.WorkingDirectory);
        var paths = context.Value(files).Select(f => SecretsFiles.InRepository(tree, context.Host.WorkingDirectory, f)).Distinct().ToList();
        var notFiltered = paths.Except(tree.Filtered(paths)).ToList();
        if (notFiltered.Count > 0)
        {
            throw new CliException($"Not under filter=forest: {string.Join(", ", notFiltered)}.", ExitCodes.Usage);
        }

        var tracked = tree.TrackedFiles().ToHashSet(StringComparer.Ordinal);
        var asPlain = context.Value(plain);
        if (asPlain)
        {
            Confirmation.Require(context, yes, $"commit {string.Join(", ", paths)} as plain text that anyone who can read the repository sees");
            var encrypted = paths.Where(p => tree.WorkTreeFile(p) is not { } content || SopsFiles.IsEncrypted(p, content)).ToList();
            if (encrypted.Count > 0)
            {
                throw new CliException($"Not decrypted in this clone, so there is no plain text to commit: {string.Join(", ", encrypted)}.", ExitCodes.Failed);
            }
        }
        else
        {
            var untracked = paths.Where(p => !tracked.Contains(p)).ToList();
            if (untracked.Count > 0)
            {
                throw new CliException(
                    $"Not in git yet, so there is no encrypted file to keep: {string.Join(", ", untracked)}. Delete it, or use --plain.", ExitCodes.Usage);
            }

            var plainInGit = paths.Where(p => !SopsFiles.IsEncrypted(p, tree.IndexBlob(p))).ToList();
            if (plainInGit.Count > 0)
            {
                throw new CliException(
                    $"Plain text in git already, so there is no encrypted file to keep: {string.Join(", ", plainInGit)}. Use --plain.", ExitCodes.Usage);
            }

            // Checked while the filter still applies: the plain text is about to be replaced by what git has.
            var changed = paths.Where(p => !tree.IsUnmodified(p)).ToList();
            if (changed.Count > 0)
            {
                throw new CliException(
                    $"Changed and not committed: {string.Join(", ", changed)}. Commit or discard the changes first.", ExitCodes.Failed);
            }
        }

        SecretsFiles.RemoveAttributes(tree, paths, "Taken out from under the filter by 'forest secrets unprotect' (ADR-0021).", explicitly: asPlain);
        var cache = FilterCache.Open(tree.GitDirectory);
        cache.Forget(paths);
        cache.Save();
        var inGit = paths.Where(tracked.Contains).ToList();
        if (asPlain)
        {
            tree.Stage(paths);
            context.Output.Done($"{paths.Count} file(s) staged as plain text; commit them with .gitattributes.");
            if (inGit.Count > 0)
            {
                context.Output.Note("The encrypted versions stay in the history; anyone with an environment key of theirs can still read them.");
            }
        }
        else
        {
            _ = tree.CheckOutAgain(inGit);
            context.Output.Done($"{paths.Count} file(s) are sops files outside the filter now; commit .gitattributes.");
            context.Output.Note("They are encrypted in this clone too: edit them with sops, which needs an age key of your own among their recipients.");
        }

        NoteUnusedRules(tree, paths, context.Output);
        return Task.FromResult(ExitCodes.Ok);
    }

    private static void NoteUnusedRules(GitWorkTree tree, IReadOnlyList<string> paths, CliOutput output)
    {
        if (!File.Exists(SopsConfigEditing.PathIn(tree)))
        {
            return;
        }

        SopsConfigFile config;
        try
        {
            config = SopsConfigEditing.Load(tree);
        }
        catch (CliException)
        {
            return;
        }

        var protectedFiles = tree.Filtered(tree.TrackedFiles());
        foreach (var rule in paths.Select(config.RuleFor).OfType<SopsConfigFile.Rule>().Distinct())
        {
            if (SecretsRules.FilesOf(config, rule, protectedFiles).Count == 0)
            {
                var path = rule.PathRegex is null ? "." : SecretsRules.Describe(rule);
                output.Note($"No protected file is left under the rule for {SecretsRules.Describe(rule)}: 'forest secrets access remove {path}' if nothing else needs it.");
            }
        }
    }
}

/// <summary>
/// <c>forest secrets check</c>: fails when a file under the filter is in plain text in the index, i.e. would be
/// committed or was committed without the filter, and when a file that was a sops file at a base commit is plain text
/// now while .gitattributes does not say it is no secret any more (its filter line removed by hand, ADR-0021 point 7).
/// The pre-commit hook runs it with <c>--staged</c>; CI with <c>--since</c> the base branch.
/// </summary>
internal sealed class SecretsCheckCommand() : ForestCommand("check", "Fail if a secret file would be or is in git in plain text (for hooks and CI).")
{
    private readonly Option<bool> staged = new("--staged") { Description = "Only the files staged for the next commit." };

    private readonly Option<string> since = new("--since")
    {
        Description = "The commit to compare with for secret files taken out of the filter by hand, e.g. origin/main in CI. Default: HEAD.",
    };

    public override bool NeedsConnection => false;

    protected override void Configure(Command command)
    {
        command.Add(staged);
        command.Add(since);
    }

    protected override Task<int> ExecuteAsync(CommandContext context)
    {
        var tree = GitWorkTree.Open(context.Host.WorkingDirectory);
        var filtered = tree.Filtered(context.Value(staged) ? tree.StagedFiles() : tree.TrackedFiles());
        var blobs = filtered.ToDictionary(p => p, tree.IndexBlob, StringComparer.Ordinal);
        var plain = filtered.Where(p => !SopsFiles.IsEncrypted(p, blobs[p])).ToList();
        var crlf = filtered.Except(plain).Where(p => SopsFiles.HasCrLf(blobs[p])).ToList();
        var dropped = DroppedFromFilter(tree, context.Value(since));
        SecretsFiles.NoteLineEndings(tree, filtered, context.Output);
        if (plain.Count == 0 && crlf.Count == 0 && dropped.Count == 0)
        {
            context.Output.Done($"{filtered.Count} secret file(s) checked: all encrypted.");
            return Task.FromResult(ExitCodes.Ok);
        }

        foreach (var path in dropped)
        {
            context.Output.Note($"forest: {path} was a sops file and is plain text now, but .gitattributes does not say it is no secret any more.");
        }

        foreach (var path in plain)
        {
            context.Output.Note($"forest: {path} is under filter=forest but not encrypted in git.");
        }

        foreach (var path in crlf)
        {
            context.Output.Note($"forest: {path} is encrypted in git with CRLF line endings, which sops cannot read.");
        }

        var problems = new List<string>();
        if (plain.Count > 0)
        {
            problems.Add(
                $"{plain.Count} secret file(s) in plain text. Turn the filter on ('forest git setup'), then 'git add --renormalize' them; " +
                "a secret that was ever committed in plain text must be changed.");
        }

        if (crlf.Count > 0)
        {
            problems.Add($"{crlf.Count} secret file(s) with CRLF line endings. Run 'forest secrets sync' and commit.");
        }

        if (dropped.Count > 0)
        {
            problems.Add(
                $"{dropped.Count} secret file(s) taken out of the filter by hand while decrypted. Put their .gitattributes line back and " +
                "unstage them; for a file that is no secret any more, then run 'forest secrets unprotect --plain --yes <file>'.");
        }

        throw new CliException(string.Join(' ', problems));
    }

    // Files outside the filter whose filter attribute is merely unspecified (an explicit -filter is a decision: what
    // 'unprotect --plain' writes), that are plain text in the index and were sops files at the base commit.
    private static IReadOnlyList<string> DroppedFromFilter(GitWorkTree tree, string? since)
    {
        var commit = tree.Commit(since ?? "HEAD");
        if (commit is null)
        {
            return since is null ? [] : throw new CliException($"--since {since}: no such commit here.", ExitCodes.Usage);
        }

        var changed = tree.StagedSince(commit);
        return tree.Attribute(changed, "filter")
            .Where(a => a.Value == "unspecified")
            .Select(a => a.Path)
            .Where(p => tree.BlobAt(commit, p) is { } before && SopsFiles.IsEncrypted(p, before) && !SopsFiles.IsEncrypted(p, tree.IndexBlob(p)))
            .ToList();
    }
}

/// <summary>
/// <c>forest secrets status</c>: each file under the filter, whether it is decrypted here and encrypted in git, who
/// can read it (of the keys you can see), and whether it is up to date with its rule (ADR-0021 point 7).
/// </summary>
internal sealed class SecretsStatusCommand() : ForestCommand("status", "Show the secret files: decrypted here, encrypted in git, who can read them, up to date with .sops.yaml.")
{
    protected override async Task<int> ExecuteAsync(CommandContext context)
    {
        var tree = GitWorkTree.Open(context.Host.WorkingDirectory);
        var keys = await AggregatorKeys.LoadAsync(context);
        SopsConfigFile? config = null;
        if (File.Exists(SopsConfigEditing.PathIn(tree)))
        {
            try
            {
                config = SopsConfigEditing.Load(tree);
            }
            catch (CliException exception)
            {
                context.Output.Note($"{exception.Message} Whether files are up to date is not shown.");
            }
        }

        var tracked = tree.TrackedFiles();
        var files = new List<SecretFileStatus>();
        foreach (var path in tree.Filtered(tracked))
        {
            var inGit = tree.IndexBlob(path);
            var encryptedInGit = SopsFiles.IsEncrypted(path, inGit);
            var recipients = encryptedInGit ? SopsFiles.MetadataRecipients(inGit) : new HashSet<string>();
            var workTree = tree.WorkTreeFile(path) switch
            {
                null => "missing",
                var content when SopsFiles.IsEncrypted(path, content) => "encrypted",
                _ => "decrypted",
            };
            var upToDate = !encryptedInGit || config is null ? "-" : SecretsRules.Staleness(config, path, inGit) is { } reason ? $"no ({reason})" : "yes";
            files.Add(new SecretFileStatus(
                path, workTree, encryptedInGit, keys.Owners(recipients), keys.OtherCount(recipients),
                encryptedInGit && SopsMetadata.Selectors(path, inGit).IsPartial, upToDate));
        }

        if (context.Output.IsJson)
        {
            await context.Output.Out.WriteLineAsync(JsonSerializer.Serialize(files, SecretsJsonContext.Default.ListSecretFileStatus));
            return ExitCodes.Ok;
        }

        if (files.Count == 0)
        {
            context.Output.Note("No files are under filter=forest; see 'forest secrets init' or 'forest secrets protect'.");
        }
        else
        {
            var table = new Table("FILE", "HERE", "IN GIT", "READABLE BY", "UP TO DATE");
            foreach (var file in files)
            {
                var others = file.OtherRecipients > 0 ? $"+{file.OtherRecipients} other key(s)" : null;
                table.AddRow(
                    file.Path,
                    file.WorkTree,
                    !file.EncryptedInGit ? "PLAIN TEXT" : file.Partial ? "partial" : "encrypted",
                    string.Join(", ", file.Environments.Append(others).OfType<string>()),
                    file.UpToDate);
            }

            table.Render(context.Output.Out);
        }

        foreach (var file in files.Where(f => f.Environments.Count > 1))
        {
            context.Output.Note($"{file.Path} is encrypted for several environments or stacks: anyone who may deploy one of them can read it.");
        }

        foreach (var file in files.Where(f => f.EncryptedInGit && f.Environments.Count == 0))
        {
            context.Output.Note($"{file.Path} is for no environment you can see: the aggregator will not decrypt it for you or deploy it.");
        }

        if (files.Any(f => f.UpToDate.StartsWith("no", StringComparison.Ordinal)))
        {
            context.Output.Note("Files not up to date are encrypted in git for other keys or selectors than their rule's: run 'forest secrets sync'.");
        }

        foreach (var file in files.Where(f => f.EncryptedInGit && SopsFiles.HasCrLf(tree.IndexBlob(f.Path))))
        {
            context.Output.Note($"{file.Path} is encrypted in git with CRLF line endings, which sops cannot read: run 'forest secrets sync'.");
        }

        foreach (var file in files.Where(f => f.WorkTree == "encrypted" && SopsFiles.HasCrLf(tree.WorkTreeFile(f.Path)!)))
        {
            context.Output.Note($"{file.Path} has CRLF line endings in this clone, which sops cannot read: run 'forest secrets sync'.");
        }

        var filtered = files.Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        var outside = tracked.Where(p => !filtered.Contains(p) && SopsFiles.IsEncrypted(p, tree.IndexBlob(p))).ToList();
        if (outside.Count > 0)
        {
            context.Output.Note($"{outside.Count} sops file(s) are not under the filter ({outside[0]}{(outside.Count > 1 ? ", …" : "")}): 'forest secrets init' puts them under it.");
        }

        SecretsFiles.NoteLineEndings(tree, files.Select(f => f.Path).ToList(), context.Output);
        return files.Any(f => !f.EncryptedInGit) ? ExitCodes.Failed : ExitCodes.Ok;
    }
}

/// <param name="WorkTree">decrypted, encrypted (no access here) or missing.</param>
/// <param name="Environments">Environments and stacks you can see whose keys are recipients.</param>
/// <param name="OtherRecipients">Recipients that are no key of a visible environment: personal or recovery keys.</param>
/// <param name="Partial">Some values are plain in git (ADR-0021 point 6a).</param>
/// <param name="UpToDate">yes, "no (keys)", "no (selectors)", "no (no rule)", or "-" when not encrypted or there is no readable .sops.yaml.</param>
internal sealed record SecretFileStatus(
    string Path, string WorkTree, bool EncryptedInGit, IReadOnlyList<string> Environments, int OtherRecipients, bool Partial, string UpToDate);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(List<SecretFileStatus>))]
internal sealed partial class SecretsJsonContext : JsonSerializerContext;

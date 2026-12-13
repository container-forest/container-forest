using System.Text;
using System.Text.RegularExpressions;

namespace ContainerForest.Cli.Secrets;

/// <summary>
/// The creation rules of a .sops.yaml, edited as lines: the CLI has no YAML library (NativeAOT), and a rule it does not
/// change keeps its text, comments included. It understands the block list 'forest secrets init' writes and the usual
/// hand-written form of it; anything else is refused rather than rewritten.
/// </summary>
internal sealed partial class SopsConfigFile
{
    private readonly List<string> header;
    private readonly List<Rule> rules;
    private readonly List<string> trailer;

    private SopsConfigFile(List<string> header, List<Rule> rules, List<string> trailer)
    {
        this.header = header;
        this.rules = rules;
        this.trailer = trailer;
    }

    /// <summary>The rules in file order; sops takes the first whose path_regex matches.</summary>
    public IReadOnlyList<Rule> Rules => rules;

    /// <exception cref="CliException">The file is not in a form these commands can edit.</exception>
    public static SopsConfigFile Parse(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        var start = lines.FindIndex(l => CreationRules().IsMatch(l));
        if (start < 0)
        {
            throw Unsupported("there is no 'creation_rules:' list");
        }

        var header = lines[..(start + 1)];
        var rules = new List<Rule>();
        var pending = new List<string>();
        string? indent = null;
        var end = lines.Count;
        for (var i = start + 1; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#'))
            {
                // A comment or blank line belongs to the rule after it ('# environment prod' that init writes).
                pending.Add(line);
                continue;
            }

            if (!char.IsWhiteSpace(line[0]) && !line.StartsWith("- ", StringComparison.Ordinal))
            {
                end = i;
                break;
            }

            var item = ListItem().Match(line);
            if (item.Success && (indent is null || item.Groups["indent"].Value == indent))
            {
                indent = item.Groups["indent"].Value;
                rules.Add(new Rule([.. pending, line]));
                pending.Clear();
            }
            else if (rules.Count > 0 && line.Length > indent!.Length + 2 && line[..(indent.Length + 2)].Trim().Length == 0)
            {
                rules[^1].Lines.AddRange(pending);
                rules[^1].Lines.Add(line);
                pending.Clear();
            }
            else
            {
                throw Unsupported($"line {i + 1} is not part of a creation rule this command understands");
            }
        }

        foreach (var rule in rules)
        {
            rule.Read(indent!);
        }

        return new SopsConfigFile(header, rules, [.. pending, .. lines[end..]]);
    }

    /// <summary>
    /// A rule for files under a path prefix, written the way 'forest secrets init' writes it, inserted before the first
    /// rule that also matches files under the prefix or files of which would match it: otherwise one would shadow the
    /// other.
    /// </summary>
    /// <param name="prefix">The path prefix; empty for a rule without path_regex, which goes last and takes every other file.</param>
    /// <param name="selectors">Which values to encrypt (ADR-0021 point 6a); null for all of them.</param>
    /// <returns>The position it took.</returns>
    /// <exception cref="CliException">There is a rule for this prefix already.</exception>
    public int AddPrefixRule(string prefix, IReadOnlyList<string> environmentNames, IReadOnlyList<string> recipients, SopsSelectors? selectors = null)
    {
        prefix = prefix.TrimStart('/');
        if (prefix.Contains('\\', StringComparison.Ordinal) || prefix.Split('/').Any(s => s is "." or ".."))
        {
            // git names files without them, and sops matches path_regex against those names: such a rule would match nothing.
            throw new CliException($"{prefix}: a path prefix has no '.' or '..' segments and no backslashes.", ExitCodes.Usage);
        }

        if (FindPrefixRule(prefix) is not null)
        {
            throw new CliException($"There is a rule for {Describe(prefix)} already; remove it first.", ExitCodes.Usage);
        }

        var pathRegex = prefix.Length == 0 ? null : PrefixRegex(prefix);
        var position = pathRegex is null ? rules.Count : rules.FindIndex(r => r.Overlaps(prefix));
        position = position < 0 ? rules.Count : position;
        var indent = rules.FirstOrDefault()?.Indent ?? "  ";
        var rule = new Rule([.. RuleLines(pathRegex, environmentNames, recipients, indent)]);
        rule.Read(indent);
        if (selectors is not null)
        {
            rule.SetSelectors(selectors);
        }

        rules.Insert(position, rule);
        return position;
    }

    /// <summary>The rule for a path prefix as <see cref="AddPrefixRule"/> writes it; for an empty prefix, the rule without path_regex.</summary>
    public Rule? FindPrefixRule(string prefix)
    {
        prefix = prefix.TrimStart('/');
        var pathRegex = prefix.Length == 0 ? null : PrefixRegex(prefix);
        return rules.Find(r => r.PathRegex == pathRegex);
    }

    /// <exception cref="CliException">No rule is for this prefix.</exception>
    public Rule RemovePrefixRule(string prefix)
    {
        var rule = FindPrefixRule(prefix)
            ?? throw new CliException($"No rule in .sops.yaml is for {Describe(prefix.TrimStart('/'))}.", ExitCodes.Usage);
        rules.Remove(rule);
        return rule;
    }

    public void Remove(Rule rule) => rules.Remove(rule);

    /// <summary>The rule sops uses for a file: the first whose path_regex matches its path from the repository root.</summary>
    /// <exception cref="CliException">A path_regex is not a valid regular expression.</exception>
    public Rule? RuleFor(string path)
    {
        foreach (var rule in rules)
        {
            try
            {
                if (rule.PathRegex is null || Regex.IsMatch(path, rule.PathRegex, RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1)))
                {
                    return rule;
                }
            }
            catch (ArgumentException)
            {
                throw new CliException($".sops.yaml: path_regex '{rule.PathRegex}' is not a regular expression the CLI can read.", ExitCodes.Failed);
            }
        }

        return null;
    }

    private static string Describe(string prefix) => prefix.Length == 0 ? "every other file" : prefix;

    public override string ToString()
    {
        var text = new StringBuilder();
        foreach (var line in header.Concat(rules.SelectMany(r => r.Lines)).Concat(trailer))
        {
            text.Append(line).Append('\n');
        }

        return text.ToString();
    }

    /// <summary>The lines of a rule as 'forest secrets init' writes them: a comment naming the environments, then the rule.</summary>
    public static IEnumerable<string> RuleLines(string? pathRegex, IReadOnlyList<string> environmentNames, IReadOnlyList<string> recipients, string indent = "  ")
    {
        if (environmentNames.Count > 0)
        {
            yield return $"{indent}# {(environmentNames.Count == 1 ? "environment" : "environments")} {string.Join(", ", environmentNames)}";
        }

        var age = $"age: {string.Join(',', recipients.Distinct())}";
        if (pathRegex is null)
        {
            yield return $"{indent}- {age}";
        }
        else
        {
            yield return $"{indent}- path_regex: '{pathRegex.Replace("'", "''", StringComparison.Ordinal)}'";
            yield return $"{indent}  {age}";
        }
    }

    /// <summary>The path_regex of a prefix rule: anchored, with only the metacharacters escaped.</summary>
    public static string PrefixRegex(string prefix)
    {
        // RE2, which sops uses, accepts a backslash only before punctuation; escape just the metacharacters.
        var escaped = new StringBuilder("^");
        foreach (var c in prefix.TrimStart('/'))
        {
            if (@"\.+*?()|[]{}^$".Contains(c, StringComparison.Ordinal))
            {
                escaped.Append('\\');
            }

            escaped.Append(c);
        }

        return escaped.ToString();
    }

    private static CliException Unsupported(string reason) =>
        new($".sops.yaml: {reason}; edit it yourself.", ExitCodes.Failed);

    [GeneratedRegex(@"^creation_rules:\s*(#.*)?$")]
    private static partial Regex CreationRules();

    [GeneratedRegex(@"^(?<indent>[ ]*)- \S")]
    private static partial Regex ListItem();

    [GeneratedRegex(@"^\s*(-\s+)?(?<key>[a-z_]+):\s*(?<value>.*?)\s*$")]
    private static partial Regex KeyValue();

    /// <summary>One creation rule: its lines as they are in the file, and what the commands need to know of it.</summary>
    internal sealed class Rule(List<string> lines)
    {
        private static readonly string[] SampleFiles = ["file", ".env", "app.env", "secrets/file", "app/.env", "values.yaml", "config.json"];

        public List<string> Lines { get; } = lines;

        /// <summary>null: the rule matches every file.</summary>
        public string? PathRegex { get; private set; }

        public IReadOnlyList<string> AgeRecipients { get; private set; } = [];

        /// <summary>Which values the rule encrypts (ADR-0021 point 6a).</summary>
        public SopsSelectors Selectors { get; private set; } = SopsSelectors.All;

        /// <summary>Key types other than age (pgp, kms, …): the aggregator refuses to encrypt with such a rule.</summary>
        public IReadOnlyList<string> OtherKeyTypes { get; private set; } = [];

        public string Indent { get; private set; } = "  ";

        /// <summary>The environments and stacks the "# environment" comment init writes names; empty without one.</summary>
        public IReadOnlyList<string> CommentedOwners
        {
            get
            {
                var item = Lines.FindIndex(l => ListItem().IsMatch(l));
                var comment = Lines.Take(item < 0 ? Lines.Count : item)
                    .Select(l => l.Trim())
                    .LastOrDefault(l => l.StartsWith("# environment", StringComparison.Ordinal));
                if (comment is null)
                {
                    return [];
                }

                var names = comment.StartsWith("# environments ", StringComparison.Ordinal) ? comment["# environments ".Length..]
                    : comment.StartsWith("# environment ", StringComparison.Ordinal) ? comment["# environment ".Length..]
                    : "";
                return names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            }
        }

        /// <summary>
        /// Whether this rule could take files under the prefix, or files under the prefix rule could take some of its
        /// files: then their order decides, and the narrower one has to come first.
        /// </summary>
        public bool Overlaps(string prefix)
        {
            if (PathRegex is null)
            {
                return true;
            }

            var other = AsPrefix(PathRegex);
            if (other is not null)
            {
                return prefix.StartsWith(other, StringComparison.Ordinal) || other.StartsWith(prefix, StringComparison.Ordinal);
            }

            try
            {
                // Whether a regex can match some path under the prefix is not decidable cheaply: try the usual secret files.
                return SampleFiles.Any(f => Regex.IsMatch(prefix + f, PathRegex, RegexOptions.NonBacktracking, TimeSpan.FromSeconds(1)));
            }
            catch (ArgumentException)
            {
                return true;
            }
        }

        public void Read(string indent)
        {
            Indent = indent;
            var values = new List<(string Key, int Column, List<string> Parts)>();
            foreach (var line in Lines.Where(l => l.Trim().Length > 0 && !l.TrimStart().StartsWith('#')))
            {
                var column = line.Length - line.TrimStart().Length;
                if (values.Count > 0 && column > values[^1].Column)
                {
                    // A deeper line continues the value above: a multi-line or block scalar (age: >-), or the
                    // nested lists of key_groups, which only their key type is needed of.
                    if (values[^1].Key is "age" or "path_regex" && line.TrimStart().StartsWith("- ", StringComparison.Ordinal))
                    {
                        throw Unsupported($"{values[^1].Key} as a list is not a value sops reads");
                    }

                    values[^1].Parts.Add(WithoutComment(line.Trim()));
                    continue;
                }

                var match = KeyValue().Match(line);
                if (!match.Success)
                {
                    throw Unsupported($"'{line.Trim()}' is not a key this command understands");
                }

                var value = WithoutComment(match.Groups["value"].Value);
                values.Add((match.Groups["key"].Value, match.Groups["key"].Index, IsBlockIndicator(value) ? [] : [value]));
            }

            Selectors = SopsSelectors.From(values.Select(v => KeyValuePair.Create(v.Key, Unquote(string.Join(' ', v.Parts)))));
            foreach (var (key, _, parts) in values)
            {
                // Folded the way YAML folds a plain or '>' scalar; recipients are split on commas and trimmed anyway.
                var value = Unquote(string.Join(' ', parts));
                switch (key)
                {
                    case "path_regex":
                        PathRegex = value;
                        break;
                    case "age":
                        AgeRecipients = value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                        break;
                }
            }

            OtherKeyTypes = values.Select(v => v.Key)
                .Where(k => k is "pgp" or "kms" or "gcp_kms" or "azure_keyvault" or "hc_vault_transit_uri" or "key_groups")
                .ToList();
        }

        /// <summary>
        /// Gives the rule these age recipients, rewriting only its age value (and the "# environment" comment init
        /// writes): its selectors, other keys and comments stay as they are.
        /// </summary>
        public void SetAge(IReadOnlyList<string> recipients, IReadOnlyList<string> ownerNames)
        {
            SetValue("age", string.Join(',', recipients.Distinct()));
            var comment = Lines.FindIndex(l => l.TrimStart().StartsWith("# environment", StringComparison.Ordinal));
            var item = Lines.FindIndex(l => ListItem().IsMatch(l));
            if (comment >= 0 && comment < item && ownerNames.Count > 0)
            {
                Lines[comment] = $"{Indent}# {(ownerNames.Count == 1 ? "environment" : "environments")} {string.Join(", ", ownerNames)}";
            }

            Read(Indent);
        }

        /// <summary>Writes these selectors into the rule, removing the selectors it had.</summary>
        public void SetSelectors(SopsSelectors selectors)
        {
            foreach (var key in SopsSelectors.Keys)
            {
                if (selectors.Values.TryGetValue(key, out var value))
                {
                    SetValue(key, Quote(value));
                }
                else
                {
                    RemoveKey(key);
                }
            }

            if (selectors.MacOnlyEncrypted)
            {
                SetValue(SopsSelectors.MacOnlyKey, "true");
            }
            else
            {
                RemoveKey(SopsSelectors.MacOnlyKey);
            }

            Read(Indent);
        }

        private void SetValue(string key, string value)
        {
            var keys = KeyRanges();
            var existing = keys.FindIndex(k => k.Key == key);
            if (existing >= 0)
            {
                var (_, start, end, column) = keys[existing];
                var lead = Lines[start][..column];
                Lines.RemoveRange(start, end - start);
                Lines.Insert(start, $"{lead}{key}: {value}");
            }
            else
            {
                Lines.Insert(keys[^1].End, $"{new string(' ', keys[0].Column)}{key}: {value}");
            }

            Read(Indent);
        }

        private void RemoveKey(string key)
        {
            var keys = KeyRanges();
            var existing = keys.FindIndex(k => k.Key == key);
            if (existing < 0)
            {
                return;
            }

            var (_, start, end, column) = keys[existing];
            if (Lines[start].TrimStart().StartsWith("- ", StringComparison.Ordinal))
            {
                // The list item's dash moves to the next key of the rule.
                var next = existing + 1 < keys.Count ? keys[existing + 1] : throw Unsupported($"the rule has no key besides {key}");
                Lines[next.Start] = Lines[start][..column] + Lines[next.Start][column..];
            }

            Lines.RemoveRange(start, end - start);
            Read(Indent);
        }

        // The rule's keys: the line each starts on, the line after its last continuation line, and the column of the key.
        private List<(string Key, int Start, int End, int Column)> KeyRanges()
        {
            var keys = new List<(string Key, int Start, int End, int Column)>();
            for (var i = 0; i < Lines.Count; i++)
            {
                var line = Lines[i];
                if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#'))
                {
                    continue;
                }

                var column = line.Length - line.TrimStart().Length;
                if (keys.Count > 0 && column > keys[^1].Column)
                {
                    keys[^1] = keys[^1] with { End = i + 1 };
                    continue;
                }

                var match = KeyValue().Match(line);
                keys.Add((match.Groups["key"].Value, i, i + 1, match.Groups["key"].Index));
            }

            return keys;
        }

        private static string Quote(string value) => $"'{value.Replace("'", "''", StringComparison.Ordinal)}'";

        private static bool IsBlockIndicator(string value) => value is ">" or ">-" or ">+" or "|" or "|-" or "|+";

        /// <summary>The prefix of a path_regex 'forest secrets init' or 'rule add' wrote; null for any other regex.</summary>
        public static string? AsPrefix(string pathRegex)
        {
            if (!pathRegex.StartsWith('^'))
            {
                return null;
            }

            var prefix = new StringBuilder();
            for (var i = 1; i < pathRegex.Length; i++)
            {
                var c = pathRegex[i];
                if (c == '\\' && i + 1 < pathRegex.Length && @"\.+*?()|[]{}^$".Contains(pathRegex[i + 1], StringComparison.Ordinal))
                {
                    prefix.Append(pathRegex[++i]);
                }
                else if (@"\.+*?()|[]{}^$".Contains(c, StringComparison.Ordinal))
                {
                    return null;
                }
                else
                {
                    prefix.Append(c);
                }
            }

            return prefix.ToString();
        }

        // A '#' after a space starts a comment, except inside a quoted value.
        private static string WithoutComment(string value)
        {
            var at = value.IndexOf(" #", StringComparison.Ordinal);
            return value.StartsWith('\'') || value.StartsWith('"') || at < 0 ? value : value[..at].TrimEnd();
        }

        private static string Unquote(string value) => value switch
        {
            ['\'', .. var inner, '\''] => inner.Replace("''", "'", StringComparison.Ordinal),
            ['"', .. var inner, '"'] => inner.Replace("\\\\", "\\", StringComparison.Ordinal),
            _ => value,
        };
    }
}

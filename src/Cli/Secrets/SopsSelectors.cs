using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ContainerForest.Cli.Secrets;

/// <summary>
/// Which values of a file sops encrypts (ADR-0021 point 6a): at most one of the six selectors, and whether the MAC
/// covers only the encrypted values. A .sops.yaml rule has them, and sops copies them into each file's metadata, so a
/// file is out of date when its selectors differ from its rule's.
/// </summary>
/// <param name="Values">Selector key (encrypted_regex, …) → value; a missing or empty one is sops' default.</param>
internal sealed record SopsSelectors(IReadOnlyDictionary<string, string> Values, bool MacOnlyEncrypted)
{
    public const string MacOnlyKey = "mac_only_encrypted";

    // sops writes this into the metadata of a file encrypted without a selector: its default, the same as none.
    private const string DefaultUnencryptedSuffix = "_unencrypted";

    /// <summary>The selectors in the order sops lists them; a rule may have only one.</summary>
    public static readonly string[] Keys =
    [
        "encrypted_regex", "unencrypted_regex", "encrypted_suffix", "unencrypted_suffix",
        "encrypted_comment_regex", "unencrypted_comment_regex",
    ];

    /// <summary>Everything encrypted, with the MAC over the whole file: sops' default.</summary>
    public static readonly SopsSelectors All = new(new Dictionary<string, string>(StringComparer.Ordinal), false);

    /// <summary>Some values are left in plain text.</summary>
    public bool IsPartial => Values.Count > 0;

    public static SopsSelectors From(IEnumerable<KeyValuePair<string, string>> values)
    {
        var selectors = new Dictionary<string, string>(StringComparer.Ordinal);
        var macOnly = false;
        foreach (var (key, value) in values)
        {
            if (key == MacOnlyKey)
            {
                macOnly = bool.TryParse(value, out var flag) && flag;
            }
            else if (Keys.Contains(key) && value.Length > 0 && !(key == "unencrypted_suffix" && value == DefaultUnencryptedSuffix))
            {
                selectors[key] = value;
            }
        }

        return new SopsSelectors(selectors, macOnly);
    }

    public bool SameAs(SopsSelectors other) =>
        MacOnlyEncrypted == other.MacOnlyEncrypted
        && Values.Count == other.Values.Count
        && Values.All(v => other.Values.TryGetValue(v.Key, out var value) && value == v.Value);

    /// <summary>"all", or e.g. "encrypted_regex ^pass" and "mac only".</summary>
    public string Describe()
    {
        var parts = Values.Select(v => $"{v.Key} {v.Value}").ToList();
        if (MacOnlyEncrypted)
        {
            parts.Add("mac only");
        }

        return parts.Count == 0 ? "all" : string.Join(", ", parts);
    }
}

/// <summary>A change of a rule's selectors from the command line.</summary>
/// <param name="Key">The one selector to set, replacing any other; null to keep the rule's.</param>
/// <param name="EncryptAll">Remove every selector and mac_only_encrypted.</param>
internal sealed record SelectorChange(string? Key, string? Value, bool MacOnlyEncrypted, bool EncryptAll)
{
    public bool IsEmpty => Key is null && !MacOnlyEncrypted && !EncryptAll;

    /// <summary>The selectors of a rule that had <paramref name="current"/> after this change.</summary>
    public SopsSelectors ApplyTo(SopsSelectors current)
    {
        if (EncryptAll)
        {
            return SopsSelectors.All;
        }

        var values = Key is null
            ? new Dictionary<string, string>(current.Values, StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal) { [Key] = Value! };
        return new SopsSelectors(values, current.MacOnlyEncrypted || MacOnlyEncrypted);
    }
}

/// <summary>Reads the selectors sops wrote into a file's metadata, in each of its formats.</summary>
internal static partial class SopsMetadata
{
    /// <summary>The selectors in an encrypted file's sops metadata; <see cref="SopsSelectors.All"/> when it has none.</summary>
    public static SopsSelectors Selectors(string path, byte[] content)
    {
        var name = path[(path.LastIndexOf('/') + 1)..];
        var text = Encoding.UTF8.GetString(content).Replace("\r\n", "\n", StringComparison.Ordinal);
        if (name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
        {
            return SopsSelectors.From(YamlMetadata(text));
        }

        if (name.EndsWith(".env", StringComparison.OrdinalIgnoreCase))
        {
            return SopsSelectors.From(text.Split('\n')
                .Where(l => l.StartsWith("sops_", StringComparison.Ordinal) && l.Contains('=', StringComparison.Ordinal))
                .Select(l => KeyValuePair.Create(l[5..l.IndexOf('=', StringComparison.Ordinal)], l[(l.IndexOf('=', StringComparison.Ordinal) + 1)..])));
        }

        if (name.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
        {
            return SopsSelectors.From(IniMetadata(text));
        }

        return SopsSelectors.From(JsonMetadata(content));
    }

    // The scalars directly under the top-level 'sops:' key; the age list and other nested values are skipped.
    private static IEnumerable<KeyValuePair<string, string>> YamlMetadata(string text)
    {
        var lines = text.Split('\n');
        var start = Array.FindIndex(lines, l => l.TrimEnd() == "sops:");
        int? indent = null;
        for (var i = start + 1; start >= 0 && i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.Trim().Length == 0)
            {
                continue;
            }

            if (!char.IsWhiteSpace(line[0]))
            {
                yield break;
            }

            var match = YamlScalar().Match(line);
            if (!match.Success)
            {
                continue;
            }

            indent ??= match.Groups["indent"].Length;
            if (match.Groups["indent"].Length == indent)
            {
                yield return KeyValuePair.Create(match.Groups["key"].Value, Unquote(match.Groups["value"].Value.Trim()));
            }
        }
    }

    private static IEnumerable<KeyValuePair<string, string>> IniMetadata(string text)
    {
        var inSops = false;
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.Trim();
            if (trimmed.StartsWith('['))
            {
                inSops = trimmed == "[sops]";
            }
            else if (inSops && trimmed.IndexOf('=', StringComparison.Ordinal) is var at and > 0)
            {
                yield return KeyValuePair.Create(trimmed[..at].Trim(), trimmed[(at + 1)..].Trim());
            }
        }
    }

    private static List<KeyValuePair<string, string>> JsonMetadata(byte[] content)
    {
        var values = new List<KeyValuePair<string, string>>();
        try
        {
            using var document = JsonDocument.Parse(content);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("sops", out var metadata) && metadata.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in metadata.EnumerateObject())
                {
                    switch (property.Value.ValueKind)
                    {
                        case JsonValueKind.String:
                            values.Add(KeyValuePair.Create(property.Name, property.Value.GetString()!));
                            break;
                        case JsonValueKind.True or JsonValueKind.False:
                            values.Add(KeyValuePair.Create(property.Name, property.Value.GetBoolean() ? "true" : "false"));
                            break;
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return values;
    }

    private static string Unquote(string value) => value switch
    {
        ['\'', .. var inner, '\''] => inner.Replace("''", "'", StringComparison.Ordinal),
        ['"', .. var inner, '"'] => Regex.Replace(inner, @"\\(.)", m => m.Groups[1].Value switch { "n" => "\n", "t" => "\t", var c => c }),
        _ => value,
    };

    [GeneratedRegex(@"^(?<indent>[ ]+)(?<key>[a-z_]+):[ ]*(?<value>.*)$")]
    private static partial Regex YamlScalar();
}

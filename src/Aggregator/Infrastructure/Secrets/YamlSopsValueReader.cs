using System.Text;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Domain.Stacks;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ContainerForest.Aggregator.Infrastructure.Secrets;

/// <summary>
/// Reads which values of a sops file are encrypted (ADR-0020, item 3a) the way sops writes them: an encrypted value is
/// "ENC[…]" in place of the plain one. YAML and JSON are read as a node tree (JSON is YAML), dotenv and INI by lines.
/// The sops metadata (the top-level "sops" key, "sops_*" lines, the "[sops]" section) is not a value.
/// </summary>
internal sealed class YamlSopsValueReader : ISopsValueReader
{
    private const string Encrypted = "ENC[";

    private static readonly string[] SelectorKeys =
    [
        "encrypted_regex", "unencrypted_regex", "encrypted_suffix", "unencrypted_suffix",
        "encrypted_comment_regex", "unencrypted_comment_regex",
    ];

    // sops writes its default into the metadata of a file encrypted without a selector: the same as none.
    private static bool IsSelector(string name, string value) =>
        value.Length > 0 && !(name == "unencrypted_suffix" && value == "_unencrypted");

    public SopsValues Read(StackFilePath path, byte[] ciphertext)
    {
        var text = Decode(ciphertext);
        return SopsFile.FormatName(path) switch
        {
            "yaml" or "json" => ReadTree(text),
            "dotenv" => ReadLines(Dotenv(text), "sops_", key => key.StartsWith("sops_", StringComparison.Ordinal)),
            "ini" => ReadLines(Ini(text), "sops.", key => key.StartsWith("sops.", StringComparison.Ordinal)),
            _ => BinaryValues,
        };
    }

    /// <summary>A binary file is one value, "data", always encrypted whole.</summary>
    private const string BinaryValue = "data";

    private static readonly SopsValues BinaryValues = new([BinaryValue], new HashSet<string>(StringComparer.Ordinal) { BinaryValue }, [], false);

    public IReadOnlyList<SopsValueRange> Locate(StackFilePath path, byte[] plaintext, IReadOnlyCollection<string> paths)
    {
        if (paths.Count == 0)
        {
            return [];
        }

        var wanted = paths.ToHashSet(StringComparer.Ordinal);
        var text = Decode(plaintext);
        IEnumerable<Value> found = SopsFile.FormatName(path) switch
        {
            "yaml" or "json" => TryLeaves(text),
            "dotenv" => Dotenv(text),
            "ini" => Ini(text),
            _ => [new Value(BinaryValue, "", 0, text.Length)],
        };
        return found.Where(v => wanted.Contains(v.Path)).Select(v => new SopsValueRange(v.Path, v.Start, v.Length)).ToList();
    }

    private static SopsValues ReadTree(string text)
    {
        var root = Load(text) ?? throw new SopsDecryptionException("the file is not a YAML or JSON mapping.");
        var values = new List<Value>();
        foreach (var (key, node) in root.Children)
        {
            if (key is YamlScalarNode { Value: "sops" })
            {
                continue;
            }

            Walk(node, Name(key), values);
        }

        var selectors = new List<string>();
        var macOnly = false;
        if (root.Children.TryGetValue(new YamlScalarNode("sops"), out var metadata) && metadata is YamlMappingNode sops)
        {
            foreach (var name in SelectorKeys)
            {
                if (sops.Children.TryGetValue(new YamlScalarNode(name), out var value) && value is YamlScalarNode { Value: { } v } && IsSelector(name, v))
                {
                    selectors.Add($"{name}: {v}");
                }
            }

            macOnly = sops.Children.TryGetValue(new YamlScalarNode("mac_only_encrypted"), out var flag)
                && flag is YamlScalarNode { Value: "true" };
        }

        return new SopsValues(
            values.Select(v => v.Path).ToList(),
            values.Where(v => v.Raw.StartsWith(Encrypted, StringComparison.Ordinal)).Select(v => v.Path).ToHashSet(StringComparer.Ordinal),
            selectors,
            macOnly);
    }

    private static SopsValues ReadLines(List<Value> lines, string metadataPrefix, Func<string, bool> isMetadata)
    {
        var values = lines.Where(v => !isMetadata(v.Path)).ToList();
        var metadata = lines.Where(v => isMetadata(v.Path)).ToDictionary(v => v.Path[metadataPrefix.Length..], v => v.Raw, StringComparer.Ordinal);
        var selectors = SelectorKeys
            .Where(k => metadata.TryGetValue(k, out var value) && IsSelector(k, value))
            .Select(k => $"{k}: {metadata[k]}")
            .ToList();
        return new SopsValues(
            values.Select(v => v.Path).ToList(),
            values.Where(v => v.Raw.StartsWith(Encrypted, StringComparison.Ordinal)).Select(v => v.Path).ToHashSet(StringComparer.Ordinal),
            selectors,
            metadata.TryGetValue("mac_only_encrypted", out var macOnly) && macOnly == "true");
    }

    private static List<Value> TryLeaves(string text)
    {
        try
        {
            var values = new List<Value>();
            if (Load(text) is { } root)
            {
                foreach (var (key, node) in root.Children)
                {
                    Walk(node, Name(key), values);
                }
            }

            return values;
        }
        catch (SopsDecryptionException)
        {
            return [];
        }
    }

    private static void Walk(YamlNode node, string path, List<Value> values)
    {
        switch (node)
        {
            case YamlMappingNode mapping:
                foreach (var (key, child) in mapping.Children)
                {
                    Walk(child, $"{path}.{Name(key)}", values);
                }

                break;
            case YamlSequenceNode sequence:
                for (var i = 0; i < sequence.Children.Count; i++)
                {
                    Walk(sequence.Children[i], $"{path}[{i}]", values);
                }

                break;
            case YamlScalarNode scalar:
                // Positions are in characters of the text read; a quoted value's range includes its quotes.
                values.Add(new Value(path, scalar.Value ?? "", (int)scalar.Start.Index, (int)(scalar.End.Index - scalar.Start.Index)));
                break;
        }
    }

    private static string Name(YamlNode key) => key is YamlScalarNode { Value: { } value } ? value : key.ToString();

    private static YamlMappingNode? Load(string text)
    {
        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(text));
        }
        catch (YamlException ex)
        {
            // The message may quote the text: only the position is given.
            throw new SopsDecryptionException($"the file cannot be read (line {ex.Start.Line}).");
        }

        return stream.Documents.Count == 0 ? null : stream.Documents[0].RootNode as YamlMappingNode;
    }

    /// <summary>"KEY=value" lines; comments and blank lines are skipped, as sops reads dotenv.</summary>
    private static List<Value> Dotenv(string text)
    {
        var values = new List<Value>();
        foreach (var (line, start) in Lines(text))
        {
            var trimmed = line.TrimStart();
            var equals = line.IndexOf('=', StringComparison.Ordinal);
            if (trimmed.Length == 0 || trimmed[0] == '#' || equals <= 0)
            {
                continue;
            }

            var value = line[(equals + 1)..];
            values.Add(new Value(line[..equals].Trim(), value, start + equals + 1, value.Length));
        }

        return values;
    }

    /// <summary>"key = value" lines under "[section]" headers, as "section.key".</summary>
    private static List<Value> Ini(string text)
    {
        var values = new List<Value>();
        var section = "";
        foreach (var (line, start) in Lines(text))
        {
            var trimmed = line.Trim();
            if (trimmed.Length == 0 || trimmed[0] is ';' or '#')
            {
                continue;
            }

            if (trimmed[0] == '[' && trimmed[^1] == ']')
            {
                section = trimmed[1..^1].Trim();
                continue;
            }

            var equals = line.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0)
            {
                continue;
            }

            var raw = line[(equals + 1)..];
            var offset = raw.Length - raw.TrimStart().Length;
            var value = raw.Trim();
            var key = line[..equals].Trim();
            values.Add(new Value(section.Length == 0 ? key : $"{section}.{key}", value, start + equals + 1 + offset, value.Length));
        }

        return values;
    }

    private static IEnumerable<(string Line, int Start)> Lines(string text)
    {
        var start = 0;
        while (start <= text.Length)
        {
            var end = text.IndexOf('\n', start);
            var line = end < 0 ? text[start..] : text[start..end];
            yield return (line.TrimEnd('\r'), start);
            if (end < 0)
            {
                yield break;
            }

            start = end + 1;
        }
    }

    private static string Decode(byte[] content) => new UTF8Encoding(false, throwOnInvalidBytes: false).GetString(content);

    /// <param name="Raw">The value as written: "ENC[…]" when encrypted.</param>
    private sealed record Value(string Path, string Raw, int Start, int Length);
}

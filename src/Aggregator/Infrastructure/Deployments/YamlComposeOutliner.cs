using System.Text;
using System.Text.RegularExpressions;
using ContainerForest.Aggregator.Application.Stacks;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace ContainerForest.Aggregator.Infrastructure.Deployments;

/// <summary>
/// Reads services, their mounts and the host names their reverse-proxy labels serve, with the lines they are written
/// on, through the YAML node tree: compose allows many shapes, and the Compose tab shows the file as written.
/// </summary>
internal sealed partial class YamlComposeOutliner : IComposeOutliner
{
    private const string MergeKey = "<<";

    public ComposeOutline? Outline(string yaml)
    {
        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(yaml));
        }
        catch (YamlException)
        {
            return null;
        }

        if (stream.Documents.Count == 0 || stream.Documents[0].RootNode is not YamlMappingNode root)
        {
            return null;
        }

        var merged = Find(root, "include") is not null
            || stream.Documents[0].AllNodes.OfType<YamlMappingNode>().Any(m => m.Children.ContainsKey(new YamlScalarNode(MergeKey)));
        var services = new List<ComposeServiceOutline>();
        if (Find(root, "services") is YamlMappingNode serviceNodes)
        {
            foreach (var (key, value) in serviceNodes.Children)
            {
                if (value is not YamlMappingNode service)
                {
                    continue;
                }

                merged |= Find(service, "extends") is not null;
                services.Add(Service(Text(key), key.Start.Line, service));
            }
        }

        return new ComposeOutline(
            services,
            Keys(Find(root, "volumes")),
            Find(root, "networks") is YamlMappingNode networks
                ? networks.Children.Select(n => new ComposeNetworkOutline(Text(n.Key), IsExternal(n.Value))).ToList()
                : [],
            Files(Find(root, "secrets")),
            Files(Find(root, "configs")),
            merged);
    }

    private static ComposeServiceOutline Service(string name, long line, YamlMappingNode service)
    {
        var image = Find(service, "image") as YamlScalarNode;
        var mounts = new List<ComposeMountOutline>();
        if (Find(service, "volumes") is YamlSequenceNode volumes)
        {
            foreach (var entry in volumes.Children)
            {
                mounts.Add(entry is YamlMappingNode map ? LongVolume(map) : ShortVolume(entry));
            }
        }

        mounts.AddRange(Tmpfs(Find(service, "tmpfs")));
        mounts.AddRange(References(Find(service, "secrets"), "secret", name => $"/run/secrets/{name}"));
        mounts.AddRange(References(Find(service, "configs"), "config", name => $"/{name}"));

        var files = FileList(Find(service, "env_file"), "env_file")
            .Concat(FileList(Find(service, "label_file"), "label_file"))
            .ToList();
        if (Find(service, "extends") is YamlMappingNode extends && Find(extends, "file") is YamlScalarNode extendsFile)
        {
            files.Add(new ComposeFileReference("extends", extendsFile.Value ?? "", (int)extendsFile.Start.Line));
        }

        return new ComposeServiceOutline(
            name,
            (int)line,
            image?.Value,
            image is null ? 0 : (int)image.Start.Line,
            (Find(service, "restart") as YamlScalarNode)?.Value,
            Find(service, "healthcheck") is YamlMappingNode health && !IsTrue(Find(health, "disable")),
            Ports(Find(service, "ports")),
            Keys(Find(service, "networks")),
            Hosts(Find(service, "labels")),
            mounts,
            files,
            Canonical(service));
    }

    private static ComposeMountOutline ShortVolume(YamlNode entry)
    {
        var text = Text(entry);
        var parts = text.Split(':');
        var (source, target, mode) = parts.Length switch
        {
            1 => (null, parts[0], ""),
            2 => (parts[0], parts[1], ""),
            _ => (parts[0], parts[1], parts[2]),
        };

        var type = source is null ? "volume" : IsPath(source) ? "bind" : "volume";
        return new ComposeMountOutline(type, source, target, mode.Split(',').Contains("ro", StringComparer.Ordinal), (int)entry.Start.Line);
    }

    private static ComposeMountOutline LongVolume(YamlMappingNode map)
    {
        var source = (Find(map, "source") as YamlScalarNode)?.Value;
        var type = (Find(map, "type") as YamlScalarNode)?.Value ?? (source is not null && IsPath(source) ? "bind" : "volume");
        return new ComposeMountOutline(
            type, source, (Find(map, "target") as YamlScalarNode)?.Value, IsTrue(Find(map, "read_only")), (int)map.Start.Line);
    }

    private static IEnumerable<ComposeMountOutline> Tmpfs(YamlNode? node) => node switch
    {
        YamlScalarNode scalar => [new ComposeMountOutline("tmpfs", null, scalar.Value?.Split(':')[0], false, (int)scalar.Start.Line)],
        YamlSequenceNode list => list.Children.SelectMany(Tmpfs),
        _ => [],
    };

    private static IEnumerable<ComposeMountOutline> References(YamlNode? node, string type, Func<string, string> defaultTarget)
    {
        if (node is not YamlSequenceNode list)
        {
            yield break;
        }

        foreach (var entry in list.Children)
        {
            if (entry is YamlMappingNode map)
            {
                var source = (Find(map, "source") as YamlScalarNode)?.Value ?? "";
                var target = (Find(map, "target") as YamlScalarNode)?.Value;
                yield return new ComposeMountOutline(
                    type, source, target is null ? defaultTarget(source) : target.StartsWith('/') ? target : $"/run/secrets/{target}",
                    true, (int)map.Start.Line);
            }
            else
            {
                var source = Text(entry);
                yield return new ComposeMountOutline(type, source, defaultTarget(source), true, (int)entry.Start.Line);
            }
        }
    }

    private static IEnumerable<ComposeFileReference> FileList(YamlNode? node, string kind) => node switch
    {
        YamlScalarNode scalar => [new ComposeFileReference(kind, scalar.Value ?? "", (int)scalar.Start.Line)],
        YamlSequenceNode list => list.Children.SelectMany(child => child is YamlMappingNode map
            ? Find(map, "path") is YamlScalarNode path ? [new ComposeFileReference(kind, path.Value ?? "", (int)path.Start.Line)] : []
            : FileList(child, kind)),
        _ => [],
    };

    private static List<string> Ports(YamlNode? node)
    {
        if (node is not YamlSequenceNode list)
        {
            return [];
        }

        return list.Children.Select(entry => entry is YamlMappingNode map
            ? Describe(map)
            : Text(entry)).ToList();

        static string Describe(YamlMappingNode map)
        {
            var target = (Find(map, "target") as YamlScalarNode)?.Value;
            var published = (Find(map, "published") as YamlScalarNode)?.Value;
            var protocol = (Find(map, "protocol") as YamlScalarNode)?.Value;
            var ip = (Find(map, "host_ip") as YamlScalarNode)?.Value;
            var text = published is null ? target ?? "" : $"{(ip is null ? "" : ip + ":")}{published}:{target}";
            return protocol is null or "tcp" ? text : $"{text}/{protocol}";
        }
    }

    /// <summary>Host names from caddy-docker-proxy labels ("caddy", "caddy_1") and Traefik router rules.</summary>
    private static List<ComposeHostOutline> Hosts(YamlNode? labels)
    {
        var entries = labels switch
        {
            YamlMappingNode map => map.Children.Select(l => (Key: Text(l.Key), Value: Text(l.Value), Line: l.Key.Start.Line)),
            YamlSequenceNode list => list.Children.Select(l =>
            {
                var text = Text(l);
                var at = text.IndexOf('=', StringComparison.Ordinal);
                return at < 0 ? (Key: text, Value: "", Line: l.Start.Line) : (Key: text[..at], Value: text[(at + 1)..], Line: l.Start.Line);
            }),
            _ => [],
        };

        var hosts = new List<ComposeHostOutline>();
        foreach (var (key, value, line) in entries)
        {
            if (CaddyKey().IsMatch(key))
            {
                foreach (var address in value.Split([' ', ',', '\t'], StringSplitOptions.RemoveEmptyEntries))
                {
                    if (CaddyHost(address) is { } host)
                    {
                        hosts.Add(new ComposeHostOutline(host, (int)line));
                    }
                }
            }
            else if (TraefikRule().IsMatch(key))
            {
                foreach (Match match in TraefikHost().Matches(value))
                {
                    hosts.AddRange(match.Groups[1].Value
                        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(h => h.Trim('`', '"', '\''))
                        .Where(h => h.Length > 0 && !h.Contains('{', StringComparison.Ordinal))
                        .Select(h => new ComposeHostOutline(h, (int)line)));
                }
            }
        }

        return hosts.DistinctBy(h => h.Host, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The host of a Caddy site address ("https://a.example.com:443/path"); null for ":80" or a placeholder.</summary>
    private static string? CaddyHost(string address)
    {
        var host = address;
        var scheme = host.IndexOf("://", StringComparison.Ordinal);
        if (scheme >= 0)
        {
            host = host[(scheme + 3)..];
        }

        host = host.Split('/')[0];
        var port = host.LastIndexOf(':');
        if (port >= 0)
        {
            host = host[..port];
        }

        return host.Length == 0 || host.Contains('{', StringComparison.Ordinal) || host.Contains('$', StringComparison.Ordinal) || !host.Contains('.', StringComparison.Ordinal)
            ? null
            : host;
    }

    private static List<string> Keys(YamlNode? node) => node switch
    {
        YamlMappingNode map => map.Children.Keys.Select(Text).ToList(),
        YamlSequenceNode list => list.Children.Select(Text).ToList(),
        _ => [],
    };

    private static Dictionary<string, string> Files(YamlNode? node)
    {
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        if (node is YamlMappingNode map)
        {
            foreach (var (key, value) in map.Children)
            {
                if (value is YamlMappingNode item && Find(item, "file") is YamlScalarNode file && file.Value is { } path)
                {
                    files[Text(key)] = path;
                }
            }
        }

        return files;
    }

    private static bool IsExternal(YamlNode node) =>
        node is YamlMappingNode map && Find(map, "external") is { } external && (IsTrue(external) || external is YamlMappingNode);

    /// <summary>A bind source: a path, not the name of a volume ("./data", "/srv", "~/x", "../y", "${DIR}/z").</summary>
    private static bool IsPath(string source) =>
        source.StartsWith('.') || source.StartsWith('/') || source.StartsWith('~') || source.StartsWith('$') || source.Contains('/', StringComparison.Ordinal);

    private static bool IsTrue(YamlNode? node) => node is YamlScalarNode { Value: "true" or "True" or "TRUE" or "yes" };

    private static string Text(YamlNode node) => node is YamlScalarNode scalar ? scalar.Value ?? "" : node.ToString();

    /// <summary>The node with mapping keys sorted, so formatting and key order do not count as a change.</summary>
    private static string Canonical(YamlNode node)
    {
        var builder = new StringBuilder();
        Write(node);
        return builder.ToString();

        void Write(YamlNode current)
        {
            switch (current)
            {
                case YamlMappingNode map:
                    builder.Append('{');
                    foreach (var (key, value) in map.Children.OrderBy(c => Text(c.Key), StringComparer.Ordinal))
                    {
                        builder.Append(Quote(Text(key))).Append(':');
                        Write(value);
                        builder.Append(',');
                    }

                    builder.Append('}');
                    break;
                case YamlSequenceNode list:
                    builder.Append('[');
                    foreach (var child in list.Children)
                    {
                        Write(child);
                        builder.Append(',');
                    }

                    builder.Append(']');
                    break;
                default:
                    builder.Append(Quote(Text(current)));
                    break;
            }
        }

        static string Quote(string text) => "\"" + text.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
    }

    private static YamlNode? Find(YamlMappingNode mapping, string key)
    {
        if (mapping.Children.TryGetValue(new YamlScalarNode(key), out var value))
        {
            return value;
        }

        if (!mapping.Children.TryGetValue(new YamlScalarNode(MergeKey), out var merged))
        {
            return null;
        }

        var sources = merged switch
        {
            YamlMappingNode single => [single],
            YamlSequenceNode many => many.Children.OfType<YamlMappingNode>().ToList(),
            _ => new List<YamlMappingNode>(),
        };

        return sources.Select(source => Find(source, key)).FirstOrDefault(found => found is not null);
    }

    [GeneratedRegex(@"^caddy(_\d+)?\z")]
    private static partial Regex CaddyKey();

    [GeneratedRegex(@"^traefik\.http\.routers\.[^.]+\.rule\z")]
    private static partial Regex TraefikRule();

    [GeneratedRegex(@"Host\(([^)]*)\)")]
    private static partial Regex TraefikHost();
}

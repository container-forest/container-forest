namespace ContainerForest.Aggregator.Application.Stacks;

/// <summary>Reads what the stack's Compose tab shows from a compose file. Implemented with YamlDotNet.</summary>
public interface IComposeOutliner
{
    /// <returns>Null when the file is not a YAML mapping; a file without services has an empty list.</returns>
    ComposeOutline? Outline(string yaml);
}

/// <summary>A compose file as written, before interpolation and merging: what each service runs and mounts.</summary>
/// <param name="Volumes">Names of the top-level volumes.</param>
/// <param name="Networks">Names of the top-level networks, with whether each is external.</param>
/// <param name="Secrets">Top-level secrets and configs with a file, by name: their path as written.</param>
/// <param name="Merged">The file has include, extends or YAML merge keys: services may get more than is written here.</param>
public sealed record ComposeOutline(
    IReadOnlyList<ComposeServiceOutline> Services,
    IReadOnlyList<string> Volumes,
    IReadOnlyList<ComposeNetworkOutline> Networks,
    IReadOnlyDictionary<string, string> Secrets,
    IReadOnlyDictionary<string, string> Configs,
    bool Merged);

public sealed record ComposeNetworkOutline(string Name, bool External);

/// <param name="Line">1-based line of the service's key.</param>
/// <param name="Fingerprint">The service's node in a canonical form: two equal fingerprints define the same service.</param>
/// <param name="Files">Files compose reads for the service as written (env_file, label_file, extends.file).</param>
public sealed record ComposeServiceOutline(
    string Name,
    int Line,
    string? Image,
    int ImageLine,
    string? Restart,
    bool HasHealthcheck,
    IReadOnlyList<string> Ports,
    IReadOnlyList<string> Networks,
    IReadOnlyList<ComposeHostOutline> Hosts,
    IReadOnlyList<ComposeMountOutline> Mounts,
    IReadOnlyList<ComposeFileReference> Files,
    string Fingerprint);

/// <summary>A host name a reverse proxy serves the service at, from its Caddy or Traefik labels.</summary>
public sealed record ComposeHostOutline(string Host, int Line);

/// <summary>What compose mounts into a service.</summary>
/// <param name="Type">"bind", "volume", "tmpfs", "secret", "config" or "npipe"; "bind" or "volume" for the short syntax by its source.</param>
/// <param name="Source">As written; null for tmpfs and an anonymous volume.</param>
/// <param name="Target">The path in the container; null when compose picks it (a secret without target).</param>
public sealed record ComposeMountOutline(string Type, string? Source, string? Target, bool ReadOnly, int Line);

/// <summary>A file a service reads through env_file or label_file, as written.</summary>
public sealed record ComposeFileReference(string Kind, string Path, int Line);

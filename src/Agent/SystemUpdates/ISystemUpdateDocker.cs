namespace ContainerForest.Agent.SystemUpdates;

/// <summary>
/// What the self-update (ADR-0027) needs from the Docker Engine, beyond <see cref="Docker.IDockerGateway"/>. Failures
/// are <see cref="Commands.AgentCommandException"/> subclasses, as there.
/// </summary>
public interface ISystemUpdateDocker
{
    /// <summary>docker inspect of a container, as the self-update needs it.</summary>
    /// <returns>Null when there is no such container.</returns>
    Task<SystemContainer?> InspectAsync(string containerId, CancellationToken cancellationToken);

    /// <summary>The running container of a compose service (not a one-off run), newest first; null when there is none.</summary>
    Task<SystemContainer?> FindServiceContainerAsync(string project, string service, CancellationToken cancellationToken);

    /// <summary>The image id ("sha256:…") a reference names on this host; null when it is not here.</summary>
    Task<string?> FindImageIdAsync(string reference, CancellationToken cancellationToken);

    /// <summary>docker pull, reporting each status line of the daemon's progress except the per-layer ones.</summary>
    Task PullAsync(string repository, string tag, Func<string, Task> onStatus, CancellationToken cancellationToken);

    /// <summary>docker tag: gives the image <paramref name="source"/> (an id or a reference) the reference repository:tag.</summary>
    Task TagAsync(string source, string repository, string tag, CancellationToken cancellationToken);

    /// <summary>Removes the reference; the image goes with it when nothing else uses it. A missing reference is not an error.</summary>
    Task UntagAsync(string reference, CancellationToken cancellationToken);

    /// <summary>Creates and starts the helper container; returns its id.</summary>
    Task<string> StartHelperAsync(HelperContainerSpec spec, CancellationToken cancellationToken);

    /// <summary>The helper containers of all updates, running or exited.</summary>
    Task<IReadOnlyList<HelperContainer>> ListHelpersAsync(CancellationToken cancellationToken);

    /// <summary>Removes an exited helper container.</summary>
    Task RemoveHelperAsync(string containerId, CancellationToken cancellationToken);
}

/// <param name="Image">The image as configured, e.g. "ghcr.io/container-forest/agent:main".</param>
/// <param name="ImageId">"sha256:…" of the image it runs.</param>
/// <param name="Health">"starting", "healthy" or "unhealthy"; null when the image has no health check.</param>
public sealed record SystemContainer(
    string Id,
    string Name,
    string Image,
    string ImageId,
    IReadOnlyDictionary<string, string> Labels,
    bool Running,
    bool Restarting,
    int RestartCount,
    DateTimeOffset? StartedAt,
    string? Health,
    IReadOnlyList<SystemMount> Mounts);

/// <param name="Type">"bind" or "volume" (other types are not carried over).</param>
/// <param name="Source">The host path of a bind mount, or the volume's name.</param>
public sealed record SystemMount(string Type, string Source, string Destination, bool ReadOnly);

/// <summary>The helper container the agent starts for one update.</summary>
/// <param name="Image">The id of the agent's own image.</param>
/// <param name="Mounts">At their destinations in the helper.</param>
public sealed record HelperContainerSpec(string Name, string Image, IReadOnlyList<string> Command, IReadOnlyList<SystemMount> Mounts, string UpdateId);

/// <param name="UpdateId">From the helper's label.</param>
public sealed record HelperContainer(string Id, string UpdateId, bool Running);

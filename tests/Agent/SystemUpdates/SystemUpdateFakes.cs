using ContainerForest.Agent.Docker;
using ContainerForest.Agent.SystemUpdates;

namespace ContainerForest.Agent.Tests.SystemUpdates;

/// <summary>Containers and images in memory; records tags, pulls and helpers.</summary>
internal sealed class FakeSystemUpdateDocker : ISystemUpdateDocker
{
    public Dictionary<string, SystemContainer> Containers { get; } = [];

    /// <summary>Reference → image id.</summary>
    public Dictionary<string, string> Images { get; } = [];

    public List<string> Pulls { get; } = [];

    public List<(string Source, string Target)> Tags { get; } = [];

    public List<string> Untagged { get; } = [];

    public List<HelperContainerSpec> StartedHelpers { get; } = [];

    public List<HelperContainer> Helpers { get; } = [];

    public List<string> RemovedHelpers { get; } = [];

    /// <summary>What <see cref="FindServiceContainerAsync"/> returns, by service; a function so a test can change it over time.</summary>
    public Dictionary<string, Func<SystemContainer?>> Services { get; } = [];

    public Task<SystemContainer?> InspectAsync(string containerId, CancellationToken cancellationToken) =>
        Task.FromResult(Containers.GetValueOrDefault(containerId));

    public Task<SystemContainer?> FindServiceContainerAsync(string project, string service, CancellationToken cancellationToken) =>
        Task.FromResult(Services.TryGetValue(service, out var find) ? find() : null);

    public Task<string?> FindImageIdAsync(string reference, CancellationToken cancellationToken) =>
        Task.FromResult(reference.StartsWith("sha256:", StringComparison.Ordinal) ? reference : Images.GetValueOrDefault(reference));

    public async Task PullAsync(string repository, string tag, Func<string, Task> onStatus, CancellationToken cancellationToken)
    {
        Pulls.Add($"{repository}:{tag}");
        await onStatus("Status: Downloaded newer image");
    }

    public Task TagAsync(string source, string repository, string tag, CancellationToken cancellationToken)
    {
        Tags.Add((source, $"{repository}:{tag}"));
        Images[$"{repository}:{tag}"] = Images.GetValueOrDefault(source) ?? source;
        return Task.CompletedTask;
    }

    public Task UntagAsync(string reference, CancellationToken cancellationToken)
    {
        Untagged.Add(reference);
        Images.Remove(reference);
        return Task.CompletedTask;
    }

    public Task<string> StartHelperAsync(HelperContainerSpec spec, CancellationToken cancellationToken)
    {
        StartedHelpers.Add(spec);
        Helpers.Add(new HelperContainer("helper-" + StartedHelpers.Count, spec.UpdateId, true));
        return Task.FromResult("helper-" + StartedHelpers.Count);
    }

    public Task<IReadOnlyList<HelperContainer>> ListHelpersAsync(CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<HelperContainer>>([.. Helpers]);

    public Task RemoveHelperAsync(string containerId, CancellationToken cancellationToken)
    {
        RemovedHelpers.Add(containerId);
        Helpers.RemoveAll(h => h.Id == containerId);
        return Task.CompletedTask;
    }

    public static SystemContainer Component(
        string id,
        string component,
        string image,
        string imageId = "sha256:old",
        string service = "",
        IReadOnlyList<SystemMount>? mounts = null,
        bool running = true,
        int restarts = 0,
        string? health = null,
        DateTimeOffset? startedAt = null) => new(
        id,
        "forest-" + (service.Length > 0 ? service : component) + "-1",
        image,
        imageId,
        new Dictionary<string, string>
        {
            [ContainerInfoMapper.ComponentLabel] = component,
            [ContainerInfoMapper.ProjectLabel] = "forest",
            [ContainerInfoMapper.ServiceLabel] = service.Length > 0 ? service : component,
            [ContainerInfoMapper.WorkingDirectoryLabel] = "/srv/docker/forest",
            [ContainerInfoMapper.ConfigFilesLabel] = "/srv/docker/forest/compose.yaml",
        },
        running,
        false,
        restarts,
        startedAt ?? DateTimeOffset.UnixEpoch,
        health,
        mounts ?? []);
}

internal sealed class FixedOwnContainer(string? id) : OwnContainerLocator
{
    public override string? FindId() => id;
}

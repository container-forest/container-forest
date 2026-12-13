using System.Globalization;
using ContainerForest.Agent.SystemUpdates;
using Docker.DotNet;
using Docker.DotNet.Models;

namespace ContainerForest.Agent.Docker;

/// <summary>The self-update's calls (ADR-0027).</summary>
public sealed partial class DockerDotNetGateway : ISystemUpdateDocker
{
    /// <summary>The label that marks a helper container, with its update id as the value.</summary>
    public const string UpdateHelperLabel = "com.container-forest.update-helper";

    /// <summary>Pulling a component's image can take a few minutes on a slow link.</summary>
    public static readonly TimeSpan PullTimeout = TimeSpan.FromMinutes(15);

    public Task<SystemContainer?> InspectAsync(string containerId, CancellationToken cancellationToken) =>
        CallAsync<SystemContainer?>(
            null,
            RequestTimeout,
            async ct =>
            {
                try
                {
                    return ToSystemContainer(await client.Containers.InspectContainerAsync(containerId, ct));
                }
                catch (DockerContainerNotFoundException)
                {
                    return null;
                }
            },
            cancellationToken);

    public Task<SystemContainer?> FindServiceContainerAsync(string project, string service, CancellationToken cancellationToken) =>
        CallAsync(
            null,
            RequestTimeout,
            async ct =>
            {
                var found = await client.Containers.ListContainersAsync(
                    new ContainersListParameters
                    {
                        All = true,
                        Filters = new Dictionary<string, IDictionary<string, bool>>
                        {
                            ["label"] = new Dictionary<string, bool>
                            {
                                [$"{ContainerInfoMapper.ProjectLabel}={project}"] = true,
                                [$"{ContainerInfoMapper.ServiceLabel}={service}"] = true,
                            },
                        },
                    },
                    ct);
                var newest = found
                    .Where(c => !string.Equals(ContainerInfoMapper.Label(c.Labels, "com.docker.compose.oneoff"), "true", StringComparison.OrdinalIgnoreCase))
                    .OrderByDescending(c => c.Created)
                    .FirstOrDefault();
                if (newest?.ID is null)
                {
                    return null;
                }

                try
                {
                    return ToSystemContainer(await client.Containers.InspectContainerAsync(newest.ID, ct));
                }
                catch (DockerContainerNotFoundException)
                {
                    return null;
                }
            },
            cancellationToken);

    public Task<string?> FindImageIdAsync(string reference, CancellationToken cancellationToken) =>
        CallAsync(
            null,
            RequestTimeout,
            async ct =>
            {
                try
                {
                    return (await client.Images.InspectImageAsync(reference, ct)).ID;
                }
                catch (DockerImageNotFoundException)
                {
                    return null;
                }
            },
            cancellationToken);

    public Task PullAsync(string repository, string tag, Func<string, Task> onStatus, CancellationToken cancellationToken) =>
        CallAsync(
            null,
            PullTimeout,
            async ct =>
            {
                var statuses = new List<string>();
                // Per-layer lines ("Downloading", "Extracting" with an id) are noise in a log; the summary lines are kept.
                var progress = new Progress<JSONMessage>(m =>
                {
                    if (m.Error?.Message is { Length: > 0 } error)
                    {
                        lock (statuses)
                        {
                            statuses.Add("error: " + error);
                        }
                    }
                    else if (string.IsNullOrEmpty(m.ID) && m.Status is { Length: > 0 } status)
                    {
                        lock (statuses)
                        {
                            statuses.Add(status);
                        }
                    }
                });
                await client.Images.CreateImageAsync(new ImagesCreateParameters { FromImage = repository, Tag = tag }, null, progress, ct);
                string[] lines;
                lock (statuses)
                {
                    lines = [.. statuses];
                }

                foreach (var line in lines)
                {
                    await onStatus(line);
                }

                if (lines.FirstOrDefault(l => l.StartsWith("error: ", StringComparison.Ordinal)) is { } failure)
                {
                    throw new Commands.DockerCommandFailedException($"Docker could not pull {repository}:{tag}: {failure[7..]}");
                }

                return true;
            },
            cancellationToken);

    public Task TagAsync(string source, string repository, string tag, CancellationToken cancellationToken) =>
        CallAsync(
            null,
            RequestTimeout,
            async ct =>
            {
                await client.Images.TagImageAsync(source, new ImageTagParameters { RepositoryName = repository, Tag = tag }, ct);
                return true;
            },
            cancellationToken);

    public Task UntagAsync(string reference, CancellationToken cancellationToken) =>
        CallAsync(
            null,
            RequestTimeout,
            async ct =>
            {
                try
                {
                    await client.Images.DeleteImageAsync(reference, new ImageDeleteParameters { Force = false, NoPrune = false }, ct);
                }
                catch (DockerImageNotFoundException)
                {
                }
                catch (DockerApiException ex) when (ex.StatusCode == System.Net.HttpStatusCode.Conflict)
                {
                    // Another reference or a container still uses the image: only the reference was asked to go.
                }

                return true;
            },
            cancellationToken);

    public Task<string> StartHelperAsync(HelperContainerSpec spec, CancellationToken cancellationToken) =>
        CallAsync(
            null,
            RequestTimeout,
            async ct =>
            {
                var created = await client.Containers.CreateContainerAsync(
                    new CreateContainerParameters
                    {
                        Name = spec.Name,
                        Image = spec.Image,
                        Cmd = [.. spec.Command],
                        Labels = new Dictionary<string, string>
                        {
                            [UpdateHelperLabel] = spec.UpdateId,
                            [ContainerInfoMapper.SystemLabel] = "true",
                        },
                        Env = ["DOTNET_ENVIRONMENT=Production"],
                        HostConfig = new HostConfig
                        {
                            // It talks to Docker through the socket only.
                            NetworkMode = "none",
                            RestartPolicy = new RestartPolicy { Name = RestartPolicyKind.No },
                            Mounts = spec.Mounts.Select(m => new Mount
                            {
                                Type = m.Type,
                                Source = m.Source,
                                Target = m.Destination,
                                ReadOnly = m.ReadOnly,
                            }).ToList(),
                        },
                    },
                    ct);
                await client.Containers.StartContainerAsync(created.ID, new ContainerStartParameters(), ct);
                return created.ID;
            },
            cancellationToken);

    public Task<IReadOnlyList<HelperContainer>> ListHelpersAsync(CancellationToken cancellationToken) =>
        CallAsync<IReadOnlyList<HelperContainer>>(
            null,
            RequestTimeout,
            async ct =>
            {
                var found = await client.Containers.ListContainersAsync(
                    new ContainersListParameters
                    {
                        All = true,
                        Filters = new Dictionary<string, IDictionary<string, bool>>
                        {
                            ["label"] = new Dictionary<string, bool> { [UpdateHelperLabel] = true },
                        },
                    },
                    ct);
                return found
                    .Where(c => c.ID is not null)
                    .Select(c => new HelperContainer(
                        c.ID!,
                        ContainerInfoMapper.Label(c.Labels, UpdateHelperLabel),
                        ContainerInfoMapper.ToState(c.State) is Contracts.Agent.ContainerState.Running or Contracts.Agent.ContainerState.Restarting
                            or Contracts.Agent.ContainerState.Created))
                    .ToList();
            },
            cancellationToken);

    public Task RemoveHelperAsync(string containerId, CancellationToken cancellationToken) =>
        CallAsync(
            containerId,
            RequestTimeout,
            async ct =>
            {
                await client.Containers.RemoveContainerAsync(containerId, new ContainerRemoveParameters(), ct);
                return true;
            },
            cancellationToken);

    private static SystemContainer ToSystemContainer(ContainerInspectResponse inspect) => new(
        inspect.ID ?? "",
        (inspect.Name ?? "").TrimStart('/'),
        inspect.Config?.Image ?? "",
        inspect.Image ?? "",
        (inspect.Config?.Labels ?? new Dictionary<string, string>()).ToDictionary(l => l.Key, l => l.Value ?? "", StringComparer.Ordinal),
        inspect.State?.Running == true,
        inspect.State?.Restarting == true,
        (int)Math.Clamp(inspect.RestartCount, 0, int.MaxValue),
        DateTimeOffset.TryParse(inspect.State?.StartedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var started)
            && started.Year > 1 ? started : null,
        inspect.Config?.Healthcheck?.Test is { Count: > 0 } test && test[0] != "NONE" ? inspect.State?.Health?.Status ?? "starting" : null,
        (inspect.Mounts ?? [])
            .Where(m => m.Type is "bind" or "volume")
            .Select(m => new SystemMount(m.Type!, m.Type == "volume" ? m.Name ?? "" : m.Source ?? "", m.Destination ?? "", !m.RW))
            .ToList());
}

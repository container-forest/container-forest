using ContainerForest.Agent.Commands;
using ContainerForest.Agent.Configuration;
using ContainerForest.Agent.Docker;
using ContainerForest.Contracts.Agent;
using Microsoft.Extensions.Options;

namespace ContainerForest.Agent.SystemUpdates;

/// <summary>Checks shared by the self-update's commands (ADR-0027).</summary>
public static class SystemUpdateChecks
{
    /// <exception cref="InvalidCommandArgumentException">Not an immutable tag of a release or a commit.</exception>
    public static string ValidateTag(string tag) =>
        SystemImageReference.IsTargetTag(tag)
            ? tag
            : throw new InvalidCommandArgumentException("The tag must be a release version X.Y.Z or a full commit SHA.");

    /// <summary>The container's component and the reference whose tag the update moves; checks the tag belongs to it.</summary>
    /// <exception cref="ContainerNotFoundException">No such container.</exception>
    /// <exception cref="InvalidCommandArgumentException">Not a component, or its tag does not follow <paramref name="tag"/>.</exception>
    public static (string Component, SystemImageReference Reference) Check(SystemContainer? container, string containerId, string tag)
    {
        if (container is null)
        {
            throw new ContainerNotFoundException(containerId);
        }

        var component = ContainerInfoMapper.ComponentOf(container.Labels.ToDictionary(l => l.Key, l => l.Value));
        if (component.Length == 0)
        {
            throw new InvalidCommandArgumentException($"Container '{container.Name}' is not a part of container-forest.");
        }

        var reference = SystemImageReference.Parse(container.Image)
            ?? throw new InvalidCommandArgumentException($"Container '{container.Name}' runs '{container.Image}', which is not an image reference the update can move.");
        if (!reference.Accepts(tag))
        {
            throw new InvalidCommandArgumentException(reference.Channel == UpdateChannel.Pinned
                ? $"Container '{container.Name}' is pinned to {reference.Moving}: change its compose file to update it."
                : $"Container '{container.Name}' follows {reference.Moving}, which {tag} does not belong to.");
        }

        return (component, reference);
    }
}

/// <summary>Pulls the immutable tag of a component's build for one of its containers.</summary>
public sealed class PullSystemImageHandler(ISystemUpdateDocker docker, ILogger<PullSystemImageHandler> logger)
    : AgentCommandHandler<PullSystemImage>(logger)
{
    protected override async Task<CommandResult> ExecuteAsync(PullSystemImage command, ICommandProgress progress, CancellationToken cancellationToken)
    {
        var containerId = ContainerIds.Validate(command.ContainerId);
        var tag = SystemUpdateChecks.ValidateTag(command.Tag);
        var (_, reference) = SystemUpdateChecks.Check(await docker.InspectAsync(containerId, cancellationToken), containerId, tag);

        await progress.ReportAsync($"Pulling {reference.Repository}:{tag}", cancellationToken);
        await docker.PullAsync(reference.Repository, tag, line => progress.ReportAsync(line, cancellationToken), cancellationToken);
        return new CommandResult();
    }
}

/// <summary>
/// Writes the plan of an update and starts its helper container from the agent's own image. Returns once the helper
/// has started; it carries on without the agent, which it may itself replace.
/// </summary>
public sealed class UpdateSystemContainersHandler(
    ISystemUpdateDocker docker,
    SystemUpdateStore store,
    OwnContainerLocator ownContainer,
    IOptions<AgentOptions> options,
    TimeProvider time,
    ILogger<UpdateSystemContainersHandler> logger)
    : AgentCommandHandler<UpdateSystemContainers>(logger)
{
    public const int MaxContainers = 8;
    public const int DefaultHealthTimeoutSeconds = 180;
    public const int MaxHealthTimeoutSeconds = 1800;

    /// <summary>Where the helper finds the Docker socket.</summary>
    public const string SocketPath = "/var/run/docker.sock";

    /// <summary>Where the aggregator keeps its database, in its container.</summary>
    public const string AggregatorDataDirectory = "/data";

    /// <summary>Where the helper mounts the aggregator's data directory for a rollback.</summary>
    public const string RestoreRoot = "/restore";

    private static readonly SemaphoreSlim Gate = new(1, 1);

    protected override async Task<CommandResult> ExecuteAsync(
        UpdateSystemContainers command, ICommandProgress progress, CancellationToken cancellationToken)
    {
        if (!SystemUpdateStore.IsValidId(command.UpdateId))
        {
            throw new InvalidCommandArgumentException("The update id must be a UUID in lower case.");
        }

        var tag = SystemUpdateChecks.ValidateTag(command.Tag);
        if (command.ContainerIds.Count is 0 or > MaxContainers || command.ContainerIds.Distinct().Count() != command.ContainerIds.Count)
        {
            throw new InvalidCommandArgumentException($"Name between 1 and {MaxContainers} different containers.");
        }

        if (command.HealthTimeoutSeconds is < 0 or > MaxHealthTimeoutSeconds)
        {
            throw new InvalidCommandArgumentException($"The health timeout must be between 0 and {MaxHealthTimeoutSeconds} seconds.");
        }

        if (!await Gate.WaitAsync(0, cancellationToken))
        {
            throw new SystemUpdateBusyException();
        }

        try
        {
            return await StartAsync(command, tag, progress, cancellationToken);
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task<CommandResult> StartAsync(
        UpdateSystemContainers command, string tag, ICommandProgress progress, CancellationToken cancellationToken)
    {
        if (store.Exists(command.UpdateId))
        {
            throw new InvalidCommandArgumentException("This update has already been started.");
        }

        var helpers = await docker.ListHelpersAsync(cancellationToken);
        if (helpers.Any(h => h.Running))
        {
            throw new SystemUpdateBusyException();
        }

        foreach (var exited in helpers)
        {
            await docker.RemoveHelperAsync(exited.Id, cancellationToken);
        }

        var own = await FindOwnContainerAsync(cancellationToken);
        var helperMounts = new List<SystemMount>
        {
            new("bind", OwnMount(own, m => m.Destination == SocketPath || m.Destination == "/run/docker.sock", "the Docker socket").Source, SocketPath, false),
        };

        // The data directory, where the plan and the status are, at the same path as in the agent.
        var dataDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.Value.DataDirectory));
        var dataMount = OwnMount(own, m => Path.TrimEndingDirectorySeparator(m.Destination) == dataDirectory, $"the data directory {dataDirectory}");
        helperMounts.Add(dataMount with { ReadOnly = false });

        var rollbackTag = "forest-rollback-" + command.UpdateId[..8];
        var targets = new List<SystemUpdateTarget>();
        foreach (var containerId in command.ContainerIds.Select(ContainerIds.Validate))
        {
            var container = await docker.InspectAsync(containerId, cancellationToken);
            var (component, reference) = SystemUpdateChecks.Check(container, containerId, tag);
            if (component == "agent" && container!.Id != own.Id)
            {
                throw new InvalidCommandArgumentException($"Container '{container.Name}' is another agent: an agent updates only itself.");
            }

            var labels = container!.Labels;
            string Label(string key) => labels.TryGetValue(key, out var value) ? value : "";
            var project = Label(ContainerInfoMapper.ProjectLabel);
            var service = Label(ContainerInfoMapper.ServiceLabel);
            var workingDirectory = Label(ContainerInfoMapper.WorkingDirectoryLabel);
            var configFiles = Split(Label(ContainerInfoMapper.ConfigFilesLabel));
            var envFiles = Split(Label(ContainerInfoMapper.EnvFilesLabel));
            if (project.Length == 0 || service.Length == 0 || !Path.IsPathFullyQualified(workingDirectory) || configFiles.Count == 0
                || !configFiles.Concat(envFiles).All(Path.IsPathFullyQualified))
            {
                throw new InvalidCommandArgumentException(
                    $"Container '{container.Name}' was not started by docker compose from files on this host, so it cannot be updated from here.");
            }

            if (await docker.FindImageIdAsync($"{reference.Repository}:{tag}", cancellationToken) is null)
            {
                throw new InvalidCommandArgumentException($"{reference.Repository}:{tag} is not on this host; pull it first.");
            }

            // The project's files, read-only, at their own paths: compose reads them in the helper as on the host.
            foreach (var directory in new[] { workingDirectory }.Concat(configFiles.Concat(envFiles).Select(f => Path.GetDirectoryName(f)!)))
            {
                if (!helperMounts.Any(m => m.Type == "bind" && AgentOptions.PathContains(m.Destination, directory)))
                {
                    helperMounts.Add(new SystemMount("bind", directory, directory, true));
                }
            }

            string? restoreDirectory = null;
            if (component == "aggregator" && container.Mounts.FirstOrDefault(m => m.Destination == AggregatorDataDirectory) is { } data)
            {
                restoreDirectory = $"{RestoreRoot}/{targets.Count}";
                helperMounts.Add(data with { Destination = restoreDirectory, ReadOnly = false });
            }

            targets.Add(new SystemUpdateTarget(
                container.Id, container.Name, component, project, service, workingDirectory, configFiles, envFiles,
                reference.Repository, reference.Tag, tag, container.ImageId, rollbackTag, restoreDirectory));
        }

        store.Prune();
        var plan = new SystemUpdatePlan(
            command.UpdateId,
            targets,
            command.HealthTimeoutSeconds == 0 ? DefaultHealthTimeoutSeconds : command.HealthTimeoutSeconds,
            time.GetUtcNow());
        store.WritePlan(plan);
        store.WriteProgress(plan.UpdateId, new SystemUpdateProgress(SystemUpdateState.Running, [Stamp("Starting the helper")], []));

        var helperId = await docker.StartHelperAsync(
            new HelperContainerSpec(
                "forest-update-" + command.UpdateId[..8],
                own.ImageId,
                [UpdateHelper.Command, store.PlanPath(plan.UpdateId)],
                helperMounts,
                plan.UpdateId),
            cancellationToken);
        await progress.ReportAsync($"Started helper {helperId[..Math.Min(12, helperId.Length)]} for {string.Join(", ", targets.Select(t => t.Name))}", cancellationToken);
        return new CommandResult();
    }

    private async Task<SystemContainer> FindOwnContainerAsync(CancellationToken cancellationToken)
    {
        var ownId = ownContainer.FindId()
            ?? throw new DockerCommandFailedException("The agent does not run in a container, so it cannot start an update helper.");
        return await docker.InspectAsync(ownId, cancellationToken)
            ?? throw new DockerCommandFailedException("The agent cannot find its own container.");
    }

    private static SystemMount OwnMount(SystemContainer own, Func<SystemMount, bool> match, string what) =>
        own.Mounts.FirstOrDefault(match)
            ?? throw new DockerCommandFailedException($"The agent's container does not mount {what}, which the update helper needs.");

    private string Stamp(string line) => UpdateHelper.Stamp(time.GetUtcNow(), line);

    private static List<string> Split(string value) =>
        [.. value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];
}

/// <summary>Reads what the helper of an update has done; a helper that is gone without finishing makes it failed.</summary>
public sealed class GetSystemUpdateHandler(ISystemUpdateDocker docker, SystemUpdateStore store, ILogger<GetSystemUpdateHandler> logger)
    : AgentCommandHandler<GetSystemUpdate>(logger)
{
    protected override async Task<CommandResult> ExecuteAsync(GetSystemUpdate command, ICommandProgress progress, CancellationToken cancellationToken)
    {
        if (!SystemUpdateStore.IsValidId(command.UpdateId) || !store.Exists(command.UpdateId))
        {
            throw new SystemUpdateNotFoundException();
        }

        var current = store.ReadProgress(command.UpdateId)
            ?? new SystemUpdateProgress(SystemUpdateState.Running, [], []);
        if (current.State == SystemUpdateState.Running)
        {
            var helpers = await docker.ListHelpersAsync(cancellationToken);
            if (!helpers.Any(h => h.UpdateId == command.UpdateId && h.Running))
            {
                // Read again: the helper may have written its last state just before it exited.
                current = store.ReadProgress(command.UpdateId) ?? current;
                if (current.State == SystemUpdateState.Running)
                {
                    current = current with
                    {
                        State = SystemUpdateState.Failed,
                        Log = [.. current.Log, "The helper stopped before it finished; see its container's log (forest-update-…)."],
                    };
                }
            }
        }

        var status = new SystemUpdateStatus { State = current.State };
        status.Log.AddRange(current.Log);
        status.UpdatedContainerIds.AddRange(current.UpdatedContainerIds);
        return new CommandResult { SystemUpdate = status };
    }
}

public sealed class SystemUpdateBusyException()
    : AgentCommandException(ErrorCode.Busy, "Another update is running on this host.");

public sealed class SystemUpdateNotFoundException()
    : AgentCommandException(ErrorCode.NotFound, "This host knows no such update.");

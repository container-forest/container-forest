using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.SystemUpdates;

namespace ContainerForest.Aggregator.Application.SystemUpdates;

/// <summary>A running part of container-forest, as its host reports it.</summary>
/// <param name="Image">The reference its compose file names; the moving tag the update keeps.</param>
/// <param name="FromLabel">What it runs, for people: "0.8.2", "main @ 1a2b3c4", or the tag when its image has no labels.</param>
/// <param name="DataHostPath">The aggregator only: where its data directory is on the host, when that is a mount.</param>
public sealed record SystemComponentInstance(
    SystemComponent Component,
    string ContainerId,
    string ContainerName,
    string? Project,
    string? Service,
    string Image,
    ImageTrack Track,
    string? Revision,
    string? Version,
    string FromLabel,
    bool Running,
    string? DataHostPath);

/// <param name="Problem">Why its components are unknown: it is offline, or its agent is older than the self-update.</param>
public sealed record SystemHost(
    EnvironmentId Id, string Name, bool Online, string? AgentVersion, string? Problem, IReadOnlyList<SystemComponentInstance> Components);

/// <summary>Finds the parts of container-forest on every connected host by their images' component labels (ADR-0027).</summary>
public sealed class SystemComponentDiscovery(IEnvironmentRepository environments, IAgentChannel agents, ILocalBackupWriter backups)
{
    public const string TooOldProblem =
        "No part of container-forest was recognised here: the agent or its image is older than self-updates. Update this agent by hand once.";

    public async Task<IReadOnlyList<SystemHost>> DiscoverAsync(CancellationToken cancellationToken)
    {
        var all = await environments.ListAsync(cancellationToken);
        var hosts = await Task.WhenAll(all.Select(async environment =>
        {
            if (!agents.IsOnline(environment.Id))
            {
                return new SystemHost(environment.Id, environment.Name, false, environment.AgentVersion, "The agent is offline.", []);
            }

            try
            {
                var components = await FindAsync(environment.Id, cancellationToken);
                return new SystemHost(
                    environment.Id, environment.Name, true, environment.AgentVersion, components.Count == 0 ? TooOldProblem : null, components);
            }
            catch (AgentException exception)
            {
                return new SystemHost(environment.Id, environment.Name, true, environment.AgentVersion, exception.Message, []);
            }
        }));
        return hosts.OrderBy(h => h.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The current container of a component's compose service: recreating a container changes its id.</summary>
    public async Task<string?> FindContainerAsync(
        EnvironmentId environmentId, SystemComponent component, string? project, string? service, CancellationToken cancellationToken)
    {
        var containers = await agents.ListContainersAsync(environmentId, cancellationToken);
        return containers.FirstOrDefault(c =>
            SystemComponents.Parse(c.Component) == component && c.StackName == project && c.ServiceName == service)?.Id;
    }

    private async Task<IReadOnlyList<SystemComponentInstance>> FindAsync(EnvironmentId environmentId, CancellationToken cancellationToken)
    {
        var containers = await agents.ListContainersAsync(environmentId, cancellationToken);
        var found = new List<SystemComponentInstance>();
        foreach (var container in containers)
        {
            if (SystemComponents.Parse(container.Component) is not { } component)
            {
                continue;
            }

            // The list may show an image id after a manual pull; inspect has the reference from the compose file.
            var inspection = await agents.InspectContainerAsync(environmentId, container.Id, cancellationToken);
            var tag = SystemImageTag.Parse(inspection.Image);
            found.Add(new SystemComponentInstance(
                component,
                container.Id,
                container.Name,
                container.StackName,
                container.ServiceName,
                inspection.Image,
                tag.Track,
                container.ImageRevision,
                container.ImageVersion,
                FromLabel(container, tag),
                container.State == ContainerState.Running,
                component == SystemComponent.Aggregator ? DataMount(inspection) : null));
        }

        return found.OrderBy(c => c.Component).ThenBy(c => c.ContainerName, StringComparer.Ordinal).ToList();
    }

    private string? DataMount(ContainerInspection inspection)
    {
        var mount = inspection.Mounts.FirstOrDefault(m => m.Destination.TrimEnd('/') == backups.DataDirectory.TrimEnd('/'));
        return mount switch
        {
            { Type: "bind", Source: { } source } => source,
            { Type: "volume", Name: { } name } => $"volume {name}",
            _ => null,
        };
    }

    public static string FromLabel(ContainerSnapshot container, SystemImageTag tag) => container switch
    {
        { ImageVersion: { } version } when version != "main" => version,
        { ImageRevision: { Length: >= 7 } revision } => $"main @ {revision[..7]}",
        _ => tag.Tag ?? "unknown",
    };
}

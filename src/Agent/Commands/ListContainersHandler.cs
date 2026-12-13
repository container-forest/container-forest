using ContainerForest.Agent.Docker;
using ContainerForest.Contracts.Agent;

namespace ContainerForest.Agent.Commands;

public sealed class ListContainersHandler(IDockerGateway docker, ILogger<ListContainersHandler> logger)
    : AgentCommandHandler<ListContainers>(logger)
{
    protected override async Task<CommandResult> ExecuteAsync(
        ListContainers command, ICommandProgress progress, CancellationToken cancellationToken)
    {
        var containers = await docker.ListContainersAsync(cancellationToken);
        return new CommandResult { Containers = new ContainerList { Items = { containers } } };
    }
}

/// <summary>docker inspect of one container for the panel's Details tab; environment values never leave the agent.</summary>
public sealed class InspectContainerHandler(IDockerGateway docker, ILogger<InspectContainerHandler> logger)
    : AgentCommandHandler<InspectContainer>(logger)
{
    protected override async Task<CommandResult> ExecuteAsync(
        InspectContainer command, ICommandProgress progress, CancellationToken cancellationToken)
    {
        var containerId = ContainerIds.Validate(command.ContainerId);
        return new CommandResult { ContainerDetails = await docker.InspectContainerAsync(containerId, cancellationToken) };
    }
}

using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.SystemUpdates;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Contracts.Agent;

namespace ContainerForest.Aggregator.Infrastructure.Agents;

/// <summary>The self-update commands (ADR-0027).</summary>
internal sealed partial class GrpcAgentChannel : ISystemUpdateChannel
{
    public Task PullAsync(EnvironmentId environmentId, string containerId, string tag, Action<string> onProgress, CancellationToken cancellationToken) =>
        SendAsync(
            environmentId,
            new ControllerMessage { PullSystemImage = new PullSystemImage { ContainerId = containerId, Tag = tag } },
            options.Value.StackCommandTimeout,
            cancellationToken,
            onProgress);

    public async Task StartAsync(
        EnvironmentId environmentId,
        string updateId,
        IReadOnlyList<string> containerIds,
        string tag,
        TimeSpan healthTimeout,
        CancellationToken cancellationToken)
    {
        var command = new UpdateSystemContainers
        {
            UpdateId = updateId,
            Tag = tag,
            HealthTimeoutSeconds = Seconds(healthTimeout),
        };
        command.ContainerIds.AddRange(containerIds);
        await SendAsync(environmentId, new ControllerMessage { UpdateSystemContainers = command }, options.Value.CommandTimeout, cancellationToken);
        await live.ContainersChangedAsync(environmentId);
    }

    public async Task<AgentUpdateStatus> GetStatusAsync(EnvironmentId environmentId, string updateId, CancellationToken cancellationToken)
    {
        var result = await SendAsync(
            environmentId,
            new ControllerMessage { GetSystemUpdate = new GetSystemUpdate { UpdateId = updateId } },
            options.Value.CommandTimeout,
            cancellationToken);
        if (result.PayloadCase != CommandResult.PayloadOneofCase.SystemUpdate)
        {
            throw new AgentCommandFailedException(environmentId, AgentErrorKind.Internal, "Agent returned no update status.");
        }

        var status = result.SystemUpdate;
        var state = status.State switch
        {
            SystemUpdateState.Running => AgentUpdateState.Running,
            SystemUpdateState.Succeeded => AgentUpdateState.Succeeded,
            SystemUpdateState.RolledBack => AgentUpdateState.RolledBack,
            _ => AgentUpdateState.Failed,
        };
        return new AgentUpdateStatus(state, [.. status.Log], [.. status.UpdatedContainerIds]);
    }
}

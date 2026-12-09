using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.Stacks;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Containers;

/// <summary>A container's configuration for the panel's Details tab, as the current user is allowed to read it.</summary>
/// <remarks>
/// Environment values never reach the aggregator, but a command line, a label or a health check's output can still hold
/// a secret an application was given that way, as its log can. So reading it takes the same permission as reading the
/// log, not just seeing the container.
/// </remarks>
public sealed class ContainerInspectionService(
    CurrentActor currentActor,
    IEnvironmentRepository environments,
    IStackRepository stacks,
    IRoleAssignmentRepository roleAssignments,
    IAgentChannel agents)
{
    /// <param name="containerId">Full id, exact name or unique id prefix, see <see cref="ContainerLookup"/>.</param>
    public async Task<ContainerInspection> InspectAsync(EnvironmentId environmentId, string containerId, CancellationToken cancellationToken)
    {
        var actor = await currentActor.GetAsync(cancellationToken);
        var environment = await environments.FindAsync(environmentId, cancellationToken);
        var assignments = await roleAssignments.ListForUserAsync(actor.Id, cancellationToken);

        // As for logs: an invisible environment is missing, and the agent is not asked anything.
        if (environment is null || !AccessPolicy.CanSee(actor, environment, assignments))
        {
            throw new NotFoundException("Environment", environmentId);
        }

        var container = ContainerLookup.Find(await agents.ListContainersAsync(environment.Id, cancellationToken), containerId);
        var stack = container.StackName is { } name && StackName.TryParse(name, out var stackName)
            ? await stacks.FindByNameAsync(environment.Id, stackName, cancellationToken)
            : null;

        var visible = stack is not null
            ? AccessPolicy.CanSee(actor, environment, stack, assignments)
            : AccessPolicy.CanPerform(actor, environment, assignments, Permission.View);
        if (!visible)
        {
            throw new NotFoundException("Container", $"'{containerId}'");
        }

        var mayRead = stack is not null
            ? AccessPolicy.CanPerform(actor, environment, stack, assignments, Permission.ViewLogs)
            : AccessPolicy.CanPerform(actor, environment, assignments, Permission.ViewLogs);
        if (!mayRead)
        {
            throw new AccessDeniedException($"The details of '{container.Name}' require the Viewer role or higher.");
        }

        return await agents.InspectContainerAsync(environment.Id, container.Id, cancellationToken);
    }
}

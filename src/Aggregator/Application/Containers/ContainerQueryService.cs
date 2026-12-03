using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.Stacks;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Containers;

/// <param name="CanControl">
/// Whether the user may start, stop and restart it. Only for hiding buttons: every action is checked again.
/// </param>
/// <param name="CanRemove">Whether the user may remove it once it is stopped (Deploy); for hiding buttons only.</param>
/// <param name="CanExec">
/// Whether the user may open a terminal in it (ADR-0022): Editor, a token with the exec right, not a system container,
/// and an agent with exec turned on. For hiding buttons only.
/// </param>
/// <param name="CanAttach">Whether the user may watch its console (attach without input, Operator); for hiding buttons only.</param>
/// <param name="IsSystem">
/// A part of container-forest itself: labelled so, or in a system stack. Only starting it is allowed.
/// </param>
public sealed record VisibleContainer(ContainerSnapshot Container, bool CanControl, bool IsSystem, bool CanRemove = false, bool CanExec = false, bool CanAttach = false);

/// <summary>Containers of an environment, limited to what the current user may see.</summary>
public sealed class ContainerQueryService(
    CurrentActor currentActor,
    IEnvironmentRepository environments,
    IStackRepository stacks,
    IRoleAssignmentRepository roleAssignments,
    IAgentChannel agents)
{
    /// <summary>
    /// A container of a managed stack is visible with a role on that stack or its environment; any other
    /// container needs a role on the environment as a whole.
    /// </summary>
    public async Task<IReadOnlyList<VisibleContainer>> ListAsync(EnvironmentId environmentId, CancellationToken cancellationToken)
    {
        var user = await currentActor.GetAsync(cancellationToken);
        var assignments = await roleAssignments.ListForUserAsync(user.Id, cancellationToken);

        // Checked before contacting the agent, like container commands.
        var environment = await environments.FindAsync(environmentId, cancellationToken);
        if (environment is null || !AccessPolicy.CanSee(user, environment, assignments))
        {
            throw new NotFoundException("Environment", environmentId);
        }

        var containers = await agents.ListContainersAsync(environment.Id, cancellationToken);
        var terminals = agents.GetTerminalSupport(environment.Id);
        var managedStacks = (await stacks.ListByEnvironmentAsync(environment.Id, cancellationToken))
            .ToDictionary(s => s.Name.Value, StringComparer.Ordinal);

        var visible = new List<VisibleContainer>();
        foreach (var container in containers)
        {
            var stack = container.StackName is { } name ? managedStacks.GetValueOrDefault(name) : null;
            if (Can(user, environment, stack, assignments, Permission.View))
            {
                var isSystem = container.IsSystem || stack is { IsSystem: true };
                visible.Add(new VisibleContainer(
                    container,
                    Can(user, environment, stack, assignments, Permission.ControlContainers),
                    isSystem,
                    Can(user, environment, stack, assignments, Permission.Deploy),
                    !isSystem && terminals == AgentTerminalSupport.Full && user.Scope.CanExec
                        && Can(user, environment, stack, assignments, Permission.Exec),
                    !isSystem && terminals != AgentTerminalSupport.None
                        && Can(user, environment, stack, assignments, Permission.AttachReadOnly)));
            }
        }

        return visible;
    }

    private static bool Can(
        Actor user, DockerEnvironment environment, Stack? stack, IReadOnlyList<RoleAssignment> assignments, Permission permission) =>
        stack is not null
            ? AccessPolicy.CanPerform(user, environment, stack, assignments, permission)
            : AccessPolicy.CanPerform(user, environment, assignments, permission);
}

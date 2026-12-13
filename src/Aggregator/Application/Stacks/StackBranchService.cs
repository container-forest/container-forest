using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.Repositories;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Stacks;

/// <summary>Where the stack's branch is compared with what the stack runs.</summary>
/// <param name="Head">The branch head the aggregator has just fetched.</param>
/// <param name="CommitsAhead">
/// Commits reachable from the head and not from the deployed commit: 0 when the stack runs the head. Null when they
/// cannot be counted: nothing was deployed yet, the deployed commit is not in the clone (the stack moved to another
/// repository), or there are more than <see cref="StackBranchService.MaxCommitsAhead"/>; see <paramref name="MoreAhead"/>.
/// </param>
/// <param name="MoreAhead">The head descends from the deployed commit by more than <see cref="StackBranchService.MaxCommitsAhead"/> commits.</param>
public sealed record StackBranchStatus(CommitSha Head, int? CommitsAhead, bool MoreAhead);

/// <summary>
/// Fetches a stack's branch to show how far it is ahead of the deployed commit. Anyone who sees the stack may ask:
/// the answer names a commit of a repository they already see in the stack's history.
/// </summary>
public sealed class StackBranchService(
    CurrentActor currentActor,
    IEnvironmentRepository environments,
    IStackRepository stacks,
    IRoleAssignmentRepository roleAssignments,
    IGitRepositoryRepository repositories,
    IGitConnectionRepository connections,
    IGitSource git,
    ICommitInspector inspector,
    ISecretProtector protector)
{
    public const int MaxCommitsAhead = 99;

    /// <exception cref="NotFoundException">No such stack visible to the user.</exception>
    /// <exception cref="DomainConflictException">The repository or the branch cannot be fetched.</exception>
    public async Task<StackBranchStatus> GetAsync(StackId stackId, CancellationToken cancellationToken)
    {
        var actor = await currentActor.GetAsync(cancellationToken);
        var stack = await stacks.FindAsync(stackId, cancellationToken);
        var environment = stack is null ? null : await environments.FindAsync(stack.EnvironmentId, cancellationToken);
        var assignments = await roleAssignments.ListForUserAsync(actor.Id, cancellationToken);
        if (stack is null || environment is null || !AccessPolicy.CanSee(actor, environment, stack, assignments))
        {
            throw new NotFoundException("Stack", stackId);
        }

        var repository = await repositories.GetAsync(stack.RepositoryId, cancellationToken);
        var connection = repository.ConnectionId is { } id ? await connections.FindAsync(id, cancellationToken) : null;
        if (!repository.IsUsableIn(environment.Id, connection))
        {
            throw new DomainConflictException(
                $"Environment '{environment.Name}' may not use repository '{repository.Name}' through its connection.");
        }

        CommitSha head;
        try
        {
            head = await git.FetchAsync(repository, GitAccessResolver.ForFetch(connection, protector), stack.Branch, cancellationToken);
        }
        catch (DeploymentFailedException ex)
        {
            throw new DomainConflictException(ex.Message);
        }

        if (stack.DeployedCommit is not { } deployed)
        {
            return new StackBranchStatus(head, null, MoreAhead: false);
        }

        if (deployed == head)
        {
            return new StackBranchStatus(head, 0, MoreAhead: false);
        }

        try
        {
            var messages = await inspector.MessagesSinceAsync(repository, head, deployed, MaxCommitsAhead, cancellationToken);
            if (messages is not null)
            {
                return new StackBranchStatus(head, messages.Count, MoreAhead: false);
            }

            var descends = await inspector.DescendsFromAsync(repository, head, deployed, cancellationToken);
            return new StackBranchStatus(head, null, MoreAhead: descends);
        }
        catch (DeploymentFailedException)
        {
            return new StackBranchStatus(head, null, MoreAhead: false);
        }
    }
}

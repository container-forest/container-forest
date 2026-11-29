using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Domain.Deployments;

/// <summary>
/// A commit the aggregator wrote on top of an endorsed parent (ADR-0020, item 4): an image update (ADR-0015) or a secret
/// edit. Its record says exactly what changed and on whose behalf; the commit is endorsed when the commit itself matches
/// the record and its parent is endorsed, never by the aggregator's signature.
/// </summary>
public interface IAggregatorCommitRecord
{
    StackId StackId { get; }

    CommitSha Commit { get; }

    /// <summary>The commit's only parent: the branch head the change was made on.</summary>
    CommitSha Parent { get; }
}

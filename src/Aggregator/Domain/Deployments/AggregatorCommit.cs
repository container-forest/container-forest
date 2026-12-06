using ContainerForest.Aggregator.Domain.Common;

namespace ContainerForest.Aggregator.Domain.Deployments;

/// <summary>
/// A commit the aggregator wrote on top of an endorsed parent (ADR-0020, item 4): an image update (ADR-0015), a secret
/// edit, or a re-encryption (ADR-0024). Its record says exactly what changed and on whose behalf; the commit is endorsed
/// when the commit itself matches the record and its parent is endorsed, never by the aggregator's signature.
/// Image updates and secret edits belong to a stack, re-encryptions to a repository branch.
/// </summary>
public interface IAggregatorCommitRecord
{
    CommitSha Commit { get; }

    /// <summary>The commit's only parent: the branch head the change was made on.</summary>
    CommitSha Parent { get; }
}

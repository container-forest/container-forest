using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Stacks;

/// <summary>Records of the file edit commits the aggregator made (ADR-0028).</summary>
public interface IFileEditRecordRepository : IRepository<FileEditRecord, FileEditRecordId>
{
    Task<FileEditRecord?> FindByCommitAsync(StackId stackId, CommitSha commit, CancellationToken cancellationToken);
}

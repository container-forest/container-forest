using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Secrets;
using ContainerForest.Aggregator.Domain.Stacks;
using Microsoft.EntityFrameworkCore;

namespace ContainerForest.Aggregator.Infrastructure.Persistence;

internal sealed class SecretEditRecordRepository(AggregatorDbContext db)
    : EfRepository<SecretEditRecord, SecretEditRecordId>(db), ISecretEditRecordRepository
{
    public Task<SecretEditRecord?> FindByCommitAsync(StackId stackId, CommitSha commit, CancellationToken cancellationToken) =>
        Set.SingleOrDefaultAsync(r => r.StackId == stackId && r.Commit == commit, cancellationToken);
}

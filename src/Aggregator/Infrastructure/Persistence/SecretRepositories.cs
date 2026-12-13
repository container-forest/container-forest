using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Application.Stacks;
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

internal sealed class RecoveryKeyRepository(AggregatorDbContext db)
    : EfRepository<RecoveryKey, RecoveryKeyId>(db), IRecoveryKeyRepository
{
    public async Task<IReadOnlyList<RecoveryKey>> ListAsync(CancellationToken cancellationToken) =>
        (await Set.ToListAsync(cancellationToken)).OrderBy(k => k.IsRemoved).ThenBy(k => k.Name, StringComparer.Ordinal).ToList();

    public Task<RecoveryKey?> FindActiveByNameAsync(string name, CancellationToken cancellationToken) =>
        Set.SingleOrDefaultAsync(k => k.Name == name && k.RemovedAt == null, cancellationToken);

    public Task<RecoveryKey?> FindActiveByRecipientAsync(string recipient, CancellationToken cancellationToken) =>
        Set.SingleOrDefaultAsync(k => k.Recipient == recipient && k.RemovedAt == null, cancellationToken);
}

internal sealed class ReencryptionRecordRepository(AggregatorDbContext db)
    : EfRepository<ReencryptionRecord, ReencryptionRecordId>(db), IReencryptionRecordRepository
{
    public Task<ReencryptionRecord?> FindByCommitAsync(RepositoryId repositoryId, CommitSha commit, CancellationToken cancellationToken) =>
        Set.SingleOrDefaultAsync(r => r.RepositoryId == repositoryId && r.Commit == commit, cancellationToken);
}

internal sealed class FileEditRecordRepository(AggregatorDbContext db)
    : EfRepository<FileEditRecord, FileEditRecordId>(db), IFileEditRecordRepository
{
    public Task<FileEditRecord?> FindByCommitAsync(StackId stackId, CommitSha commit, CancellationToken cancellationToken) =>
        Set.SingleOrDefaultAsync(r => r.StackId == stackId && r.Commit == commit, cancellationToken);
}

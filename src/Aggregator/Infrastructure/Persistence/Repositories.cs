using ContainerForest.Aggregator.Domain.Settings;
using ContainerForest.Aggregator.Domain.Backups;
using ContainerForest.Aggregator.Application.Settings;
using ContainerForest.Aggregator.Application.Backups;
using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.Notifications;
using ContainerForest.Aggregator.Application.Policies;
using ContainerForest.Aggregator.Application.Registries;
using ContainerForest.Aggregator.Application.Repositories;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Application.Stacks;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Deployments;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.Notifications;
using ContainerForest.Aggregator.Domain.Policies;
using ContainerForest.Aggregator.Domain.Repositories;
using ContainerForest.Aggregator.Domain.Stacks;
using ContainerForest.Aggregator.Application.SystemUpdates;
using ContainerForest.Aggregator.Domain.SystemUpdates;
using Microsoft.EntityFrameworkCore;

namespace ContainerForest.Aggregator.Infrastructure.Persistence;

internal class EfRepository<TEntity, TId>(AggregatorDbContext db) : IRepository<TEntity, TId>
    where TEntity : Entity<TId>
    where TId : struct, IStronglyTypedId<TId>
{
    protected AggregatorDbContext Db { get; } = db;

    protected DbSet<TEntity> Set => Db.Set<TEntity>();

    public async Task<TEntity?> FindAsync(TId id, CancellationToken cancellationToken) =>
        await Set.FindAsync([id], cancellationToken);

    public async Task<TEntity> GetAsync(TId id, CancellationToken cancellationToken) =>
        await FindAsync(id, cancellationToken) ?? throw new NotFoundException(typeof(TEntity).Name, id);

    public void Add(TEntity entity) => Set.Add(entity);

    public void Remove(TEntity entity) => Set.Remove(entity);
}

internal sealed class EnvironmentRepository(AggregatorDbContext db)
    : EfRepository<DockerEnvironment, EnvironmentId>(db), IEnvironmentRepository
{
    public Task<DockerEnvironment?> FindByEnrollmentTokenHashAsync(string tokenHash, CancellationToken cancellationToken) =>
        Set.SingleOrDefaultAsync(e => e.EnrollmentTokenHash == tokenHash, cancellationToken);

    public async Task<IReadOnlyList<DockerEnvironment>> ListAsync(CancellationToken cancellationToken) =>
        await Set.OrderBy(e => e.Name).ToListAsync(cancellationToken);

    public Task<bool> NameExistsAsync(string name, CancellationToken cancellationToken) =>
        Set.AnyAsync(e => e.Name == name, cancellationToken);
}

internal sealed class StackRepository(AggregatorDbContext db) : EfRepository<Stack, StackId>(db), IStackRepository
{
    public Task<Stack?> FindByNameAsync(EnvironmentId environmentId, StackName name, CancellationToken cancellationToken) =>
        Set.SingleOrDefaultAsync(s => s.EnvironmentId == environmentId && s.Name == name, cancellationToken);

    public async Task<IReadOnlyList<Stack>> ListByEnvironmentAsync(EnvironmentId environmentId, CancellationToken cancellationToken) =>
        await Set.Where(s => s.EnvironmentId == environmentId).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Stack>> ListDeployedOnPushAsync(
        RepositoryId repositoryId, BranchName branch, CancellationToken cancellationToken) =>
        await Set.Where(s => s.RepositoryId == repositoryId && s.Branch == branch && s.DeployOnPush).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Stack>> ListByRepositoryAsync(RepositoryId repositoryId, CancellationToken cancellationToken) =>
        await Set.Where(s => s.RepositoryId == repositoryId).ToListAsync(cancellationToken);
}

internal sealed class UserRepository(AggregatorDbContext db) : EfRepository<User, UserId>(db), IUserRepository
{
    public Task<User?> FindByUserNameAsync(string userName, CancellationToken cancellationToken) =>
        Set.SingleOrDefaultAsync(u => u.UserName == userName, cancellationToken);

    // The column's NOCASE collation orders names regardless of case.
    public async Task<IReadOnlyList<User>> ListAsync(CancellationToken cancellationToken) =>
        await Set.OrderBy(u => u.UserName).ToListAsync(cancellationToken);

    public Task<int> CountActiveAdministratorsAsync(CancellationToken cancellationToken) =>
        Set.CountAsync(u => u.IsAdmin && u.IsActive, cancellationToken);
}

internal sealed class DiscordLinkRepository(AggregatorDbContext db) : EfRepository<DiscordLink, UserId>(db), IDiscordLinkRepository
{
    public Task<DiscordLink?> FindByDiscordUserAsync(ulong discordUserId, CancellationToken cancellationToken) =>
        Set.SingleOrDefaultAsync(l => l.DiscordUserId == discordUserId, cancellationToken);

    public Task<DiscordLink?> FindByCodeHashAsync(string codeHash, CancellationToken cancellationToken) =>
        Set.SingleOrDefaultAsync(l => l.PendingCodeHash == codeHash, cancellationToken);
}

internal sealed class ApiTokenRepository(AggregatorDbContext db) : EfRepository<ApiToken, ApiTokenId>(db), IApiTokenRepository
{
    public Task<ApiToken?> FindByHashAsync(string tokenHash, CancellationToken cancellationToken) =>
        Set.SingleOrDefaultAsync(t => t.TokenHash == tokenHash, cancellationToken);

    // Ids are version 7 GUIDs, but SQLite compares them as text; the creation time orders reliably.
    public async Task<IReadOnlyList<ApiToken>> ListForUserAsync(UserId userId, CancellationToken cancellationToken) =>
        await Set.Where(t => t.UserId == userId).OrderByDescending(t => t.CreatedAt).ToListAsync(cancellationToken);

    public Task<int> CountForUserAsync(UserId userId, CancellationToken cancellationToken) =>
        Set.CountAsync(t => t.UserId == userId, cancellationToken);
}

internal sealed class SigningKeyRepository(AggregatorDbContext db) : EfRepository<SigningKey, SigningKeyId>(db), ISigningKeyRepository
{
    public Task<SigningKey?> FindByFingerprintAsync(string fingerprint, CancellationToken cancellationToken) =>
        Set.SingleOrDefaultAsync(k => k.Fingerprint == fingerprint, cancellationToken);

    public async Task<IReadOnlyList<SigningKey>> ListForUserAsync(UserId userId, CancellationToken cancellationToken) =>
        await Set.Where(k => k.UserId == userId).OrderByDescending(k => k.CreatedAt).ToListAsync(cancellationToken);

    public Task<int> CountForUserAsync(UserId userId, CancellationToken cancellationToken) =>
        Set.CountAsync(k => k.UserId == userId, cancellationToken);
}

internal sealed class CliAuthorizationRepository(AggregatorDbContext db)
    : EfRepository<CliAuthorization, CliAuthorizationId>(db), ICliAuthorizationRepository
{
    public Task<CliAuthorization?> FindByDeviceCodeHashAsync(string deviceCodeHash, CancellationToken cancellationToken) =>
        Set.SingleOrDefaultAsync(a => a.DeviceCodeHash == deviceCodeHash, cancellationToken);

    public Task<CliAuthorization?> FindByUserCodeHashAsync(string userCodeHash, CancellationToken cancellationToken) =>
        Set.SingleOrDefaultAsync(a => a.UserCodeHash == userCodeHash, cancellationToken);

    public Task<int> CountUnexpiredAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        Set.CountAsync(a => a.ExpiresAt > now, cancellationToken);

    public Task RemoveExpiredAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        Set.Where(a => a.ExpiresAt <= now).ExecuteDeleteAsync(cancellationToken);
}

internal sealed class RoleAssignmentRepository(AggregatorDbContext db)
    : EfRepository<RoleAssignment, RoleAssignmentId>(db), IRoleAssignmentRepository
{
    public async Task<IReadOnlyList<RoleAssignment>> ListForUserAsync(UserId userId, CancellationToken cancellationToken) =>
        await Set.Where(a => a.UserId == userId).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<RoleAssignment>> ListAllAsync(CancellationToken cancellationToken) =>
        await Set.ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<RoleAssignment>> ListForEnvironmentAsync(EnvironmentId environmentId, CancellationToken cancellationToken)
    {
        var onEnvironment = await Db.Set<EnvironmentRoleAssignment>().Where(a => a.EnvironmentId == environmentId).ToListAsync(cancellationToken);
        var onStacks = await Db.Set<StackRoleAssignment>().Where(a => a.EnvironmentId == environmentId).ToListAsync(cancellationToken);
        return [.. onEnvironment, .. onStacks];
    }
}

internal sealed class GitRepositoryRepository(AggregatorDbContext db)
    : EfRepository<GitRepository, RepositoryId>(db), IGitRepositoryRepository
{
    public async Task<IReadOnlyList<GitRepository>> ListAsync(CancellationToken cancellationToken) =>
        await Set.OrderBy(r => r.Name).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<GitRepository>> ListByConnectionAsync(GitConnectionId connectionId, CancellationToken cancellationToken) =>
        await Set.Where(r => r.ConnectionId == connectionId).ToListAsync(cancellationToken);
}

internal sealed class GitConnectionRepository(AggregatorDbContext db)
    : EfRepository<GitConnection, GitConnectionId>(db), IGitConnectionRepository
{
    public async Task<IReadOnlyList<GitConnection>> ListAsync(CancellationToken cancellationToken) =>
        await Set.OrderBy(c => c.Name).ToListAsync(cancellationToken);

    public Task<bool> NameExistsAsync(string name, GitConnectionId? except, CancellationToken cancellationToken) =>
        Set.AnyAsync(c => c.Name == name && (except == null || c.Id != except), cancellationToken);
}

internal sealed class DeploymentRepository(AggregatorDbContext db)
    : EfRepository<Deployment, DeploymentId>(db), IDeploymentRepository
{
    private static readonly DeploymentStatus[] Unfinished = [DeploymentStatus.Queued, DeploymentStatus.Running];

    public Task<bool> HasUnfinishedAsync(StackId stackId, CancellationToken cancellationToken) =>
        Set.AnyAsync(d => d.StackId == stackId && Unfinished.Contains(d.Status), cancellationToken);

    public Task<Deployment?> FindUnfinishedAsync(StackId stackId, CancellationToken cancellationToken) =>
        Set.FirstOrDefaultAsync(d => d.StackId == stackId && Unfinished.Contains(d.Status), cancellationToken);

    public async Task<IReadOnlyList<Deployment>> ListUnfinishedAsync(CancellationToken cancellationToken) =>
        await Set.Where(d => Unfinished.Contains(d.Status)).ToListAsync(cancellationToken);

    public Task<bool> WasApprovedAsync(StackId stackId, CommitSha commit, CancellationToken cancellationToken) =>
        Set.AnyAsync(
            d => d.StackId == stackId && d.Commit == commit && d.Endorsement == CommitEndorsement.ApprovedUnsigned
                && d.Status == DeploymentStatus.Succeeded,
            cancellationToken);

    public Task<bool> HasSucceededAsync(StackId stackId, CommitSha commit, CancellationToken cancellationToken) =>
        Set.AnyAsync(d => d.StackId == stackId && d.Commit == commit && d.Status == DeploymentStatus.Succeeded, cancellationToken);

    public Task<Deployment?> FindByNumberAsync(StackId stackId, int number, CancellationToken cancellationToken) =>
        Set.FirstOrDefaultAsync(d => d.StackId == stackId && d.Number == number, cancellationToken);

    // The projection leaves the log out of the query.
    public async Task<IReadOnlyList<DeploymentSummary>> ListByStackAsync(
        StackId stackId, int limit, CancellationToken cancellationToken) =>
        await Set.Where(d => d.StackId == stackId)
            .OrderByDescending(d => d.QueuedAt)
            .Take(limit)
            .Select(d => new DeploymentSummary(
                d.Id, d.Status, d.Trigger, d.PullPolicy, d.Commit, d.QueuedAt, d.StartedAt, d.FinishedAt, d.Error, d.Endorsement, d.SignerName,
                d.Unchanged, d.Number, d.CommitSubject, d.RequestedByName))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<StackDeploymentSummary>> ListRecentAsync(
        IReadOnlyCollection<StackId> stackIds, int limit, CancellationToken cancellationToken) =>
        await Set.Where(d => stackIds.Contains(d.StackId))
            .OrderByDescending(d => d.QueuedAt)
            .Take(limit)
            .Select(d => new StackDeploymentSummary(d.StackId, new DeploymentSummary(
                d.Id, d.Status, d.Trigger, d.PullPolicy, d.Commit, d.QueuedAt, d.StartedAt, d.FinishedAt, d.Error, d.Endorsement, d.SignerName,
                d.Unchanged, d.Number, d.CommitSubject, d.RequestedByName)))
            .ToListAsync(cancellationToken);

    // Numbers grow within a stack (the unique index on StackId, Number), so the latest is the one with the highest.
    public async Task<IReadOnlyList<StackDeploymentSummary>> ListLatestAsync(
        IReadOnlyCollection<StackId> stackIds, CancellationToken cancellationToken) =>
        await Set.Where(d => stackIds.Contains(d.StackId)
                && d.Number == Set.Where(o => o.StackId == d.StackId).Max(o => o.Number))
            .Select(d => new StackDeploymentSummary(d.StackId, new DeploymentSummary(
                d.Id, d.Status, d.Trigger, d.PullPolicy, d.Commit, d.QueuedAt, d.StartedAt, d.FinishedAt, d.Error, d.Endorsement, d.SignerName,
                d.Unchanged, d.Number, d.CommitSubject, d.RequestedByName)))
            .ToListAsync(cancellationToken);
}

internal sealed class NotificationChannelRepository(AggregatorDbContext db)
    : EfRepository<NotificationChannel, NotificationChannelId>(db), INotificationChannelRepository
{
    public async Task<IReadOnlyList<NotificationChannel>> ListAsync(CancellationToken cancellationToken) =>
        await Set.OrderBy(c => c.Name).ToListAsync(cancellationToken);
}

internal sealed class NotificationRuleRepository(AggregatorDbContext db)
    : EfRepository<NotificationRule, NotificationRuleId>(db), INotificationRuleRepository
{
    public async Task<IReadOnlyList<NotificationRule>> ListActiveAsync(CancellationToken cancellationToken) =>
        await Set.Where(r => r.IsEnabled)
            .Join(Db.NotificationChannels.Where(c => c.IsEnabled), r => r.ChannelId, c => c.Id, (r, _) => r)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<NotificationRule>> ListByChannelAsync(
        NotificationChannelId channelId, CancellationToken cancellationToken) =>
        await Set.Where(r => r.ChannelId == channelId).OrderBy(r => r.CreatedAt).ToListAsync(cancellationToken);
}

internal sealed class NotificationRepository(AggregatorDbContext db)
    : EfRepository<Notification, NotificationId>(db), INotificationRepository
{
    public async Task<IReadOnlyList<Notification>> ListPendingAsync(CancellationToken cancellationToken) =>
        await Set.Where(n => n.Status == NotificationStatus.Pending).OrderBy(n => n.CreatedAt).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<Notification>> ListRecentAsync(int limit, CancellationToken cancellationToken) =>
        await Set.OrderByDescending(n => n.CreatedAt).Take(limit).ToListAsync(cancellationToken);
}

internal sealed class StoredSettingRepository(AggregatorDbContext db) : IStoredSettingRepository
{
    public async Task<IReadOnlyList<StoredSetting>> ListAsync(string section, CancellationToken cancellationToken) =>
        await db.StoredSettings.Where(s => s.Section == section).ToListAsync(cancellationToken);

    public void Add(StoredSetting setting) => db.StoredSettings.Add(setting);

    public void Remove(StoredSetting setting) => db.StoredSettings.Remove(setting);
}

internal sealed class BackupRunRepository(AggregatorDbContext db) : IBackupRunRepository
{
    public void Add(BackupRun run) => db.BackupRuns.Add(run);

    public async Task<IReadOnlyList<BackupRun>> ListRecentAsync(int limit, CancellationToken cancellationToken) =>
        await db.BackupRuns.OrderByDescending(r => r.FinishedAt).ThenByDescending(r => r.Id).Take(limit).ToListAsync(cancellationToken);

    public Task<BackupRun?> FindLastSucceededAsync(CancellationToken cancellationToken) =>
        db.BackupRuns.Where(r => r.Outcome == BackupOutcome.Succeeded)
            .OrderByDescending(r => r.FinishedAt)
            .FirstOrDefaultAsync(cancellationToken);

    public async Task RemoveOlderRunsAsync(int keep, CancellationToken cancellationToken)
    {
        var expired = await db.BackupRuns.OrderByDescending(r => r.FinishedAt).ThenByDescending(r => r.Id).Skip(keep)
            .Select(r => r.Id)
            .ToListAsync(cancellationToken);
        if (expired.Count > 0)
        {
            await db.BackupRuns.Where(r => expired.Contains(r.Id)).ExecuteDeleteAsync(cancellationToken);
        }
    }
}

internal sealed class UpdateRunRepository(AggregatorDbContext db) : IUpdateRunRepository
{
    public void Add(UpdateRun run) => db.UpdateRuns.Add(run);

    public async Task<UpdateRun?> FindAsync(UpdateRunId id, CancellationToken cancellationToken) =>
        await db.UpdateRuns.FindAsync([id], cancellationToken);

    public Task<UpdateRun?> FindActiveAsync(CancellationToken cancellationToken) =>
        db.UpdateRuns.Where(r => r.Status == UpdateRunStatus.Active).OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(cancellationToken);

    public Task<UpdateRun?> FindLatestAsync(CancellationToken cancellationToken) =>
        db.UpdateRuns.OrderByDescending(r => r.CreatedAt).FirstOrDefaultAsync(cancellationToken);
}

internal sealed class RegistryCredentialRepository(AggregatorDbContext db)
    : EfRepository<RegistryCredential, RegistryCredentialId>(db), IRegistryCredentialRepository
{
    public async Task<IReadOnlyList<RegistryCredential>> ListByEnvironmentAsync(EnvironmentId environmentId, CancellationToken cancellationToken) =>
        await Set.Where(c => c.EnvironmentId == environmentId).OrderBy(c => c.Server).ToListAsync(cancellationToken);

    public Task<RegistryCredential?> FindByServerAsync(EnvironmentId environmentId, string server, CancellationToken cancellationToken) =>
        Set.SingleOrDefaultAsync(c => c.EnvironmentId == environmentId && c.Server == server, cancellationToken);
}

internal sealed class AgeKeyRepository(AggregatorDbContext db) : EfRepository<AgeKey, AgeKeyId>(db), IAgeKeyRepository
{
    public async Task<IReadOnlyList<AgeKey>> ListByEnvironmentAsync(EnvironmentId environmentId, CancellationToken cancellationToken) =>
        await Set.Where(k => k.EnvironmentId == environmentId).OrderByDescending(k => k.CreatedAt).ThenByDescending(k => k.Id)
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AgeKey>> ListAllAsync(CancellationToken cancellationToken) =>
        await Set.OrderByDescending(k => k.CreatedAt).ThenByDescending(k => k.Id).ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<AgeKey>> FindByRecipientsAsync(
        IReadOnlyCollection<string> recipients, CancellationToken cancellationToken) =>
        recipients.Count == 0 ? [] : await Set.Where(k => recipients.Contains(k.Recipient)).ToListAsync(cancellationToken);
}

internal sealed class ComposePolicyRepository(AggregatorDbContext db) : IComposePolicyRepository
{
    public async Task<ComposePolicy> GetAsync(EnvironmentId environmentId, CancellationToken cancellationToken) =>
        await FindAsync(environmentId, cancellationToken) ?? ComposePolicy.Default(environmentId);

    public async Task<ComposePolicy?> FindAsync(EnvironmentId environmentId, CancellationToken cancellationToken) =>
        await db.ComposePolicies.FindAsync([environmentId], cancellationToken);

    public void Add(ComposePolicy policy) => db.ComposePolicies.Add(policy);
}

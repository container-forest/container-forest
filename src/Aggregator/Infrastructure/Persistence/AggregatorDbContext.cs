using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Live;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Audit;
using ContainerForest.Aggregator.Domain.Backups;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Deployments;
using ContainerForest.Aggregator.Domain.Environments;
using ContainerForest.Aggregator.Domain.Images;
using ContainerForest.Aggregator.Domain.Notifications;
using ContainerForest.Aggregator.Domain.Policies;
using ContainerForest.Aggregator.Domain.Repositories;
using ContainerForest.Aggregator.Domain.Secrets;
using ContainerForest.Aggregator.Domain.Settings;
using ContainerForest.Aggregator.Domain.Stacks;
using ContainerForest.Aggregator.Domain.SystemUpdates;
using ContainerForest.Aggregator.Infrastructure.Accounts;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.Extensions.DependencyInjection;

namespace ContainerForest.Aggregator.Infrastructure.Persistence;

/// <summary>
/// The aggregator's database, including the Identity tables for sign-in (AspNetUsers and its claims, logins, tokens
/// and passkeys). Identity's role tables are left out: roles are <see cref="RoleAssignment"/>s.
/// </summary>
/// <remarks>
/// After a successful save it tells open panels what changed (<see cref="ILiveUpdates"/>): environments, stacks,
/// deployments and role assignments. Every service then gets live updates without publishing them itself.
/// </remarks>
public sealed class AggregatorDbContext : IdentityUserContext<AccountUser, Guid>, IUnitOfWork
{
    private readonly ILiveUpdates live;

    /// <summary>For tools (migrations at design time): no live updates.</summary>
    public AggregatorDbContext(DbContextOptions<AggregatorDbContext> options)
        : this(options, new NullLiveUpdates())
    {
    }

    [ActivatorUtilitiesConstructor]
    public AggregatorDbContext(DbContextOptions<AggregatorDbContext> options, ILiveUpdates live)
        : base(options)
    {
        this.live = live;
    }

    public DbSet<DockerEnvironment> Environments => Set<DockerEnvironment>();

    public DbSet<GitRepository> Repositories => Set<GitRepository>();

    public DbSet<GitConnection> GitConnections => Set<GitConnection>();

    public DbSet<Stack> Stacks => Set<Stack>();

    public DbSet<Deployment> Deployments => Set<Deployment>();

    public DbSet<RoleAssignment> RoleAssignments => Set<RoleAssignment>();

    public DbSet<DiscordLink> DiscordLinks => Set<DiscordLink>();

    public DbSet<ApiToken> ApiTokens => Set<ApiToken>();

    public DbSet<SigningKey> SigningKeys => Set<SigningKey>();

    public DbSet<CliAuthorization> CliAuthorizations => Set<CliAuthorization>();

    public DbSet<NotificationChannel> NotificationChannels => Set<NotificationChannel>();

    public DbSet<NotificationRule> NotificationRules => Set<NotificationRule>();

    public DbSet<Notification> Notifications => Set<Notification>();

    public DbSet<RegistryCredential> RegistryCredentials => Set<RegistryCredential>();

    public DbSet<AgeKey> AgeKeys => Set<AgeKey>();

    public DbSet<ComposePolicy> ComposePolicies => Set<ComposePolicy>();

    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();

    public DbSet<StoredSetting> StoredSettings => Set<StoredSetting>();

    public DbSet<BackupRun> BackupRuns => Set<BackupRun>();

    public DbSet<UpdateRun> UpdateRuns => Set<UpdateRun>();

    public DbSet<ImagePolicy> ImagePolicies => Set<ImagePolicy>();

    public DbSet<ImageUpdateRecord> ImageUpdateRecords => Set<ImageUpdateRecord>();

    public DbSet<ImageTagCacheEntry> ImageTagCache => Set<ImageTagCacheEntry>();

    public DbSet<AggregatorSigningKey> AggregatorSigningKeys => Set<AggregatorSigningKey>();

    public DbSet<SecretEditRecord> SecretEditRecords => Set<SecretEditRecord>();

    public DbSet<RecoveryKey> RecoveryKeys => Set<RecoveryKey>();

    public DbSet<ReencryptionRecord> ReencryptionRecords => Set<ReencryptionRecord>();

    public DbSet<FileEditRecord> FileEditRecords => Set<FileEditRecord>();

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var changes = LiveChanges.Collect(ChangeTracker);
        var newDeployments = ChangeTracker.Entries<Deployment>()
            .Where(e => e.State == EntityState.Added && e.Entity.Number == 0)
            .Select(e => e.Entity)
            .ToList();
        int saved;
        if (newDeployments.Count > 0 && Database.CurrentTransaction is null && Database.IsRelational())
        {
            // An immediate SQLite transaction: no other writer can take the same number between reading and saving.
            await using var transaction = await Database.BeginTransactionAsync(cancellationToken);
            await NumberDeploymentsAsync(newDeployments, cancellationToken);
            saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        }
        else
        {
            await NumberDeploymentsAsync(newDeployments, cancellationToken);
            saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        }

        if (!changes.IsEmpty)
        {
            await changes.PublishAsync(live, Stacks);
        }

        return saved;
    }

    /// <summary>Numbers new deployments after the last one of their stack (<see cref="Deployment.Number"/>).</summary>
    private async Task NumberDeploymentsAsync(List<Deployment> newDeployments, CancellationToken cancellationToken)
    {
        foreach (var stack in newDeployments.GroupBy(d => d.StackId))
        {
            var stackId = stack.Key;
            var last = await Deployments.AsNoTracking()
                .Where(d => d.StackId == stackId)
                .MaxAsync(d => (int?)d.Number, cancellationToken) ?? 0;
            foreach (var deployment in stack.OrderBy(d => d.QueuedAt))
            {
                deployment.AssignNumber(++last);
            }
        }
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AggregatorDbContext).Assembly);
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        configurationBuilder.AddStronglyTypedId<EnvironmentId>();
        configurationBuilder.AddStronglyTypedId<RepositoryId>();
        configurationBuilder.AddStronglyTypedId<GitConnectionId>();
        configurationBuilder.AddStronglyTypedId<StackId>();
        configurationBuilder.AddStronglyTypedId<DeploymentId>();
        configurationBuilder.AddStronglyTypedId<UserId>();
        configurationBuilder.AddStronglyTypedId<RoleAssignmentId>();
        configurationBuilder.AddStronglyTypedId<NotificationChannelId>();
        configurationBuilder.AddStronglyTypedId<NotificationRuleId>();
        configurationBuilder.AddStronglyTypedId<NotificationId>();
        configurationBuilder.AddStronglyTypedId<RegistryCredentialId>();
        configurationBuilder.AddStronglyTypedId<AgeKeyId>();
        configurationBuilder.AddStronglyTypedId<ApiTokenId>();
        configurationBuilder.AddStronglyTypedId<CliAuthorizationId>();
        configurationBuilder.AddStronglyTypedId<SigningKeyId>();
        configurationBuilder.AddStronglyTypedId<AuditEntryId>();
        configurationBuilder.AddStronglyTypedId<StoredSettingId>();
        configurationBuilder.AddStronglyTypedId<BackupRunId>();
        configurationBuilder.AddStronglyTypedId<UpdateRunId>();
        configurationBuilder.AddStronglyTypedId<ImagePolicyId>();
        configurationBuilder.AddStronglyTypedId<ImageUpdateRecordId>();
        configurationBuilder.AddStronglyTypedId<AggregatorSigningKeyId>();
        configurationBuilder.AddStronglyTypedId<SecretEditRecordId>();
        configurationBuilder.AddStronglyTypedId<RecoveryKeyId>();
        configurationBuilder.AddStronglyTypedId<ReencryptionRecordId>();
        configurationBuilder.AddStronglyTypedId<FileEditRecordId>();

        // SQLite has no DateTimeOffset type: stored as text it cannot be compared or ordered in queries.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
    }
}

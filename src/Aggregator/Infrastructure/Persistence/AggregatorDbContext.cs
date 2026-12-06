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

    public DbSet<ImagePolicy> ImagePolicies => Set<ImagePolicy>();

    public DbSet<ImageUpdateRecord> ImageUpdateRecords => Set<ImageUpdateRecord>();

    public DbSet<ImageTagCacheEntry> ImageTagCache => Set<ImageTagCacheEntry>();

    public DbSet<AggregatorSigningKey> AggregatorSigningKeys => Set<AggregatorSigningKey>();

    public DbSet<SecretEditRecord> SecretEditRecords => Set<SecretEditRecord>();

    public DbSet<RecoveryKey> RecoveryKeys => Set<RecoveryKey>();

    public DbSet<ReencryptionRecord> ReencryptionRecords => Set<ReencryptionRecord>();

    public override async Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        var changes = LiveChanges.Collect(ChangeTracker);
        var saved = await base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
        if (!changes.IsEmpty)
        {
            await changes.PublishAsync(live, Stacks);
        }

        return saved;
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
        configurationBuilder.AddStronglyTypedId<ImagePolicyId>();
        configurationBuilder.AddStronglyTypedId<ImageUpdateRecordId>();
        configurationBuilder.AddStronglyTypedId<AggregatorSigningKeyId>();
        configurationBuilder.AddStronglyTypedId<SecretEditRecordId>();
        configurationBuilder.AddStronglyTypedId<RecoveryKeyId>();
        configurationBuilder.AddStronglyTypedId<ReencryptionRecordId>();

        // SQLite has no DateTimeOffset type: stored as text it cannot be compared or ordered in queries.
        configurationBuilder.Properties<DateTimeOffset>().HaveConversion<DateTimeOffsetToBinaryConverter>();
    }
}

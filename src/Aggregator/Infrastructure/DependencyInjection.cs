using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Audit;
using ContainerForest.Aggregator.Application.Backups;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Containers;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.Live;
using ContainerForest.Aggregator.Application.Metrics;
using ContainerForest.Aggregator.Application.Notifications;
using ContainerForest.Aggregator.Application.Registries;
using ContainerForest.Aggregator.Application.Repositories;
using ContainerForest.Aggregator.Application.Policies;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Application.Settings;
using ContainerForest.Aggregator.Application.Stacks;
using ContainerForest.Aggregator.Infrastructure.Accounts;
using ContainerForest.Aggregator.Infrastructure.Agents;
using ContainerForest.Aggregator.Infrastructure.Backups;
using ContainerForest.Aggregator.Infrastructure.Deployments;
using ContainerForest.Aggregator.Infrastructure.Persistence;
using ContainerForest.Aggregator.Infrastructure.Secrets;
using ContainerForest.Aggregator.Infrastructure.Security;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.AspNetCore.DataProtection.XmlEncryption;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;

namespace ContainerForest.Aggregator.Infrastructure;

public static class DependencyInjection
{
    public const string ConnectionStringName = "Aggregator";
    public const string MetricsConnectionStringName = "Metrics";

    /// <summary>metrics.db in the main database's directory, so /data/aggregator.db gets /data/metrics.db.</summary>
    public static string DefaultMetricsConnectionString(string aggregatorConnectionString)
    {
        var database = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(aggregatorConnectionString).DataSource;
        var directory = string.IsNullOrEmpty(database) || database == ":memory:" ? "" : Path.GetDirectoryName(database) ?? "";
        return new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder { DataSource = Path.Combine(directory, "metrics.db") }.ConnectionString;
    }

    /// <param name="runHostedServices">
    /// Apply pending migrations when the host starts and run the background workers. Off when the host is
    /// started only to generate the OpenAPI document.
    /// </param>
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services, IConfiguration configuration, bool runHostedServices = true)
    {
        var connectionString = configuration.GetConnectionString(ConnectionStringName)
            ?? throw new InvalidOperationException($"Connection string '{ConnectionStringName}' is not configured.");

        // The Api replaces it with SignalR; without it nothing is sent.
        services.TryAddSingleton<ILiveUpdates, NullLiveUpdates>();
        services.AddDbContext<AggregatorDbContext>(options => options.UseSqlite(connectionString));
        // Resource usage lives in a file of its own, next to the database unless configured (ADR-0017).
        var metricsConnectionString = configuration.GetConnectionString(MetricsConnectionStringName) ?? DefaultMetricsConnectionString(connectionString);
        services.AddSingleton<IMetricsStore>(new Metrics.SqliteMetricsStore(metricsConnectionString));
        services.AddScoped<IUnitOfWork>(sp => sp.GetRequiredService<AggregatorDbContext>());
        services.AddScoped<IEnvironmentRepository, EnvironmentRepository>();
        services.AddScoped<IStackRepository, StackRepository>();
        services.AddScoped<IUserRepository, UserRepository>();
        services.AddScoped<IRoleAssignmentRepository, RoleAssignmentRepository>();
        services.AddScoped<IDiscordLinkRepository, DiscordLinkRepository>();
        services.AddScoped<IApiTokenRepository, ApiTokenRepository>();
        services.AddScoped<ISigningKeyRepository, SigningKeyRepository>();
        services.AddScoped<ICliAuthorizationRepository, CliAuthorizationRepository>();
        services.AddScoped<INotificationChannelRepository, NotificationChannelRepository>();
        services.AddScoped<INotificationRuleRepository, NotificationRuleRepository>();
        services.AddScoped<INotificationRepository, NotificationRepository>();
        services.AddScoped<IGitRepositoryRepository, GitRepositoryRepository>();
        services.AddScoped<IGitConnectionRepository, GitConnectionRepository>();
        services.AddScoped<IDeploymentRepository, DeploymentRepository>();
        services.AddScoped<Application.Images.IImagePolicyRepository, ImagePolicyRepository>();
        services.AddScoped<Application.Images.IImageUpdateRecordRepository, ImageUpdateRecordRepository>();
        services.AddScoped<ISecretEditRecordRepository, SecretEditRecordRepository>();
        services.AddScoped<IRecoveryKeyRepository, RecoveryKeyRepository>();
        services.AddScoped<IReencryptionRecordRepository, ReencryptionRecordRepository>();
        services.AddScoped<IFileEditRecordRepository, FileEditRecordRepository>();
        services.AddScoped<Application.Images.IImageTagCache, ImageTagCache>();
        services.AddScoped<Application.Images.IAggregatorSigningKeyRepository, AggregatorSigningKeyRepository>();
        services.AddScoped<IRegistryCredentialRepository, RegistryCredentialRepository>();
        services.AddScoped<IAgeKeyRepository, AgeKeyRepository>();
        services.AddScoped<IComposePolicyRepository, ComposePolicyRepository>();
        services.AddScoped<IAuditLog, AuditLog>();
        services.AddScoped<IStoredSettingRepository, StoredSettingRepository>();
        services.AddScoped<IBackupRunRepository, BackupRunRepository>();
        services.AddScoped<Application.SystemUpdates.IUpdateRunRepository, UpdateRunRepository>();
        services.AddSingleton<ISettingOverrides>(new ConfigurationSettingOverrides(configuration));

        // Accounts for signing in; the Api adds the sign-in manager and the session cookie.
        services.AddIdentityCore<AccountUser>(AccountPolicy.Configure)
            .AddEntityFrameworkStores<AggregatorDbContext>()
            .AddUserStore<ProtectedAccountStore>()
            .AddTokenProvider<TotpAuthenticator>(TotpAuthenticator.ProviderName)
            .AddPasswordValidator<MaximumLengthRule>()
            .AddPasswordValidator<RepetitiveOrSequentialRule>()
            .AddPasswordValidator<ContextWordsRule>();
        services.AddScoped<IAccountStore, IdentityAccountStore>();
        services.AddOptions<BootstrapOptions>()
            .Bind(configuration.GetSection(BootstrapOptions.SectionName))
            .Validate(o => o.IsValid(), "Bootstrap:AdminUserName and Bootstrap:AdminPassword must be set together.")
            .ValidateOnStart();

        // The key ring must survive restarts: with an in-memory one every stored secret is unreadable after the next start.
        // Generating the OpenAPI document starts the host too; it gets throwaway keys instead of creating a key ring at build time.
        if (runHostedServices)
        {
            var protection = configuration.GetSection(SecretProtectionOptions.SectionName).Get<SecretProtectionOptions>() ?? new();
            services.AddDataProtection()
                .SetApplicationName("container-forest")
                .PersistKeysToFileSystem(new DirectoryInfo(Path.GetFullPath(protection.KeyDirectory)));
            services.AddSingleton<ISecretProtector, DataProtectionSecretProtector>();
        }
        else
        {
            // Covers the whole app, not only ISecretProtector: authentication adds Data Protection too, and its default
            // key ring in ~/.aspnet/DataProtection-Keys would be created on every build.
            services.AddDataProtection();
            services.Configure<KeyManagementOptions>(options =>
            {
                options.XmlRepository = new InMemoryXmlRepository();
                // The keys never leave memory and die with the build, so there is nothing to encrypt them against.
                options.XmlEncryptor = new NullXmlEncryptor();
            });
            services.AddSingleton<ISecretProtector>(new DataProtectionSecretProtector(new EphemeralDataProtectionProvider()));
        }
        if (runHostedServices)
        {
            // Registration order is start order: the worker reads the database the migrator prepares.
            services.AddHostedService<DatabaseMigrator>();
            services.AddHostedService<AdminBootstrapper>();
            services.AddHostedService<DeploymentWorker>();
            services.AddHostedService<AuditRetention>();
            services.AddHostedService<Metrics.MetricsWriter>();
            services.AddHostedService<BackupScheduler>();
            services.AddHostedService<Images.ImageUpdateScheduler>();
            services.AddHostedService<SystemUpdates.SystemUpdateScheduler>();
        }

        services.AddOptions<AgentGatewayOptions>()
            .Bind(configuration.GetSection(AgentGatewayOptions.SectionName))
            .Validate(o => o.IsValid(), "AgentGateway timeouts must be positive.")
            .ValidateOnStart();
        services.AddSingleton<AgentRegistry>();
        services.AddSingleton<ContainerEventCoalescer>();
        services.AddSingleton<GrpcAgentChannel>();
        services.AddSingleton<IAgentChannel>(sp => sp.GetRequiredService<GrpcAgentChannel>());
        services.AddSingleton<Application.SystemUpdates.ISystemUpdateChannel>(sp => sp.GetRequiredService<GrpcAgentChannel>());
        services.AddSingleton<TerminalBroker>();

        services.AddOptions<DeploymentOptions>()
            .Bind(configuration.GetSection(DeploymentOptions.SectionName))
            .Validate(o => o.IsValid(), "Deployments limits and timeouts must be positive.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<DeploymentOptions>>().Value);
        services.AddOptions<NotificationOptions>()
            .Bind(configuration.GetSection(NotificationOptions.SectionName))
            .Validate(o => o.IsValid(), "Notifications delays must be positive.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<NotificationOptions>>().Value);
        services.AddOptions<AuditOptions>()
            .Bind(configuration.GetSection(AuditOptions.SectionName))
            .Validate(o => o.IsValid(), "Audit:RetentionDays must not be negative.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<AuditOptions>>().Value);
        services.AddOptions<TerminalOptions>()
            .Bind(configuration.GetSection(TerminalOptions.SectionName))
            .Validate(o => o.IsValid(), "Terminals: the session limits must be at least 1 and the timeouts positive.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<TerminalOptions>>().Value);
        services.AddOptions<GitOptions>()
            .Bind(configuration.GetSection(GitOptions.SectionName))
            .Validate(o => o.IsValid(), "Git:MaxCacheBytes must be positive and Git:CacheDirectory set.")
            .ValidateOnStart();
        services.AddSingleton<GitHostGuard>();
        services.AddSingleton<LibGit2SharpGitSource>();
        services.AddSingleton<IGitSource>(sp => sp.GetRequiredService<LibGit2SharpGitSource>());
        services.AddSingleton<ICommitInspector>(sp => sp.GetRequiredService<LibGit2SharpGitSource>());
        services.AddOptions<SignatureOptions>()
            .Bind(configuration.GetSection(SignatureOptions.SectionName))
            .Validate(o => o.IsValid(), "Signatures:SshKeygenPath must be set and Signatures:Timeout must be positive.")
            .ValidateOnStart();
        services.AddSingleton<ICommitSignatureVerifier, SshKeygenSignatureVerifier>();
        services.AddSingleton<IComposeParser, YamlComposeParser>();
        services.AddSingleton<Application.Stacks.IComposeOutliner, YamlComposeOutliner>();
        services.AddOptions<Application.Images.ImageUpdateOptions>()
            .Bind(configuration.GetSection(Application.Images.ImageUpdateOptions.SectionName))
            .Validate(o => o.IsValid(), "ImageUpdates limits must be positive, and the author's name and email valid.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<Application.Images.ImageUpdateOptions>>().Value);
        services.AddSingleton<Application.Images.IComposeImageRewriter, Images.YamlComposeImageRewriter>();
        services.AddSingleton<Application.Images.IGitWriter>(sp => sp.GetRequiredService<LibGit2SharpGitSource>());
        services.AddSingleton<Application.Images.ICommitSigner, Images.SshKeygenCommitSigner>();
        services.AddSingleton<Application.Images.ISshKeyGenerator, Images.SshKeygenKeyGenerator>();
        services.AddSingleton<Application.Images.IKeyOwnershipSigner, Images.SshKeygenKeyOwnershipSigner>();
        services.AddSingleton<Application.Images.IRegistryClient, Images.OciRegistryClient>();
        services.AddOptions<SopsOptions>()
            .Bind(configuration.GetSection(SopsOptions.SectionName))
            .Validate(o => o.IsValid(), "Sops paths must be set and Sops:Timeout must be positive.")
            .ValidateOnStart();
        services.AddSingleton<SopsCli>();
        services.AddSingleton<ISopsDecryptor>(sp => sp.GetRequiredService<SopsCli>());
        services.AddSingleton<ISopsEncryptor>(sp => sp.GetRequiredService<SopsCli>());
        services.AddSingleton<ISopsReencryptor>(sp => sp.GetRequiredService<SopsCli>());
        services.AddSingleton<ISopsConfigReader, YamlSopsConfigReader>();
        services.AddSingleton<ISopsValueReader, YamlSopsValueReader>();
        services.AddSingleton<IAgeKeyGenerator, AgeKeygenCli>();
        services.AddSingleton<IBackupStorage, S3BackupStorage>();
        services.AddSingleton(sp => new SqliteBackupArchiver(
            connectionString,
            Path.GetFullPath((configuration.GetSection(SecretProtectionOptions.SectionName).Get<SecretProtectionOptions>() ?? new()).KeyDirectory),
            sp.GetRequiredService<IOptions<SopsOptions>>().Value.AgePath));
        services.AddSingleton<IBackupArchiver>(sp => sp.GetRequiredService<SqliteBackupArchiver>());
        services.AddSingleton<Application.SystemUpdates.ILocalBackupWriter>(sp => sp.GetRequiredService<SqliteBackupArchiver>());
        services.AddOptions<Application.SystemUpdates.SystemUpdateOptions>()
            .Bind(configuration.GetSection(Application.SystemUpdates.SystemUpdateOptions.SectionName))
            .Validate(o => o.IsValid(), "SystemUpdates: Repository must be owner/name, GitHubApiUrl HTTPS, HealthTimeoutSeconds 30-3600 and AgentParallelism 1-16.")
            .ValidateOnStart();
        services.AddSingleton(sp => sp.GetRequiredService<IOptions<Application.SystemUpdates.SystemUpdateOptions>>().Value);
        services.AddSingleton<Application.SystemUpdates.IReleaseCatalog, SystemUpdates.GitHubReleaseCatalog>();
        services.AddSingleton<DeploymentQueue>();
        services.AddSingleton<IDeploymentQueue>(sp => sp.GetRequiredService<DeploymentQueue>());

        return services;
    }
}

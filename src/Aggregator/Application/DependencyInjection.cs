using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Audit;
using ContainerForest.Aggregator.Application.Backups;
using ContainerForest.Aggregator.Application.Containers;
using ContainerForest.Aggregator.Application.Deployments;
using ContainerForest.Aggregator.Application.Deployments.Steps;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.Notifications;
using ContainerForest.Aggregator.Application.Registries;
using ContainerForest.Aggregator.Application.Repositories;
using ContainerForest.Aggregator.Application.Secrets;
using ContainerForest.Aggregator.Application.Settings;
using ContainerForest.Aggregator.Application.Stacks;
using ContainerForest.Aggregator.Application.Webhooks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ContainerForest.Aggregator.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<EnvironmentService>();
        services.AddScoped<AgentEnrollmentService>();
        services.AddScoped<CurrentActor>();
        services.AddScoped<EnvironmentAdministration>();
        services.AddScoped<EnvironmentRoleService>();
        services.AddScoped<Policies.ComposePolicyService>();
        services.AddScoped<IAuditTrail, AuditTrail>();
        services.AddScoped<AuditService>();
        services.AddScoped<SettingsStore>();
        services.AddSingleton<IdentityConfirmations>();
        services.AddSingleton<BackupGate>();
        services.AddScoped<BackupRunner>();
        services.AddScoped<BackupService>();
        services.AddScoped<BackupSettingsService>();
        services.AddSingleton<SystemUpdates.SystemUpdateGate>();
        services.AddSingleton<SystemUpdates.SystemUpdateWorker>();
        services.AddScoped<SystemUpdates.SystemComponentDiscovery>();
        services.AddScoped<SystemUpdates.SystemUpdateService>();
        services.AddScoped<ISystemNotifier, SystemNotifier>();
        services.AddScoped<DiscordLinkService>();
        services.AddScoped<ApiTokenService>();
        services.AddScoped<SigningKeyService>();
        services.AddScoped<ApiTokenAuthenticator>();
        services.AddScoped<CliAuthorizationService>();
        services.AddScoped<UserManagementService>();
        services.AddScoped<ContainerCommandService>();
        services.AddScoped<ContainerQueryService>();
        services.AddScoped<ContainerLogService>();
        services.AddScoped<ContainerInspectionService>();
        services.AddScoped<TerminalService>();
        services.AddSingleton<TerminalSessions>();
        services.AddSingleton<LogFollowLimiter>();
        services.AddSingleton<Metrics.MetricsBuffer>();
        services.AddScoped<Metrics.MetricsQueryService>();
        services.AddScoped<Metrics.MetricsSettingsService>();
        services.AddSingleton<Metrics.ResourceAlertWatch>();
        services.AddScoped<Metrics.ResourceAlertNotifier>();
        services.AddScoped<NotificationSettingsService>();
        services.AddScoped<RepositoryAccess>();
        services.AddScoped<RepositoryService>();
        services.AddScoped<GitConnectionService>();
        services.AddScoped<RegistryCredentialService>();
        services.AddScoped<AgeKeyService>();
        services.AddScoped<RecoveryKeyService>();
        services.AddScoped<ReencryptionService>();
        services.AddScoped<SopsSecretsService>();
        services.AddScoped<StackSecretsService>();
        services.AddScoped<StackService>();
        services.AddScoped<StackBranchService>();
        services.AddScoped<StackFilesService>();
        services.AddScoped<StackFileEditService>();
        services.AddScoped<StackCommandService>();
        services.AddScoped<UnmanagedStackService>();
        services.AddScoped<DeploymentService>();
        services.AddScoped<DeploymentRunner>();
        services.AddScoped<SecretRehydrationService>();

        // Steps run in this order.
        services.AddScoped<IDeployStep, GitFetchStep>();
        services.AddScoped<IDeployStep, VerifyCommitStep>();
        services.AddScoped<IDeployStep, SopsDecryptStep>();
        services.AddScoped<IDeployStep, SkipUnchangedStep>();
        services.AddScoped<IDeployStep, ValidateComposeStep>();
        services.AddScoped<IDeployStep, BuildBundleStep>();
        services.AddScoped<IDeployStep, ResolveRegistryAuthStep>();
        services.AddScoped<IDeployStep, ComposePolicyStep>();
        services.AddScoped<IDeployStep, SendToAgentStep>();
        services.AddScoped<DeployPipeline>();

        services.AddSingleton<NotificationFeed>();
        services.AddScoped<NotificationDispatcher>();
        services.AddScoped<NotificationDeliveryService>();
        services.AddScoped<IDeploymentObserver, DeploymentNotifier>();
        services.AddScoped<AgentConnectivityNotifier>();
        services.AddSingleton<AgentConnectivityWatch>();
        services.AddScoped<ContainerIncidentNotifier>();
        services.AddSingleton<ContainerIncidentWatch>();

        // Asked in this order: Gitea also sends GitHub's headers.
        services.AddSingleton<GitWebhookProvider, GiteaWebhook>();
        services.AddSingleton<GitWebhookProvider, GitHubWebhook>();
        services.AddSingleton<GitWebhookProvider, GitLabWebhook>();
        services.AddSingleton<PushDeploymentGate>();
        services.AddScoped<PushWebhookService>();
        services.AddScoped<DeployHookService>();
        services.AddScoped<IDeploymentObserver, PushFollowUpObserver>();

        services.AddScoped<CommitEndorsementService>();
        services.AddSingleton<Images.ImageUpdateLocks>();
        services.AddScoped<Images.AggregatorSigningKeyService>();
        services.AddScoped<Images.ImageUpdateService>();
        services.AddScoped<Images.ImagePolicyService>();
        services.AddScoped<Images.ImageHookService>();
        services.AddScoped<Images.ImageUpdateSettingsService>();
        services.AddScoped<Access.SignInSettingsService>();
        services.AddSingleton<Images.ImageUpdatePoller>();
        return services;
    }
}

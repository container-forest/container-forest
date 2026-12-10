using ContainerForest.Agent.Commands;
using ContainerForest.Agent.Compose;
using ContainerForest.Agent.Configuration;
using ContainerForest.Agent.Connection;
using ContainerForest.Agent.Docker;
using ContainerForest.Agent.Enrollment;
using ContainerForest.Agent.Metrics;
using ContainerForest.Agent.Platform;
using ContainerForest.Agent.Stacks;
using ContainerForest.Agent.SystemUpdates;
using ContainerForest.Agent.Terminals;

namespace ContainerForest.Agent;

public static class DependencyInjection
{
    public static IServiceCollection AddAgent(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<AgentOptions>()
            .Bind(configuration.GetSection(AgentOptions.SectionName))
            .Validate(
                o => o.IsValid(),
                "CF_AGENT__CONTROLLERURL must be an absolute http(s) URL, the data, stacks and secrets directories absolute paths, " +
                "unmanaged stack roots absolute and outside the agent's own directories, the docker executable set, the compose timeout and heartbeat interval positive, " +
                "the metrics interval zero or at least 1 s, the disk usage interval at least 1 minute " +
                "the log follow rate at least one line a second, the connection's session lifetime zero or at least 10 s, its session bytes zero or at least 8192, " +
                "and its proxy an http, https, socks4, socks4a or socks5 URL with a host and a port (an http or https proxy only " +
                "with an https controller URL).")
            .ValidateOnStart();

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IBootIdProvider>(sp => OperatingSystem.IsLinux()
            ? new LinuxBootIdProvider()
            : new UptimeBootIdProvider(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<DockerDotNetGateway>(_ => new DockerDotNetGateway());
        services.AddSingleton<IDockerGateway>(sp => sp.GetRequiredService<DockerDotNetGateway>());
        services.AddSingleton<IDockerMetricsGateway>(sp => sp.GetRequiredService<DockerDotNetGateway>());
        services.AddSingleton<ISystemUpdateDocker>(sp => sp.GetRequiredService<DockerDotNetGateway>());
        services.AddSingleton<SystemUpdateStore>();
        services.AddSingleton<OwnContainerLocator>();

        services.AddSingleton<IAgentCommandHandler, ListContainersHandler>();
        services.AddSingleton<IAgentCommandHandler, StartContainerHandler>();
        services.AddSingleton<IAgentCommandHandler, StopContainerHandler>();
        services.AddSingleton<IAgentCommandHandler, RestartContainerHandler>();
        services.AddSingleton<IAgentCommandHandler, StreamContainerLogsHandler>();
        services.AddSingleton<IAgentCommandHandler, RemoveContainerHandler>();
        services.AddSingleton<IAgentCommandHandler, InspectContainerHandler>();
        services.AddSingleton<IAgentCommandHandler, HashStackFilesHandler>();

        services.AddSingleton<StackLocks>();
        services.AddSingleton<IStackFileStore, StackFileStore>();
        services.AddSingleton<IComposeRunner, DockerComposeCli>();
        services.AddSingleton<RegistryConfigWriter>();
        services.AddSingleton<HostPathInspector>();
        services.AddSingleton<IAgentCommandHandler, DeployStackHandler>();
        services.AddSingleton<IAgentCommandHandler, RenderStackHandler>();
        services.AddSingleton<IAgentCommandHandler, RestartStackHandler>();
        services.AddSingleton<IAgentCommandHandler, DownStackHandler>();
        services.AddSingleton<UnmanagedStackFinder>();
        services.AddSingleton<IAgentCommandHandler, ListUnmanagedStacksHandler>();
        services.AddSingleton<IAgentCommandHandler, ControlUnmanagedStackHandler>();
        services.AddSingleton<TerminalConnector>();
        services.AddSingleton<ITerminalLink>(sp => sp.GetRequiredService<TerminalConnector>());
        services.AddSingleton<IAgentCommandHandler, OpenTerminalHandler>();
        services.AddSingleton<IAgentCommandHandler, PullSystemImageHandler>();
        services.AddSingleton<IAgentCommandHandler, UpdateSystemContainersHandler>();
        services.AddSingleton<IAgentCommandHandler, GetSystemUpdateHandler>();
        services.AddSingleton<CommandDispatcher>();

        services.AddSingleton<CredentialStore>();
        services.AddSingleton<AgentEnroller>();
        services.AddSingleton<ContainerEventForwarder>();
        services.AddSingleton<MetricsCollector>();
        services.AddSingleton<MetricsForwarder>();
        services.AddSingleton<AgentSessionRunner>();
        services.AddSingleton<AgentChannelFactory>();
        services.AddHostedService<AgentWorker>();
        return services;
    }
}

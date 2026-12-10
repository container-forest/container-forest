using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Deployments;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Agents;

/// <summary>
/// Sends commands to connected agents. Implemented over the gRPC stream in the infrastructure layer.
/// </summary>
/// <remarks>
/// Commands are never queued: when the agent is offline the call fails at once with
/// <see cref="AgentOfflineException"/> (security invariant 7).
/// </remarks>
public interface IAgentChannel
{
    bool IsOnline(EnvironmentId environmentId);

    /// <summary>Which terminals the connected agent opens; <see cref="AgentTerminalSupport.None"/> when it is offline.</summary>
    AgentTerminalSupport GetTerminalSupport(EnvironmentId environmentId);

    /// <summary>
    /// Closes the agent's live connection, if there is one; its waiting commands fail with
    /// <see cref="AgentDisconnectedException"/>. Used after revoking its credentials, which a live connection would outlast.
    /// </summary>
    void Disconnect(EnvironmentId environmentId, string reason);

    Task<IReadOnlyList<ContainerSnapshot>> ListContainersAsync(EnvironmentId environmentId, CancellationToken cancellationToken);

    Task StartContainerAsync(EnvironmentId environmentId, string containerId, CancellationToken cancellationToken);

    /// <param name="stopTimeout">How long Docker waits for the process to exit before killing it.</param>
    Task StopContainerAsync(
        EnvironmentId environmentId, string containerId, TimeSpan stopTimeout, CancellationToken cancellationToken);

    /// <param name="stopTimeout">How long Docker waits for the process to exit before killing it.</param>
    Task RestartContainerAsync(
        EnvironmentId environmentId, string containerId, TimeSpan stopTimeout, CancellationToken cancellationToken);

    /// <summary>docker rm without force: Docker refuses a running container; volumes stay.</summary>
    Task RemoveContainerAsync(EnvironmentId environmentId, string containerId, CancellationToken cancellationToken);

    /// <summary>Compose projects the host's administrator runs by hand in the agent's unmanaged stack roots (ADR-0016).</summary>
    /// <exception cref="AgentCommandFailedException">With <see cref="AgentErrorKind.Unsupported"/> for an agent too old for them.</exception>
    Task<IReadOnlyList<UnmanagedStackSnapshot>> ListUnmanagedStacksAsync(EnvironmentId environmentId, CancellationToken cancellationToken);

    /// <summary>Runs docker compose up, pull, restart or down for an unmanaged stack; returns when compose has finished.</summary>
    /// <param name="stopTimeout">For restart and down: how long Docker waits for each container's process.</param>
    /// <param name="registryLogins">For pulling images, as in <see cref="StackBundle.RegistryLogins"/>.</param>
    /// <param name="onProgress">Receives each line of compose output, as in <see cref="DeployStackAsync"/>.</param>
    Task ControlUnmanagedStackAsync(
        EnvironmentId environmentId,
        StackName stackName,
        UnmanagedStackAction action,
        TimeSpan stopTimeout,
        IReadOnlyList<RegistryLogin> registryLogins,
        Action<string> onProgress,
        CancellationToken cancellationToken);

    /// <summary>Writes the stack files on the host and runs docker compose up; returns when compose has finished.</summary>
    /// <param name="onProgress">
    /// Receives each line of compose output as it arrives. Called from the connection's receive loop:
    /// it must be quick and thread-safe.
    /// </param>
    /// <param name="timeout">How long to wait for the result; pulling images can take minutes.</param>
    Task DeployStackAsync(
        EnvironmentId environmentId,
        StackBundle bundle,
        Action<string> onProgress,
        TimeSpan timeout,
        CancellationToken cancellationToken);

    /// <summary>
    /// Has the agent render the bundle with docker compose config, for the compose policy (ADR-0012); nothing on the
    /// host changes. Lines compose prints on stderr go to <paramref name="onProgress"/>.
    /// </summary>
    /// <exception cref="AgentCommandFailedException">With <see cref="AgentErrorKind.Unsupported"/> for an agent too old to render.</exception>
    Task<Policies.RenderedCompose> RenderStackAsync(
        EnvironmentId environmentId, StackBundle bundle, Action<string> onProgress, TimeSpan timeout, CancellationToken cancellationToken);

    /// <summary>Runs docker compose restart for a deployed stack; returns when compose has finished.</summary>
    /// <param name="stopTimeout">How long Docker waits for each container's process to exit before killing it.</param>
    /// <param name="onProgress">Receives each line of compose output, as in <see cref="DeployStackAsync"/>.</param>
    Task RestartStackAsync(
        EnvironmentId environmentId,
        StackName stackName,
        TimeSpan stopTimeout,
        Action<string> onProgress,
        CancellationToken cancellationToken);

    /// <summary>Runs docker compose down for a deployed stack: containers and networks go, volumes and files stay.</summary>
    /// <param name="stopTimeout">How long Docker waits for each container's process to exit before killing it.</param>
    /// <param name="onProgress">Receives each line of compose output, as in <see cref="DeployStackAsync"/>.</param>
    Task DownStackAsync(
        EnvironmentId environmentId,
        StackName stackName,
        TimeSpan stopTimeout,
        Action<string> onProgress,
        CancellationToken cancellationToken);

    /// <summary>Reads the end of a container's log without following it; returns once the agent has sent all of it.</summary>
    /// <param name="containerId">The container's full id.</param>
    /// <returns>Oldest first, at most <see cref="ContainerLogQuery.TailLines"/> lines.</returns>
    /// <summary>What docker inspect says about the container, without the values of environment variables.</summary>
    /// <exception cref="AgentCommandFailedException">With <see cref="AgentErrorKind.Unsupported"/> for an agent too old for it.</exception>
    Task<ContainerInspection> InspectContainerAsync(EnvironmentId environmentId, string containerId, CancellationToken cancellationToken);

    /// <summary>Git's blob ids of the stack's deployed files on the host, except secrets; null when it was never deployed there.</summary>
    /// <exception cref="AgentCommandFailedException">With <see cref="AgentErrorKind.Unsupported"/> for an agent too old for it.</exception>
    Task<IReadOnlyList<HostStackFile>?> HashStackFilesAsync(EnvironmentId environmentId, StackName stackName, CancellationToken cancellationToken);

    Task<IReadOnlyList<ContainerLogLine>> ReadContainerLogsAsync(
        EnvironmentId environmentId, string containerId, ContainerLogQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// Starts a terminal session in a container (ADR-0022) and returns once the agent has started it and opened its
    /// Terminal call. Disposing the session ends it on the agent.
    /// </summary>
    /// <param name="containerId">The container's full id.</param>
    /// <exception cref="AgentCommandFailedException">
    /// With <see cref="AgentErrorKind.Unsupported"/> for an agent too old for terminals or with exec turned off.
    /// </exception>
    Task<ITerminalSession> OpenTerminalAsync(
        EnvironmentId environmentId, string containerId, TerminalRequest request, CancellationToken cancellationToken);

    /// <summary>
    /// Starts following a container's log (ADR-0022): returns once the agent has opened it, so a missing container
    /// or an agent too old to follow fails here, before the caller has answered anything.
    /// </summary>
    /// <param name="containerId">The container's full id.</param>
    /// <exception cref="AgentCommandFailedException">With <see cref="AgentErrorKind.Unsupported"/> for an agent too old to follow.</exception>
    Task<IContainerLogFollow> FollowContainerLogsAsync(
        EnvironmentId environmentId, string containerId, ContainerLogQuery query, CancellationToken cancellationToken);
}

/// <summary>A running follow of one container's log; disposing it cancels the follow on the agent.</summary>
public interface IContainerLogFollow : IAsyncDisposable
{
    /// <summary>
    /// The tail, then new lines as they come. Ends when the container's log ends (it stopped); throws
    /// <see cref="AgentDisconnectedException"/> when the agent goes away.
    /// </summary>
    IAsyncEnumerable<ContainerLogChunk> ReadAllAsync(CancellationToken cancellationToken);
}

/// <param name="Lines">Oldest first; may be empty when only lines were dropped.</param>
/// <param name="DroppedLines">
/// Lines skipped just before these: the agent's rate limit, or a reader slower than the container.
/// </param>
public sealed record ContainerLogChunk(IReadOnlyList<ContainerLogLine> Lines, long DroppedLines);

/// <summary>Everything the agent needs to deploy one stack. It may hold decrypted secrets, so it is never logged.</summary>
/// <param name="Files">Paths are relative to the stack directory; the compose file is always <see cref="ComposeFileName"/>.</param>
public sealed record StackBundle(StackName StackName, CommitSha Commit, IReadOnlyList<BundleFile> Files, ImagePullPolicy Pull)
{
    /// <summary>Name of the compose file in the stack directory on the host; the agent passes it to compose with -f.</summary>
    public const string ComposeFileName = "compose.yaml";

    /// <summary>Logins the agent uses to pull the stack's images; set by the registry credentials step.</summary>
    public IReadOnlyList<RegistryLogin> RegistryLogins { get; init; } = [];

    /// <summary>The agent restarts the stack after compose up when its other files changed (<see cref="Stack.RestartOnFileChange"/>).</summary>
    public bool RestartOnFileChange { get; init; }

    /// <summary>Compose reads variables only from the bundle's .env, as when it was rendered (ADR-0012).</summary>
    public bool ExplicitEnvFile { get; init; }

    /// <summary>Host paths the agent checks for symbolic links right before compose up (ADR-0012).</summary>
    public IReadOnlyList<string> VerifyPaths { get; init; } = [];

    public long TotalBytes => Files.Sum(f => (long)f.Content.Length);
}

/// <summary>A decrypted registry login for the agent.</summary>
/// <param name="Server">The key in docker's config.json, e.g. "ghcr.io" or "https://index.docker.io/v1/".</param>
public sealed record RegistryLogin(string Server, string Username, string Password)
{
    // Records print every property; the password must not reach a log through ToString.
    public override string ToString() => $"{nameof(RegistryLogin)} {{ Server = {Server}, Username = {Username} }}";
}

/// <param name="Mode">Unix permission bits, e.g. 0o644.</param>
/// <param name="IsSecret">Decrypted from SOPS: the agent writes it to tmpfs and links it into the stack directory.</param>
public sealed record BundleFile(StackFilePath Path, byte[] Content, int Mode, bool IsSecret = false)
{
    public const int RegularMode = 0b110_100_100;     // 0644
    public const int ExecutableMode = 0b111_101_101;  // 0755
}

/// <summary>Live state of a container as the agent reports it; not stored in the database.</summary>
/// <param name="IsSystem">
/// Labelled as a part of container-forest itself (the aggregator, the panel's Caddy, an agent) in its compose file.
/// Such containers are deployed by hand, not as managed stacks, so the label is how the aggregator knows them.
/// </param>
/// <param name="Component">
/// "aggregator", "web", "agent" or "discord-bot" for a part of container-forest an agent of ADR-0027 recognises by its
/// image's labels; null otherwise and from older agents.
/// </param>
/// <param name="ImageRevision">The commit the component's image was built from, from its labels.</param>
/// <param name="ImageVersion">The release the component's image was built for, or "main".</param>
public sealed record ContainerSnapshot(
    string Id,
    string Name,
    ContainerState State,
    string Image,
    string? StackName,
    string? ServiceName,
    string StatusText,
    DateTimeOffset? CreatedAt,
    bool IsSystem = false,
    bool Completed = false,
    string? Component = null,
    string? ImageRevision = null,
    string? ImageVersion = null);

/// <summary>
/// docker inspect of one container, as the agent sends it; not stored. Environment variables come by name only: the
/// agent never sends their values, which may be secrets.
/// </summary>
/// <param name="Image">As configured, e.g. "redis:7".</param>
/// <param name="ImageId">"sha256:…" of the image the container runs.</param>
/// <param name="RestartPolicy">Docker's name: "no", "always", "unless-stopped", "on-failure".</param>
public sealed record ContainerInspection(
    string Id,
    string Image,
    string ImageId,
    IReadOnlyList<string> Entrypoint,
    IReadOnlyList<string> Command,
    string? WorkingDir,
    string? User,
    string? Hostname,
    string RestartPolicy,
    int RestartMaxRetries,
    int RestartCount,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    int ExitCode,
    IReadOnlyList<ContainerPort> Ports,
    IReadOnlyList<ContainerMountPoint> Mounts,
    IReadOnlyDictionary<string, string> Labels,
    IReadOnlyList<string> EnvNames,
    IReadOnlyList<ContainerNetwork> Networks,
    ContainerHealthCheck? Health);

/// <param name="HostPort">Null for a port the image exposes but nothing publishes.</param>
public sealed record ContainerPort(int Port, string Protocol, string? HostIp, string? HostPort);

/// <param name="Source">The host path of a bind mount; null for volumes and tmpfs.</param>
/// <param name="Name">The volume's name.</param>
public sealed record ContainerMountPoint(string Type, string? Source, string? Name, string Destination, bool ReadOnly);

public sealed record ContainerNetwork(string Name, string? IpAddress, IReadOnlyList<string> Aliases);

/// <param name="Status">"starting", "healthy" or "unhealthy".</param>
/// <param name="Test">The check as configured, e.g. ["CMD-SHELL", "redis-cli ping"].</param>
/// <param name="LastOutput">What the last check printed, cut by the agent.</param>
public sealed record ContainerHealthCheck(
    string Status, int FailingStreak, IReadOnlyList<string> Test, DateTimeOffset? LastCheckAt, int? LastExitCode, string? LastOutput);

/// <summary>A compose project the host's administrator runs by hand, as the agent finds it (ADR-0016); not stored.</summary>
/// <param name="Name">The compose project name; containers carry it as their stack name.</param>
/// <param name="Directory">The project directory on the host.</param>
/// <param name="ConfigFiles">Absolute host paths of its compose files.</param>
/// <param name="IsSystem">One of its containers is a part of container-forest itself: no operation is allowed.</param>
/// <param name="HasContainers">False for a directory with a compose file and no containers, e.g. after down.</param>
public sealed record UnmanagedStackSnapshot(
    string Name, string Directory, IReadOnlyList<string> ConfigFiles, bool IsSystem, bool HasContainers);

public enum UnmanagedStackAction
{
    /// <summary>docker compose up -d.</summary>
    Up,

    /// <summary>docker compose pull.</summary>
    Pull,

    /// <summary>docker compose restart.</summary>
    Restart,

    /// <summary>docker compose down; volumes stay.</summary>
    Down,
}

public enum ContainerState
{
    Unknown,
    Created,
    Running,
    Paused,
    Restarting,
    Removing,
    Exited,
    Dead,
}

/// <summary>Which part of a container's log to read.</summary>
/// <param name="TailLines">How many of the last lines, at least one.</param>
/// <param name="Since">Only lines written at or after this moment; null for no lower bound.</param>
public sealed record ContainerLogQuery(int TailLines, DateTimeOffset? Since);

/// <summary>One line of a container's log. It may hold secrets the application printed itself.</summary>
/// <param name="At">When Docker received the line; null when the agent did not report it.</param>
public sealed record ContainerLogLine(DateTimeOffset? At, LogStream Stream, string Text);

public enum LogStream
{
    Stdout,
    Stderr,
}

/// <summary>A deployed file of a stack as it is on the host.</summary>
/// <param name="Path">Relative to the stack directory; the compose file is <see cref="StackBundle.ComposeFileName"/>.</param>
/// <param name="BlobSha">Git's blob id of its content; null unless <paramref name="State"/> is <see cref="HostFileState.Present"/>.</param>
public sealed record HostStackFile(string Path, HostFileState State, string? BlobSha);

public enum HostFileState
{
    Present,
    Missing,
    NotAFile,
    TooLarge,
}

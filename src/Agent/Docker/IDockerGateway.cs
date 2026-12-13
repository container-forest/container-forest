using ContainerForest.Agent.Commands;
using ContainerForest.Contracts.Agent;

namespace ContainerForest.Agent.Docker;

/// <summary>
/// The agent's view of the local Docker Engine. Failures are reported as <see cref="AgentCommandException"/>
/// subclasses, so command handlers do not depend on the Docker client library.
/// </summary>
public interface IDockerGateway
{
    Task<string> GetVersionAsync(CancellationToken cancellationToken);

    /// <summary>All containers, including stopped ones.</summary>
    Task<IReadOnlyList<ContainerInfo>> ListContainersAsync(CancellationToken cancellationToken);

    /// <summary>All containers created by docker compose, with the labels that tell where their project lives.</summary>
    Task<IReadOnlyList<ComposeContainer>> ListComposeContainersAsync(CancellationToken cancellationToken);

    /// <summary>One container by its full id, including a stopped one; null when it does not exist.</summary>
    Task<ContainerInfo?> FindContainerAsync(string containerId, CancellationToken cancellationToken);

    /// <summary>
    /// Follows Docker's container events and passes each one to <paramref name="onEvent"/> in order, until cancelled
    /// or until the daemon ends the stream (it then returns).
    /// </summary>
    Task WatchContainerEventsAsync(Func<DockerContainerEvent, CancellationToken, Task> onEvent, CancellationToken cancellationToken);

    /// <summary>docker inspect of one container, without the values of its environment variables.</summary>
    /// <exception cref="ContainerNotFoundException">No such container.</exception>
    Task<ContainerDetails> InspectContainerAsync(string containerId, CancellationToken cancellationToken);

    /// <summary>Succeeds when the container is already running.</summary>
    Task StartContainerAsync(string containerId, CancellationToken cancellationToken);

    /// <summary>Succeeds when the container is already stopped.</summary>
    /// <param name="stopTimeout">How long the process may shut down gracefully before Docker kills it.</param>
    Task StopContainerAsync(string containerId, TimeSpan stopTimeout, CancellationToken cancellationToken);

    Task RestartContainerAsync(string containerId, TimeSpan stopTimeout, CancellationToken cancellationToken);

    /// <summary>docker rm without force, keeping volumes: Docker refuses a running container.</summary>
    Task RemoveContainerAsync(string containerId, CancellationToken cancellationToken);

    /// <summary>
    /// Reads the container's log and passes each line to <paramref name="onLine"/> in order. Without
    /// <paramref name="follow"/> it returns at the end of the log; with it, when the container stops or on cancellation.
    /// </summary>
    /// <param name="tailLines">How many of the last lines; 0 for all.</param>
    /// <param name="since">Only lines written at or after this moment; null for no lower bound.</param>
    /// <param name="follow">Keep reading new lines, as docker logs -f.</param>
    /// <param name="onOpened">Awaited once Docker has opened the log, before the first line.</param>
    /// <param name="onLine">Awaited before the next line is read, so a slow consumer slows the read down.</param>
    Task ReadContainerLogsAsync(
        string containerId,
        int tailLines,
        DateTimeOffset? since,
        bool follow,
        Func<CancellationToken, Task>? onOpened,
        Func<LogLine, CancellationToken, Task> onLine,
        CancellationToken cancellationToken);

    /// <summary>Creates an exec in a running container (docker exec without starting it).</summary>
    /// <returns>The exec id.</returns>
    /// <exception cref="ContainerNotFoundException">No such container.</exception>
    /// <exception cref="DockerCommandFailedException">The container isn't running, or Docker refused.</exception>
    Task<string> CreateExecAsync(string containerId, ExecSpec spec, CancellationToken cancellationToken);

    /// <summary>Starts a created exec and returns its connection; the caller disposes it to hang up.</summary>
    Task<ITerminalStream> StartExecAsync(string execId, bool tty, CancellationToken cancellationToken);

    Task ResizeExecAsync(string execId, int cols, int rows, CancellationToken cancellationToken);

    /// <summary>The exit code of an ended exec; null while it still runs or when Docker can't tell.</summary>
    Task<int?> GetExecExitCodeAsync(string execId, CancellationToken cancellationToken);

    /// <summary>
    /// Attaches to a running container's main process (docker attach, ADR-0022): its output from now on, and its stdin
    /// when <paramref name="stdin"/>. The caller disposes the connection to detach; the container keeps running.
    /// </summary>
    /// <returns>The connection, and whether the container has a TTY.</returns>
    /// <exception cref="ContainerNotFoundException">No such container.</exception>
    /// <exception cref="DockerCommandFailedException">The container isn't running, or Docker refused.</exception>
    Task<(ITerminalStream Stream, bool Tty)> AttachAsync(string containerId, bool stdin, CancellationToken cancellationToken);

    Task ResizeContainerAsync(string containerId, int cols, int rows, CancellationToken cancellationToken);

    /// <summary>The exit code of a stopped container; null while it runs or when Docker can't tell.</summary>
    Task<int?> GetContainerExitCodeAsync(string containerId, CancellationToken cancellationToken);
}

/// <param name="Action">Docker's action, e.g. "start", "die", "health_status: unhealthy".</param>
/// <param name="ExitCode">The exit code a "die" event carries; null for other actions.</param>
public sealed record DockerContainerEvent(string ContainerId, string Action, DateTimeOffset At, int? ExitCode = null);

/// <summary>A container of a compose project and where compose ran that project from, by the container's labels.</summary>
/// <param name="WorkingDirectory">The project directory, absolute; empty when the label is missing.</param>
/// <param name="ConfigFiles">The compose files, absolute, in the order compose read them.</param>
/// <param name="EnvFiles">The files given with --env-file; empty when compose used the project directory's .env.</param>
public sealed record ComposeContainer(
    ContainerInfo Info, string WorkingDirectory, IReadOnlyList<string> ConfigFiles, IReadOnlyList<string> EnvFiles);

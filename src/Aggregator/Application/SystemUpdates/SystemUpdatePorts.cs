using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.SystemUpdates;

namespace ContainerForest.Aggregator.Application.SystemUpdates;

/// <summary>The agent's self-update commands (ADR-0027). Like every command, they fail at once when the agent is offline.</summary>
public interface ISystemUpdateChannel
{
    /// <summary>Pulls <paramref name="tag"/> of the image the container runs; the agent takes the repository from the container.</summary>
    /// <exception cref="Agents.AgentException"/>
    Task PullAsync(EnvironmentId environmentId, string containerId, string tag, Action<string> onProgress, CancellationToken cancellationToken);

    /// <summary>Starts the agent's helper container; returns once it runs.</summary>
    /// <param name="updateId">A lowercase UUID; the status is asked for by it.</param>
    /// <exception cref="Agents.AgentException"/>
    Task StartAsync(
        EnvironmentId environmentId,
        string updateId,
        IReadOnlyList<string> containerIds,
        string tag,
        TimeSpan healthTimeout,
        CancellationToken cancellationToken);

    /// <exception cref="Agents.AgentException">With <see cref="Agents.AgentErrorKind.NotFound"/> for an update the host has no record of.</exception>
    Task<AgentUpdateStatus> GetStatusAsync(EnvironmentId environmentId, string updateId, CancellationToken cancellationToken);
}

public enum AgentUpdateState
{
    Running,
    Succeeded,
    RolledBack,
    Failed,
}

/// <param name="UpdatedContainerIds">The containers of the request (their ids then) that run the new version.</param>
public sealed record AgentUpdateStatus(AgentUpdateState State, IReadOnlyList<string> Log, IReadOnlyList<string> UpdatedContainerIds);

/// <summary>What there is to install, from the project's GitHub repository.</summary>
public interface IReleaseCatalog
{
    /// <param name="fromRevision">The commit the aggregator runs, to list what main adds to it; null when unknown.</param>
    Task<ReleaseList> GetAsync(string? fromRevision, CancellationToken cancellationToken);
}

/// <summary>The newest commit of main whose images were built.</summary>
public sealed record MainBuild(string Commit, DateTimeOffset? CommittedAt, string Subject);

public sealed record ReleaseInfo(string Version, string Name, DateTimeOffset? PublishedAt, bool Prerelease, string? Notes, string Url);

public sealed record CommitSummary(string Commit, string Subject);

/// <param name="MainChanges">The newest commits main has over the running revision; empty when either is unknown.</param>
/// <param name="Problem">Why the list is incomplete, e.g. GitHub could not be reached; a tag can still be typed in.</param>
public sealed record ReleaseList(
    MainBuild? Main,
    IReadOnlyList<ReleaseInfo> Releases,
    IReadOnlyList<CommitSummary> MainChanges,
    int MainChangesTotal,
    string? Problem);

public interface IUpdateRunRepository
{
    void Add(UpdateRun run);

    Task<UpdateRun?> FindAsync(UpdateRunId id, CancellationToken cancellationToken);

    Task<UpdateRun?> FindActiveAsync(CancellationToken cancellationToken);

    /// <summary>The newest run of any status.</summary>
    Task<UpdateRun?> FindLatestAsync(CancellationToken cancellationToken);
}

/// <summary>Writes the unencrypted archive a run keeps next to the aggregator's data (ADR-0027).</summary>
public interface ILocalBackupWriter
{
    /// <summary>The aggregator's data directory, where the database is.</summary>
    string DataDirectory { get; }

    /// <summary>Writes the database and the key ring to <paramref name="path"/>, readable by the aggregator's user only.</summary>
    /// <returns>The archive's size.</returns>
    /// <exception cref="Backups.BackupFailedException"/>
    Task<long> WriteAsync(string path, CancellationToken cancellationToken);
}

public sealed class SystemUpdateOptions
{
    public const string SectionName = "SystemUpdates";

    /// <summary>The GitHub repository releases and builds of main come from.</summary>
    public string Repository { get; set; } = "container-forest/container-forest";

    public string GitHubApiUrl { get; set; } = "https://api.github.com";

    /// <summary>How long a new container has to become healthy before the helper puts the old one back.</summary>
    public int HealthTimeoutSeconds { get; set; } = 300;

    /// <summary>How many agents update at once.</summary>
    public int AgentParallelism { get; set; } = 3;

    public bool IsValid() =>
        System.Text.RegularExpressions.Regex.IsMatch(Repository, @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+\z")
        && Uri.TryCreate(GitHubApiUrl, UriKind.Absolute, out var api) && api.Scheme == Uri.UriSchemeHttps
        && HealthTimeoutSeconds is >= 30 and <= 3600
        && AgentParallelism is >= 1 and <= 16;
}

/// <summary>Lets one change of the active run happen at a time: the worker's pass or an administrator's request.</summary>
public sealed class SystemUpdateGate
{
    private readonly SemaphoreSlim gate = new(1, 1);

    public async Task<IDisposable> EnterAsync(CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        return new Releaser(gate);
    }

    private sealed class Releaser(SemaphoreSlim gate) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0)
            {
                gate.Release();
            }
        }
    }
}

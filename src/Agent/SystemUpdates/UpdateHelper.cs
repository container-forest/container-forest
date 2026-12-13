using System.Globalization;
using ContainerForest.Agent.Commands;
using ContainerForest.Agent.Compose;
using ContainerForest.Contracts.Agent;

namespace ContainerForest.Agent.SystemUpdates;

/// <summary>
/// The helper container's work (ADR-0027): for each container of the plan, in order, keep the old image, put the
/// pulled build behind the compose file's moving tag, recreate the one service and wait until it is healthy; put the
/// old image back when it is not. It runs in its own container, so it outlives the agent and the aggregator it replaces.
/// </summary>
public sealed class UpdateHelper(
    ISystemUpdateDocker docker,
    IComposeRunner compose,
    SystemUpdateStore store,
    TimeProvider time,
    ILogger<UpdateHelper> logger)
{
    /// <summary>The first argument of the agent's image that runs the helper instead of the agent.</summary>
    public const string Command = "update-helper";

    /// <summary>How long a container without a health check must run without restarting to count as healthy.</summary>
    public TimeSpan StableFor { get; init; } = TimeSpan.FromSeconds(20);

    /// <summary>How long the helper waits for the old version to come back after a rollback.</summary>
    public TimeSpan RollbackTimeout { get; init; } = TimeSpan.FromMinutes(3);

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>The aggregator's database file in its data directory, and the copy it keeps before migrating.</summary>
    public const string DatabaseFile = "aggregator.db";
    public const string BeforeMigrationSuffix = ".before-migration";

    private const int MaxLogLines = 400;

    private readonly List<string> log = [];
    private readonly List<string> updated = [];
    private SystemUpdatePlan? plan;

    public static string Stamp(DateTimeOffset at, string line) =>
        $"{at.UtcDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture)} {line}";

    /// <returns>The process exit code: 0 when every container was updated.</returns>
    public async Task<int> RunAsync(string planPath, CancellationToken cancellationToken)
    {
        var updateId = Path.GetFileName(Path.GetDirectoryName(planPath)) ?? "";
        plan = SystemUpdateStore.IsValidId(updateId) ? store.ReadPlan(updateId) : null;
        if (plan is null)
        {
            logger.LogError("No readable update plan at {Path}", planPath);
            return 2;
        }

        var state = SystemUpdateState.Succeeded;
        foreach (var target in plan.Targets)
        {
            state = await UpdateAsync(target, cancellationToken);
            if (state != SystemUpdateState.Succeeded)
            {
                Write($"Stopped: {plan.Targets.Count - plan.Targets.ToList().IndexOf(target) - 1} container(s) after {target.Name} were left as they were.");
                break;
            }
        }

        Write(state switch
        {
            SystemUpdateState.Succeeded => "Done.",
            SystemUpdateState.RolledBack => "Rolled back.",
            _ => "Failed.",
        }, state);
        return state == SystemUpdateState.Succeeded ? 0 : 1;
    }

    private async Task<SystemUpdateState> UpdateAsync(SystemUpdateTarget target, CancellationToken cancellationToken)
    {
        Write($"Updating {target.Name} ({target.Component}) to {target.TargetTag}");
        DateTimeOffset startedAt;
        string newImageId;
        try
        {
            newImageId = await docker.FindImageIdAsync(target.Target, cancellationToken)
                ?? throw new DockerCommandFailedException($"{target.Target} is not on this host.");
            await docker.TagAsync(target.OldImageId, target.Repository, target.RollbackTag, cancellationToken);
            Write($"Kept the old image as {target.Repository}:{target.RollbackTag}");
            startedAt = time.GetUtcNow();
            await docker.TagAsync(target.Target, target.Repository, target.MovingTag, cancellationToken);
            Write($"Tagged {target.Target} as {target.Moving}");
            await compose.RunAsync(ComposeInvocation.SystemServiceUp(target), new LogProgress(this), cancellationToken);
        }
        catch (Exception ex) when (ex is AgentCommandException or IOException)
        {
            Write($"Could not update {target.Name}: {ex.Message}");
            return await RollBackAsync(target, time.GetUtcNow(), cancellationToken);
        }

        var problem = await WaitHealthyAsync(target, newImageId, startedAt, TimeSpan.FromSeconds(plan!.HealthTimeoutSeconds), cancellationToken);
        if (problem is not null)
        {
            Write($"{target.Name} is not healthy: {problem}");
            return await RollBackAsync(target, startedAt, cancellationToken);
        }

        Write($"{target.Name} is healthy on {target.TargetTag}");
        updated.Add(target.ContainerId);
        try
        {
            await docker.UntagAsync($"{target.Repository}:{target.RollbackTag}", cancellationToken);
        }
        catch (AgentCommandException ex)
        {
            Write($"Could not remove {target.Repository}:{target.RollbackTag}: {ex.Message}");
        }

        Write(null);
        return SystemUpdateState.Succeeded;
    }

    /// <returns>Null when the new container is healthy; otherwise why not.</returns>
    private async Task<string?> WaitHealthyAsync(
        SystemUpdateTarget target, string imageId, DateTimeOffset startedAt, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = startedAt + timeout;
        while (time.GetUtcNow() < deadline)
        {
            var container = await TryFindAsync(target, cancellationToken);
            if (container is not null && container.ImageId == imageId)
            {
                if (container.RestartCount > 0 || container.Restarting)
                {
                    return "it restarted after starting";
                }

                if (!container.Running && container.StartedAt is not null)
                {
                    return "it stopped after starting";
                }

                if (container.Health == "unhealthy")
                {
                    return "its health check fails";
                }

                if (container.Running && IsHealthy(target, container, startedAt))
                {
                    return null;
                }
            }

            await Task.Delay(PollInterval, time, cancellationToken);
        }

        return target.Component == "agent"
            ? $"the new agent did not connect to the aggregator within {timeout.TotalSeconds:0} s"
            : $"not healthy within {timeout.TotalSeconds:0} s";
    }

    private bool IsHealthy(SystemUpdateTarget target, SystemContainer container, DateTimeOffset startedAt)
    {
        if (target.Component == "agent")
        {
            // The new agent writes the marker once its session has lasted: it reached the aggregator and was accepted.
            return store.LastConnectedAt() is { } connected && connected > startedAt;
        }

        if (container.Health is not null)
        {
            return container.Health == "healthy";
        }

        return container.StartedAt is { } started && time.GetUtcNow() - started >= StableFor;
    }

    private async Task<SystemContainer?> TryFindAsync(SystemUpdateTarget target, CancellationToken cancellationToken)
    {
        try
        {
            return await docker.FindServiceContainerAsync(target.Project, target.Service, cancellationToken);
        }
        catch (AgentCommandException ex)
        {
            logger.LogWarning("Could not inspect {Service}: {Reason}", target.Service, ex.Message);
            return null;
        }
    }

    private async Task<SystemUpdateState> RollBackAsync(SystemUpdateTarget target, DateTimeOffset startedAt, CancellationToken cancellationToken)
    {
        Write($"Rolling back {target.Name}");
        try
        {
            await docker.TagAsync(target.OldImageId, target.Repository, target.MovingTag, cancellationToken);
            Write($"Tagged the old image as {target.Moving} again");
            if (target.RestoreDirectory is not null)
            {
                await compose.RunAsync(ComposeInvocation.SystemServiceStop(target), new LogProgress(this), cancellationToken);
                RestoreDatabase(target.RestoreDirectory, startedAt);
            }

            var restartedAt = time.GetUtcNow();
            await compose.RunAsync(ComposeInvocation.SystemServiceUp(target), new LogProgress(this), cancellationToken);
            var problem = await WaitHealthyAsync(target, target.OldImageId, restartedAt, RollbackTimeout, cancellationToken);
            Write(problem is null ? $"{target.Name} runs the old version again" : $"The old version is not healthy either: {problem}");
            return problem is null ? SystemUpdateState.RolledBack : SystemUpdateState.Failed;
        }
        catch (Exception ex) when (ex is AgentCommandException or IOException or UnauthorizedAccessException)
        {
            Write($"The rollback failed: {ex.Message}");
            return SystemUpdateState.Failed;
        }
    }

    /// <summary>
    /// Puts back the copy the new aggregator made before migrating, if it migrated after this update started: the old
    /// version does not know the new schema. The WAL files of the new version go too, or SQLite would replay them.
    /// The copy is written into the existing file, which keeps its owner (the aggregator does not run as root).
    /// </summary>
    private void RestoreDatabase(string directory, DateTimeOffset startedAt)
    {
        var database = Path.Combine(directory, DatabaseFile);
        var before = database + BeforeMigrationSuffix;
        var copy = new FileInfo(before);
        if (!copy.Exists || new DateTimeOffset(copy.LastWriteTimeUtc, TimeSpan.Zero) < startedAt.AddSeconds(-5))
        {
            Write("The new version did not migrate the database; it stays as it is");
            return;
        }

        using (var source = File.OpenRead(before))
        using (var target = new FileStream(database, FileMode.Truncate, FileAccess.Write))
        {
            source.CopyTo(target);
        }

        foreach (var suffix in new[] { "-wal", "-shm" })
        {
            File.Delete(database + suffix);
        }

        Write($"Put back the database as it was before the migration ({copy.LastWriteTimeUtc:HH:mm:ss})");
    }

    /// <summary>Adds a line (when not null) and writes the status file.</summary>
    private void Write(string? line, SystemUpdateState state = SystemUpdateState.Running)
    {
        if (line is not null)
        {
            logger.LogInformation("{Line}", line);
            lock (log)
            {
                log.Add(Stamp(time.GetUtcNow(), line));
                if (log.Count > MaxLogLines)
                {
                    log.RemoveRange(0, log.Count - MaxLogLines);
                }
            }
        }

        string[] lines;
        lock (log)
        {
            lines = [.. log];
        }

        try
        {
            store.WriteProgress(plan!.UpdateId, new SystemUpdateProgress(state, lines, [.. updated]));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Could not write the update's status: {Reason}", ex.Message);
        }
    }

    private sealed class LogProgress(UpdateHelper helper) : ICommandProgress
    {
        public Task ReportAsync(string line, CancellationToken cancellationToken)
        {
            helper.Write("  " + line);
            return Task.CompletedTask;
        }
    }

    /// <summary>Runs the helper from the agent's image: <c>update-helper &lt;plan path&gt;</c>.</summary>
    public static async Task<int> RunFromCommandLineAsync(string planPath)
    {
        var dataDirectory = Path.GetDirectoryName(Path.GetDirectoryName(Path.GetDirectoryName(Path.GetFullPath(planPath))))!;
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new Configuration.AgentOptions { DataDirectory = dataDirectory }));
        builder.Services.AddSingleton<Docker.DockerDotNetGateway>(_ => new Docker.DockerDotNetGateway());
        builder.Services.AddSingleton<ISystemUpdateDocker>(sp => sp.GetRequiredService<Docker.DockerDotNetGateway>());
        builder.Services.AddSingleton<IComposeRunner, DockerComposeCli>();
        builder.Services.AddSingleton(new SystemUpdateStore(dataDirectory));
        builder.Services.AddSingleton<UpdateHelper>();
        using var host = builder.Build();
        return await host.Services.GetRequiredService<UpdateHelper>().RunAsync(planPath, CancellationToken.None);
    }
}

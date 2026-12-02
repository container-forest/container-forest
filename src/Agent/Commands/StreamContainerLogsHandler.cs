using ContainerForest.Agent.Configuration;
using ContainerForest.Agent.Docker;
using ContainerForest.Contracts.Agent;
using Microsoft.Extensions.Options;

namespace ContainerForest.Agent.Commands;

/// <summary>
/// Sends the end of a container's log as LogBatch messages, then a successful result. With follow it keeps sending
/// new lines until the container stops or the aggregator cancels the request (ADR-0022).
/// </summary>
public sealed class StreamContainerLogsHandler(
    IDockerGateway docker, IOptions<AgentOptions> options, TimeProvider time, ILogger<StreamContainerLogsHandler> logger)
    : AgentCommandHandler<StreamContainerLogs>(logger)
{
    protected override async Task<CommandResult> ExecuteAsync(
        StreamContainerLogs command, ICommandProgress progress, CancellationToken cancellationToken)
    {
        var containerId = ContainerIds.Validate(command.ContainerId);
        if (command.TailLines < 0)
        {
            throw new InvalidCommandArgumentException("tail_lines must not be negative.");
        }

        if (command.SinceUnixMs < 0)
        {
            throw new InvalidCommandArgumentException("since_unix_ms must not be negative.");
        }

        if (progress is not ILogSink sink)
        {
            throw new InvalidOperationException($"The progress of {Handles} must also be an {nameof(ILogSink)}.");
        }

        var batcher = new LogBatcher(sink, time);
        var since = command.SinceUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(command.SinceUnixMs) : (DateTimeOffset?)null;
        if (command.Follow)
        {
            await FollowAsync(containerId, command.TailLines, since, batcher, cancellationToken);
        }
        else
        {
            await docker.ReadContainerLogsAsync(
                containerId, command.TailLines, since, follow: false, onOpened: null, batcher.AddAsync, cancellationToken);
            await batcher.FlushAsync(cancellationToken);
        }

        // The lines themselves stay out of the agent log: applications may print secrets.
        logger.LogDebug(
            "Sent {LineCount} log lines of container {ContainerId}, dropped {DroppedCount}",
            batcher.SentLines, containerId, batcher.DroppedLines);
        return new CommandResult();
    }

    private async Task FollowAsync(
        string containerId, int tailLines, DateTimeOffset? since, LogBatcher batcher, CancellationToken cancellationToken)
    {
        // The tail comes at once; only what follows it is held to the rate.
        var rate = options.Value.LogFollowLinesPerSecond;
        var limiter = new LogRateLimiter(rate, burst: rate + tailLines, time);

        using var flushing = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var flushLoop = batcher.RunFlushLoopAsync(flushing.Token);
        try
        {
            await docker.ReadContainerLogsAsync(
                containerId,
                tailLines,
                since,
                follow: true,
                onOpened: batcher.SendNowAsync,
                (line, ct) =>
                {
                    if (limiter.TryTake())
                    {
                        return batcher.AddAsync(line, ct);
                    }

                    batcher.Drop();
                    return Task.CompletedTask;
                },
                cancellationToken);
        }
        finally
        {
            await flushing.CancelAsync();
            await flushLoop;
        }

        // The container stopped: what is left goes out before the result.
        await batcher.FlushAsync(cancellationToken);
    }
}

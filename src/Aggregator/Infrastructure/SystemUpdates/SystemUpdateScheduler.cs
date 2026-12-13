using ContainerForest.Aggregator.Application.SystemUpdates;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ContainerForest.Aggregator.Infrastructure.SystemUpdates;

/// <summary>Runs a pass of <see cref="SystemUpdateWorker"/> every few seconds; with no running step a pass is one query.</summary>
internal sealed partial class SystemUpdateScheduler(SystemUpdateWorker worker, TimeProvider time, ILogger<SystemUpdateScheduler> logger)
    : BackgroundService
{
    public static readonly TimeSpan Tick = TimeSpan.FromSeconds(2);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Tick, time);
        do
        {
            try
            {
                await worker.RunOnceAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(exception);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "A pass of the system update failed")]
    private partial void LogFailed(Exception exception);
}

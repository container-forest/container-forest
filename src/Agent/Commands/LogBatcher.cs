using ContainerForest.Contracts.Agent;
using Google.Protobuf;

namespace ContainerForest.Agent.Commands;

/// <summary>
/// Collects log lines into LogBatch messages: one message per line would cost a stream write each.
/// A batch is sent when it has <see cref="MaxLines"/> lines or <see cref="MaxBytes"/>, or <see cref="MaxDelay"/>
/// after its first line, so that slow output is not held back.
/// </summary>
/// <remarks>
/// Thread-safe: a follow adds lines from its read loop while <see cref="RunFlushLoopAsync"/> sends what has waited
/// <see cref="MaxDelay"/>, since a follow may wait for its next line indefinitely.
/// </remarks>
public sealed class LogBatcher(ILogSink sink, TimeProvider time)
{
    public const int MaxLines = 200;

    /// <summary>Well under gRPC's 4 MB message limit, whatever the lines hold.</summary>
    public const int MaxBytes = 1024 * 1024;

    public static readonly TimeSpan MaxDelay = TimeSpan.FromMilliseconds(100);

    private readonly SemaphoreSlim gate = new(1, 1);
    private List<LogLine> lines = [];
    private int bytes;
    private long dropped;
    private long firstLineAt;

    /// <summary>Lines sent so far; for the agent log, which never gets the text itself.</summary>
    public int SentLines { get; private set; }

    /// <summary>Lines counted as dropped so far.</summary>
    public long DroppedLines { get; private set; }

    public async Task AddAsync(LogLine line, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            var size = CodedOutputStream.ComputeMessageSize(line);
            if (lines.Count > 0 && bytes + size > MaxBytes)
            {
                await SendLockedAsync(cancellationToken);
            }

            if (lines.Count == 0)
            {
                firstLineAt = time.GetTimestamp();
            }

            lines.Add(line);
            bytes += size;
            if (lines.Count >= MaxLines || time.GetElapsedTime(firstLineAt) >= MaxDelay)
            {
                await SendLockedAsync(cancellationToken);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Counts a line that is not sent; the count goes out with the next batch.</summary>
    public void Drop() => Interlocked.Increment(ref dropped);

    /// <summary>Sends the collected lines and the dropped count, if any.</summary>
    public Task FlushAsync(CancellationToken cancellationToken) => FlushAsync(force: false, cancellationToken);

    /// <summary>Sends a batch even when it is empty: a follow's first batch says the log is open.</summary>
    public Task SendNowAsync(CancellationToken cancellationToken) => FlushAsync(force: true, cancellationToken);

    /// <summary>Until cancelled, sends every <see cref="MaxDelay"/> what has waited that long, and the dropped count.</summary>
    public async Task RunFlushLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(MaxDelay, time, cancellationToken);
                await gate.WaitAsync(cancellationToken);
                try
                {
                    var due = lines.Count > 0 && time.GetElapsedTime(firstLineAt) >= MaxDelay;
                    if (due || Interlocked.Read(ref dropped) > 0)
                    {
                        await SendLockedAsync(cancellationToken);
                    }
                }
                finally
                {
                    gate.Release();
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private async Task FlushAsync(bool force, CancellationToken cancellationToken)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (force || lines.Count > 0 || Interlocked.Read(ref dropped) > 0)
            {
                await SendLockedAsync(cancellationToken);
            }
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task SendLockedAsync(CancellationToken cancellationToken)
    {
        // The sink may keep the list (a message holds its lines), so the next batch starts a new one.
        var batch = lines;
        lines = [];
        bytes = 0;
        var droppedNow = Interlocked.Exchange(ref dropped, 0);
        await sink.SendAsync(batch, droppedNow, cancellationToken);
        SentLines += batch.Count;
        DroppedLines += droppedNow;
    }
}

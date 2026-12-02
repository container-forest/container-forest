using System.Runtime.CompilerServices;
using System.Threading.Channels;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Contracts.Agent;
using LogStream = ContainerForest.Aggregator.Application.Agents.LogStream;
using ProtoLogStream = ContainerForest.Contracts.Agent.LogStream;

namespace ContainerForest.Aggregator.Infrastructure.Agents;

/// <summary>
/// One StreamContainerLogs request with follow. Batches arrive on the connection's receive loop, which must never
/// wait for a slow reader: they go into a bounded channel, and what doesn't fit is counted as dropped.
/// </summary>
internal sealed class ContainerLogFollow : IContainerLogFollow
{
    /// <summary>Batches waiting for the reader; the agent sends at most a few a second per follow.</summary>
    public const int Capacity = 256;

    private readonly Channel<ContainerLogChunk> chunks = Channel.CreateBounded<ContainerLogChunk>(
        new BoundedChannelOptions(Capacity) { SingleReader = true, SingleWriter = true });

    private readonly TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly CancellationTokenSource stop = new();
    private readonly Lock gate = new();
    private long droppedByUs;
    private Task? request;

    /// <summary>Completed by the agent's first batch, which it sends once Docker has opened the log.</summary>
    public Task Opened => opened.Task;

    /// <summary>Cancelled by <see cref="DisposeAsync"/>; the request runs with it, so cancelling asks the agent to stop.</summary>
    public CancellationToken Stopping => stop.Token;

    /// <summary>Runs <paramref name="send"/> (the request) and ends the stream of chunks with its outcome.</summary>
    public void Start(Func<Task> send)
    {
        request = RunAsync(send);
    }

    /// <summary>The request ended: the outcome of the follow, or why it never started.</summary>
    public Task Completion => request ?? throw new InvalidOperationException("The follow has not been started.");

    /// <summary>Called for every LogBatch of the request on the receive loop: never blocks.</summary>
    public void Add(LogBatch batch)
    {
        opened.TrySetResult();
        lock (gate)
        {
            var lines = batch.Lines.Select(ToLine).ToList();
            if (lines.Count == 0 && batch.DroppedLines == 0)
            {
                return;
            }

            var chunk = new ContainerLogChunk(lines, batch.DroppedLines + droppedByUs);
            if (chunks.Writer.TryWrite(chunk))
            {
                droppedByUs = 0;
            }
            else
            {
                droppedByUs += batch.DroppedLines + lines.Count;
            }
        }
    }

    public async IAsyncEnumerable<ContainerLogChunk> ReadAllAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var chunk in chunks.Reader.ReadAllAsync(cancellationToken))
        {
            yield return chunk;
        }

        // What the reader fell behind by when the channel was full and nothing got in after.
        long rest;
        lock (gate)
        {
            rest = droppedByUs;
            droppedByUs = 0;
        }

        if (rest > 0)
        {
            yield return new ContainerLogChunk([], rest);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        if (request is not null)
        {
            try
            {
                await request;
            }
            catch
            {
                // The outcome was the reader's to see; disposing only stops the follow.
            }
        }

        stop.Dispose();
    }

    private async Task RunAsync(Func<Task> send)
    {
        try
        {
            await send();
            chunks.Writer.TryComplete();
        }
        catch (Exception ex)
        {
            chunks.Writer.TryComplete(stop.IsCancellationRequested ? null : ex);
            throw;
        }
        finally
        {
            // An agent that answers without a batch (an error, an old agent) has not opened anything.
            opened.TrySetCanceled();
        }
    }

    private static ContainerLogLine ToLine(LogLine line) => new(
        line.TimestampUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(line.TimestampUnixMs) : null,
        line.Stream == ProtoLogStream.Stderr ? LogStream.Stderr : LogStream.Stdout,
        line.Text);
}

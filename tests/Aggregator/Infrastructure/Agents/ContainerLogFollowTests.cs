using ContainerForest.Aggregator.Infrastructure.Agents;
using ContainerForest.Contracts.Agent;

namespace ContainerForest.Aggregator.Infrastructure.Tests.Agents;

public class ContainerLogFollowTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task First_batch_opens_the_follow_and_the_result_ends_it()
    {
        var result = new TaskCompletionSource();
        var follow = new ContainerLogFollow();
        follow.Start(() => result.Task);

        follow.Add(new LogBatch());
        await follow.Opened.WaitAsync(Ct);
        follow.Add(Batch("ready"));
        result.SetResult();

        var chunks = await follow.ReadAllAsync(Ct).ToListAsync(Ct);
        Assert.Equal("ready", Assert.Single(Assert.Single(chunks).Lines).Text);
    }

    [Fact]
    public async Task Error_before_the_first_batch_fails_the_open()
    {
        var follow = new ContainerLogFollow();
        follow.Start(() => Task.FromException(new InvalidOperationException("no such container")));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => follow.Opened);
        await Assert.ThrowsAsync<InvalidOperationException>(() => follow.Completion);
    }

    [Fact]
    public async Task A_slow_reader_loses_batches_and_learns_how_many_lines()
    {
        var result = new TaskCompletionSource();
        var follow = new ContainerLogFollow();
        follow.Start(() => result.Task);

        for (var i = 0; i < ContainerLogFollow.Capacity + 3; i++)
        {
            follow.Add(Batch($"line {i}", "more"));
        }

        result.SetResult();
        var chunks = await follow.ReadAllAsync(Ct).ToListAsync(Ct);

        Assert.Equal(ContainerLogFollow.Capacity * 2, chunks.Sum(c => c.Lines.Count));
        Assert.Equal(6, chunks.Sum(c => c.DroppedLines));
    }

    [Fact]
    public async Task Agent_dropped_lines_pass_through()
    {
        var result = new TaskCompletionSource();
        var follow = new ContainerLogFollow();
        follow.Start(() => result.Task);

        follow.Add(new LogBatch { DroppedLines = 42 });
        result.SetResult();

        var chunk = Assert.Single(await follow.ReadAllAsync(Ct).ToListAsync(Ct));
        Assert.Equal((0, 42L), (chunk.Lines.Count, chunk.DroppedLines));
    }

    [Fact]
    public async Task Disposing_stops_the_request_without_an_error()
    {
        var follow = new ContainerLogFollow();
        follow.Start(() => Task.Delay(Timeout.Infinite, follow.Stopping));

        await follow.DisposeAsync();

        Assert.Empty(await follow.ReadAllAsync(Ct).ToListAsync(Ct));
    }

    private static LogBatch Batch(params string[] texts) =>
        new() { Lines = { texts.Select(t => new LogLine { Stream = LogStream.Stdout, TimestampUnixMs = 1_000, Text = t }) } };
}

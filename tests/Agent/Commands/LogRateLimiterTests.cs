using ContainerForest.Agent.Commands;

namespace ContainerForest.Agent.Tests.Commands;

public class LogRateLimiterTests
{
    private readonly ManualTimeProvider time = new();

    [Fact]
    public void Burst_passes_then_the_rest_waits_for_time()
    {
        var limiter = new LogRateLimiter(linesPerSecond: 10, burst: 15, time);

        Assert.Equal(15, Enumerable.Range(0, 20).Count(_ => limiter.TryTake()));

        time.Advance(TimeSpan.FromMilliseconds(500));
        Assert.Equal(5, Enumerable.Range(0, 20).Count(_ => limiter.TryTake()));
    }

    [Fact]
    public void Idle_time_refills_no_more_than_the_burst()
    {
        var limiter = new LogRateLimiter(linesPerSecond: 10, burst: 0, time);
        time.Advance(TimeSpan.FromHours(1));

        Assert.Equal(10, Enumerable.Range(0, 100).Count(_ => limiter.TryTake()));
    }
}

namespace ContainerForest.Agent.Commands;

/// <summary>
/// A token bucket for the lines of one log follow: a container that writes faster than
/// <c>linesPerSecond</c> must not take the agent's single stream from heartbeats and other commands.
/// </summary>
/// <remarks>Not thread-safe: lines come from one read loop.</remarks>
public sealed class LogRateLimiter
{
    private readonly double linesPerSecond;
    private readonly double capacity;
    private readonly TimeProvider time;
    private double tokens;
    private long refilledAt;

    /// <param name="burst">Lines that may pass at once, e.g. the tail read before following; at least one second's worth.</param>
    public LogRateLimiter(int linesPerSecond, int burst, TimeProvider time)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(linesPerSecond, 1);
        this.linesPerSecond = linesPerSecond;
        capacity = Math.Max(burst, linesPerSecond);
        tokens = capacity;
        this.time = time;
        refilledAt = time.GetTimestamp();
    }

    /// <summary>True when the line may be sent.</summary>
    public bool TryTake()
    {
        var now = time.GetTimestamp();
        tokens = Math.Min(capacity, tokens + time.GetElapsedTime(refilledAt, now).TotalSeconds * linesPerSecond);
        refilledAt = now;
        if (tokens < 1)
        {
            return false;
        }

        tokens--;
        return true;
    }
}

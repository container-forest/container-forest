using ContainerForest.Aggregator.Domain.Common;

namespace ContainerForest.Aggregator.Application.Containers;

/// <summary>
/// Caps the log follows one user holds open: each is a request on an agent's stream and a response held open on the
/// aggregator, and a script (or a forgotten browser tab per container) shouldn't pile them up.
/// </summary>
/// <remarks>A singleton: the counts live as long as the aggregator, which is also how long a follow can live.</remarks>
public sealed class LogFollowLimiter
{
    public const int MaxPerUser = 20;

    private readonly Dictionary<UserId, int> open = [];
    private readonly Lock gate = new();

    /// <summary>Takes one of the user's slots; disposing the result gives it back.</summary>
    /// <exception cref="DomainConflictException">The user already holds <see cref="MaxPerUser"/>.</exception>
    public IDisposable Acquire(UserId user)
    {
        lock (gate)
        {
            var count = open.GetValueOrDefault(user);
            if (count >= MaxPerUser)
            {
                throw new DomainConflictException(
                    $"You already follow {MaxPerUser} container logs; close some before opening more.");
            }

            open[user] = count + 1;
        }

        return new Slot(this, user);
    }

    /// <summary>The user's open follows; for tests.</summary>
    public int OpenFor(UserId user)
    {
        lock (gate)
        {
            return open.GetValueOrDefault(user);
        }
    }

    private void Release(UserId user)
    {
        lock (gate)
        {
            if (open.GetValueOrDefault(user) <= 1)
            {
                open.Remove(user);
            }
            else
            {
                open[user]--;
            }
        }
    }

    private sealed class Slot(LogFollowLimiter owner, UserId user) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                owner.Release(user);
            }
        }
    }
}

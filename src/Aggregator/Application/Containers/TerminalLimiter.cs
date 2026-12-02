using ContainerForest.Aggregator.Domain.Common;

namespace ContainerForest.Aggregator.Application.Containers;

/// <summary>
/// Caps the terminal sessions one user and one environment hold open (ADR-0022): each holds a process in a container,
/// a call to the agent and a WebSocket on the aggregator.
/// </summary>
/// <remarks>A singleton, as long-lived as the sessions it counts.</remarks>
public sealed class TerminalLimiter(TerminalOptions options)
{
    private readonly Dictionary<UserId, int> perUser = [];
    private readonly Dictionary<EnvironmentId, int> perEnvironment = [];
    private readonly Lock gate = new();

    /// <summary>Takes a slot for the user in the environment; disposing the result gives it back.</summary>
    /// <exception cref="DomainConflictException">The user or the environment has no slot left.</exception>
    public IDisposable Acquire(UserId user, EnvironmentId environment)
    {
        lock (gate)
        {
            if (perUser.GetValueOrDefault(user) >= options.MaxSessionsPerUser)
            {
                throw new DomainConflictException(
                    $"You already have {options.MaxSessionsPerUser} terminals open; close one before opening another.");
            }

            if (perEnvironment.GetValueOrDefault(environment) >= options.MaxSessionsPerEnvironment)
            {
                throw new DomainConflictException(
                    $"This environment already has {options.MaxSessionsPerEnvironment} terminals open; try again later.");
            }

            perUser[user] = perUser.GetValueOrDefault(user) + 1;
            perEnvironment[environment] = perEnvironment.GetValueOrDefault(environment) + 1;
        }

        return new Slot(this, user, environment);
    }

    /// <summary>Open sessions of a user; for tests.</summary>
    public int OpenFor(UserId user)
    {
        lock (gate)
        {
            return perUser.GetValueOrDefault(user);
        }
    }

    private void Release(UserId user, EnvironmentId environment)
    {
        lock (gate)
        {
            Decrement(perUser, user);
            Decrement(perEnvironment, environment);
        }
    }

    private static void Decrement<TKey>(Dictionary<TKey, int> counts, TKey key)
        where TKey : notnull
    {
        if (counts.GetValueOrDefault(key) <= 1)
        {
            counts.Remove(key);
        }
        else
        {
            counts[key]--;
        }
    }

    private sealed class Slot(TerminalLimiter owner, UserId user, EnvironmentId environment) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                owner.Release(user, environment);
            }
        }
    }
}

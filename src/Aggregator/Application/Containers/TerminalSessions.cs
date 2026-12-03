using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Containers;

/// <summary>An open terminal session, as administrators see it in the list of open terminals (ADR-0022).</summary>
/// <param name="StackId">The managed stack of the container, if any.</param>
/// <param name="Input">Whether the user types into it: exec, or attach with input.</param>
/// <param name="Details">What the audit log has about it: the program and how many arguments follow, or "read-only".</param>
public sealed record OpenTerminal(
    Guid Id,
    UserId UserId,
    string UserName,
    EnvironmentId EnvironmentId,
    string EnvironmentName,
    StackId? StackId,
    string ContainerName,
    TerminalKind Kind,
    bool Input,
    string Details,
    DateTimeOffset StartedAt);

/// <summary>
/// The terminal sessions open on this aggregator (ADR-0022): caps how many one user and one environment hold (each holds
/// a process in a container, a call to the agent and a WebSocket), lists them for administrators and lets one be closed.
/// </summary>
/// <remarks>A singleton, as long-lived as the sessions it holds.</remarks>
public sealed class TerminalSessions(TerminalOptions options)
{
    private readonly Dictionary<Guid, Slot> open = [];
    private readonly Lock gate = new();

    /// <summary>Takes a slot for the session; disposing the result gives it back and drops the session from the list.</summary>
    /// <exception cref="DomainConflictException">The user or the environment has no slot left.</exception>
    public TerminalSlot Acquire(OpenTerminal terminal)
    {
        lock (gate)
        {
            if (open.Values.Count(s => s.Terminal.UserId == terminal.UserId) >= options.MaxSessionsPerUser)
            {
                throw new DomainConflictException(
                    $"You already have {options.MaxSessionsPerUser} terminals open; close one before opening another.");
            }

            if (open.Values.Count(s => s.Terminal.EnvironmentId == terminal.EnvironmentId) >= options.MaxSessionsPerEnvironment)
            {
                throw new DomainConflictException(
                    $"This environment already has {options.MaxSessionsPerEnvironment} terminals open; try again later.");
            }

            var slot = new Slot(this, terminal);
            open.Add(terminal.Id, slot);
            return slot;
        }
    }

    /// <summary>Every open session, the oldest first.</summary>
    public IReadOnlyList<OpenTerminal> List()
    {
        lock (gate)
        {
            return [.. open.Values.Select(s => s.Terminal).OrderBy(t => t.StartedAt).ThenBy(t => t.Id)];
        }
    }

    public OpenTerminal? Find(Guid id)
    {
        lock (gate)
        {
            return open.GetValueOrDefault(id)?.Terminal;
        }
    }

    /// <summary>Asks the session to close; it ends, and leaves the list, once its connection notices.</summary>
    /// <returns>False when no such session is open.</returns>
    public bool RequestClose(Guid id)
    {
        Slot? slot;
        lock (gate)
        {
            slot = open.GetValueOrDefault(id);
        }

        slot?.RequestClose();
        return slot is not null;
    }

    /// <summary>Open sessions of a user; for tests.</summary>
    public int OpenFor(UserId user)
    {
        lock (gate)
        {
            return open.Values.Count(s => s.Terminal.UserId == user);
        }
    }

    private void Release(Guid id)
    {
        lock (gate)
        {
            open.Remove(id);
        }
    }

    private sealed class Slot(TerminalSessions owner, OpenTerminal terminal) : TerminalSlot
    {
        private readonly CancellationTokenSource close = new();
        private int disposed;

        public override OpenTerminal Terminal => terminal;

        public override CancellationToken CloseRequested => close.Token;

        public void RequestClose()
        {
            try
            {
                close.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Released meanwhile.
            }
        }

        public override void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                owner.Release(terminal.Id);
                close.Dispose();
            }
        }
    }
}

/// <summary>A taken slot of <see cref="TerminalSessions"/>; disposing it gives the slot back.</summary>
public abstract class TerminalSlot : IDisposable
{
    public abstract OpenTerminal Terminal { get; }

    /// <summary>Cancelled when an administrator closes the session.</summary>
    public abstract CancellationToken CloseRequested { get; }

    public abstract void Dispose();
}

using System.Collections.Concurrent;
using System.Security.Cryptography;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Contracts.Agent;

namespace ContainerForest.Aggregator.Infrastructure.Agents;

/// <summary>
/// Pairs an OpenTerminal command with the Terminal call the agent opens for it (ADR-0022). The call proves which
/// session it is with the session's id and a random secret sent only in the command; its environment comes from its
/// credentials (invariant 3), so an agent can't take another environment's session even if it learned the id.
/// </summary>
public sealed class TerminalBroker
{
    public const int SecretLength = 32;

    private readonly ConcurrentDictionary<string, PendingTerminal> pending = new();

    public PendingTerminal Register(EnvironmentId environmentId)
    {
        var terminal = new PendingTerminal(Guid.NewGuid().ToString("N"), RandomNumberGenerator.GetBytes(SecretLength), environmentId);
        pending[terminal.Id] = terminal;
        return terminal;
    }

    /// <summary>The pending session the hello names, if the environment and the secret match; it can be claimed once.</summary>
    public PendingTerminal? Claim(EnvironmentId environmentId, TerminalHello hello)
    {
        if (!pending.TryGetValue(hello.SessionId, out var terminal)
            || terminal.EnvironmentId != environmentId
            || !CryptographicOperations.FixedTimeEquals(terminal.Secret, hello.SessionSecret.Span))
        {
            return null;
        }

        return pending.TryRemove(new KeyValuePair<string, PendingTerminal>(terminal.Id, terminal)) ? terminal : null;
    }

    /// <summary>Gives up on a session: a call that claims it later is refused.</summary>
    public void Forget(PendingTerminal terminal)
    {
        pending.TryRemove(new KeyValuePair<string, PendingTerminal>(terminal.Id, terminal));
        terminal.Claimed.TrySetCanceled();
    }

    /// <summary>Sessions waiting for their call; for tests.</summary>
    public int PendingCount => pending.Count;
}

/// <summary>A terminal session as the aggregator gets it from the agent: on a Terminal call, or on the agent's link (ADR-0023).</summary>
public interface IAgentTerminal : ITerminalSession
{
    /// <summary>Set from the agent's TerminalStarted.</summary>
    new bool Tty { get; set; }
}

/// <param name="Secret">Never logged.</param>
public sealed record PendingTerminal(string Id, byte[] Secret, EnvironmentId EnvironmentId)
{
    /// <summary>Completed with the call once the agent has claimed the session; cancelled by <see cref="TerminalBroker.Forget"/>.</summary>
    public TaskCompletionSource<IAgentTerminal> Claimed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
}

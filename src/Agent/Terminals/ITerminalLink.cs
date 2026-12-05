using ContainerForest.Contracts.Agent;

namespace ContainerForest.Agent.Terminals;

/// <summary>Opens Terminal calls to the aggregator on the current connection (ADR-0022).</summary>
public interface ITerminalLink
{
    /// <summary>
    /// Opens a call for the terminal session <paramref name="sessionId"/>: a Terminal call that lives as long as the
    /// current Connect session, or with capped connections (ADR-0023) the session's messages on the agent's link.
    /// </summary>
    /// <exception cref="InvalidOperationException">The agent is not connected.</exception>
    TerminalCallHandle Open(string sessionId);
}

/// <param name="Session">Cancelled when the Connect session ends: its terminals end with it.</param>
public sealed record TerminalCallHandle(ITerminalCall Call, CancellationToken Session);

/// <summary>One Terminal call. Only one task writes to it at a time.</summary>
public interface ITerminalCall : IDisposable
{
    Task SendAsync(TerminalUp message, CancellationToken cancellationToken);

    /// <summary>Ends the agent's side of the call; the aggregator then ends the session.</summary>
    Task CompleteAsync();

    /// <summary>What the aggregator sends, until it ends the call.</summary>
    IAsyncEnumerable<TerminalDown> ReadAllAsync(CancellationToken cancellationToken);
}

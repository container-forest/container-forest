namespace ContainerForest.Aggregator.Application.Agents;

/// <summary>Which terminals an agent opens (ADR-0022), from its hello.</summary>
public enum AgentTerminalSupport
{
    /// <summary>An agent without terminals, or one that is offline.</summary>
    None,

    /// <summary>Exec is turned off on the host (Agent:Exec:Enabled): only attach without input.</summary>
    WatchOnly,

    /// <summary>Exec, and attach with or without input.</summary>
    Full,
}

public enum TerminalKind
{
    /// <summary>docker exec: a new process in the container.</summary>
    Exec,

    /// <summary>docker attach: the console of the container's main process.</summary>
    Attach,
}

/// <summary>What a terminal session runs (ADR-0022). The command is the user's and may hold a secret: never logged.</summary>
/// <param name="Command">Exec only: the program and its arguments.</param>
/// <param name="Stdin">The session sends input to the process.</param>
/// <param name="User">Exec only; empty for the container's user.</param>
/// <param name="WorkingDir">Exec only; empty for the container's working directory.</param>
/// <param name="Cols">The initial size with a TTY; 0 for Docker's default.</param>
public sealed record TerminalRequest(
    TerminalKind Kind,
    IReadOnlyList<string> Command,
    bool Tty,
    bool Stdin,
    string User,
    string WorkingDir,
    int Cols,
    int Rows);

/// <summary>A running terminal session on an agent. Disposing it ends the session there.</summary>
public interface ITerminalSession : IAsyncDisposable
{
    /// <summary>Whether the process has a terminal; without one its line ends are a bare \n (an older agent: false).</summary>
    bool Tty { get; }

    /// <summary>
    /// What the process prints, then <see cref="TerminalExitEvent"/> when it ends. Ends without an exit when the
    /// agent goes away or the session is disposed. Read by one reader.
    /// </summary>
    IAsyncEnumerable<TerminalEvent> ReadAllAsync(CancellationToken cancellationToken);

    Task SendInputAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);

    Task ResizeAsync(int cols, int rows, CancellationToken cancellationToken);

    /// <summary>Ends the process's input (end of file), not the session.</summary>
    Task CloseInputAsync(CancellationToken cancellationToken);
}

public abstract record TerminalEvent;

/// <param name="IsStderr">From stderr; with a TTY everything is stdout.</param>
public sealed record TerminalOutputEvent(bool IsStderr, ReadOnlyMemory<byte> Data) : TerminalEvent;

/// <param name="ExitCode">Null when Docker could not tell.</param>
public sealed record TerminalExitEvent(int? ExitCode) : TerminalEvent;

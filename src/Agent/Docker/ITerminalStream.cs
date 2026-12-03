namespace ContainerForest.Agent.Docker;

/// <summary>The hijacked connection of a Docker exec (ADR-0022): the process's output, and its stdin when attached.</summary>
public interface ITerminalStream : IDisposable
{
    /// <summary>Reads the next piece of output into <paramref name="buffer"/>.</summary>
    /// <returns>Null at the end of the output: the process ended or closed it.</returns>
    Task<TerminalChunk?> ReadAsync(byte[] buffer, CancellationToken cancellationToken);

    Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken);

    /// <summary>Ends the process's stdin, as Ctrl-D does at the start of a line.</summary>
    void CloseInput();
}

/// <param name="Count">Bytes read into the buffer.</param>
/// <param name="IsStderr">From stderr; with a TTY all output is stdout.</param>
public readonly record struct TerminalChunk(int Count, bool IsStderr);

/// <summary>What to run with docker exec. Never privileged, and no environment variables from outside.</summary>
/// <param name="User">Empty for the container's own user.</param>
/// <param name="WorkingDir">Empty for the container's own working directory.</param>
public sealed record ExecSpec(IReadOnlyList<string> Command, bool Tty, bool Stdin, string User, string WorkingDir);

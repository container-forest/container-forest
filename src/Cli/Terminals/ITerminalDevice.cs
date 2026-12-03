namespace ContainerForest.Cli.Terminals;

/// <summary>The terminal the CLI runs in, for <c>forest container exec -t</c>; tests have none.</summary>
public interface ITerminalDevice
{
    /// <summary>Whether standard input and output are a terminal, not a pipe or a file.</summary>
    bool IsTerminal { get; }

    /// <summary>The size in columns and rows; null when it can't be read.</summary>
    (int Cols, int Rows)? Size { get; }

    /// <summary>
    /// Passes every key to the program as it is typed (no echo, no line editing, Ctrl+C as a byte) until disposed.
    /// </summary>
    IDisposable EnterRawMode();
}

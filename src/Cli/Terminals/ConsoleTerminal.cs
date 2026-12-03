using System.Runtime.InteropServices;

namespace ContainerForest.Cli.Terminals;

/// <summary>
/// The process's console. Raw mode goes through termios on Unix (<c>cfmakeraw</c> on an opaque copy, so the struct's
/// layout, which differs between Linux and macOS, never matters) and console modes on Windows.
/// </summary>
internal sealed partial class ConsoleTerminal : ITerminalDevice
{
    public bool IsTerminal => !Console.IsInputRedirected && !Console.IsOutputRedirected;

    public (int Cols, int Rows)? Size
    {
        get
        {
            try
            {
                return Console.WindowWidth > 0 && Console.WindowHeight > 0 ? (Console.WindowWidth, Console.WindowHeight) : null;
            }
            catch (IOException)
            {
                return null;
            }
        }
    }

    public IDisposable EnterRawMode() => OperatingSystem.IsWindows() ? WindowsRawMode.Enter() : UnixRawMode.Enter();

    private sealed partial class UnixRawMode : IDisposable
    {
        // Larger than struct termios on every supported system (60 bytes on Linux, 72 on macOS).
        private const int TermiosSize = 256;
        private const int StdinFileno = 0;
        private const int TcsaNow = 0;

        private readonly byte[] saved;
        private int restored;

        private UnixRawMode(byte[] saved) => this.saved = saved;

        public static IDisposable Enter()
        {
            var saved = new byte[TermiosSize];
            if (TcGetAttr(StdinFileno, saved) != 0)
            {
                throw new CliException("Could not read the terminal's settings.");
            }

            var raw = (byte[])saved.Clone();
            CfMakeRaw(raw);
            if (TcSetAttr(StdinFileno, TcsaNow, raw) != 0)
            {
                throw new CliException("Could not switch the terminal to raw mode.");
            }

            return new UnixRawMode(saved);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref restored, 1) == 0)
            {
                _ = TcSetAttr(StdinFileno, TcsaNow, saved);
            }
        }

        [LibraryImport("libc", EntryPoint = "tcgetattr")]
        private static partial int TcGetAttr(int fd, [Out] byte[] termios);

        [LibraryImport("libc", EntryPoint = "tcsetattr")]
        private static partial int TcSetAttr(int fd, int optionalActions, [In] byte[] termios);

        [LibraryImport("libc", EntryPoint = "cfmakeraw")]
        private static partial void CfMakeRaw([In, Out] byte[] termios);
    }

    private sealed partial class WindowsRawMode : IDisposable
    {
        private const int StdInputHandle = -10;
        private const int StdOutputHandle = -11;
        private const uint EnableProcessedInput = 0x0001;
        private const uint EnableLineInput = 0x0002;
        private const uint EnableEchoInput = 0x0004;
        private const uint EnableVirtualTerminalInput = 0x0200;
        private const uint EnableVirtualTerminalProcessing = 0x0004;

        private readonly nint input;
        private readonly nint output;
        private readonly uint inputMode;
        private readonly uint outputMode;
        private int restored;

        private WindowsRawMode(nint input, uint inputMode, nint output, uint outputMode)
        {
            this.input = input;
            this.inputMode = inputMode;
            this.output = output;
            this.outputMode = outputMode;
        }

        public static IDisposable Enter()
        {
            var input = GetStdHandle(StdInputHandle);
            var output = GetStdHandle(StdOutputHandle);
            if (!GetConsoleMode(input, out var inputMode) || !GetConsoleMode(output, out var outputMode))
            {
                throw new CliException("Could not read the console's mode.");
            }

            var rawInput = (inputMode & ~(EnableProcessedInput | EnableLineInput | EnableEchoInput)) | EnableVirtualTerminalInput;
            if (!SetConsoleMode(input, rawInput) || !SetConsoleMode(output, outputMode | EnableVirtualTerminalProcessing))
            {
                throw new CliException("Could not switch the console to raw mode.");
            }

            return new WindowsRawMode(input, inputMode, output, outputMode);
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref restored, 1) == 0)
            {
                SetConsoleMode(input, inputMode);
                SetConsoleMode(output, outputMode);
            }
        }

        [LibraryImport("kernel32.dll")]
        private static partial nint GetStdHandle(int handle);

        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetConsoleMode(nint handle, out uint mode);

        [LibraryImport("kernel32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetConsoleMode(nint handle, uint mode);
    }
}

using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;

namespace ContainerForest.Cli.Terminals;

/// <summary>
/// One exec or attach session over the aggregator's WebSocket (ADR-0022; frames in the aggregator's TerminalEndpoints):
/// copies standard input up and the process's output down until the process exits or the server ends the session.
/// </summary>
/// <param name="attach">
/// Attach: Ctrl-P Ctrl-Q in the input detaches (as in docker attach), and the end of input never closes the main
/// process's stdin.
/// </param>
/// <param name="onStarted">Called with whether the process has a TTY, once the server says (before any output).</param>
internal sealed class ExecSession(
    WebSocket socket, Stream? input, Stream output, Stream error, TimeProvider time, bool attach = false, Action<bool>? onStarted = null)
{
    /// <summary>Ctrl-P, then Ctrl-Q: detach.</summary>
    public const byte DetachFirst = 0x10;
    public const byte DetachSecond = 0x11;

    /// <summary>Asked for so that a refusal comes on the socket with its detail, not as a bare failed upgrade.</summary>
    public const string Subprotocol = "cf-terminal";

    public const byte InputFrame = 0;
    public const byte ResizeFrame = 1;
    public const byte EndOfInputFrame = 2;
    public const byte StdoutFrame = 0;
    public const byte StderrFrame = 1;
    public const byte ExitFrame = 3;
    public const byte ErrorFrame = 4;
    public const byte StartedFrame = 5;
    public const byte IdleWarningFrame = 6;

    private const int RefusalCloseBase = 4000;
    private const int MaxSize = 1000;
    private const int ReadSize = 16 * 1024;

    /// <summary>How often the terminal's size is checked; a resize sends the new one.</summary>
    private static readonly TimeSpan ResizeCheck = TimeSpan.FromMilliseconds(250);

    private readonly SemaphoreSlim sendLock = new(1, 1);
    private volatile bool detached;

    /// <summary>The user detached with Ctrl-P Ctrl-Q; the process keeps running.</summary>
    public bool Detached => detached;

    /// <param name="size">The terminal's size, read for -t; null without a terminal.</param>
    /// <returns>The process's exit code, as docker exec returns it.</returns>
    /// <exception cref="CliException">The aggregator refused the terminal, or the session ended without the process exiting.</exception>
    public async Task<int> RunAsync(Func<(int Cols, int Rows)?>? size, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var pumpInput = input is null ? null : PumpInputAsync(input, stop.Token);
        var pumpSize = size is null ? null : FollowSizeAsync(size, stop.Token);
        try
        {
            return await PumpOutputAsync(cancellationToken);
        }
        finally
        {
            await stop.CancelAsync();

            // Reading the console can't be cancelled: the read stays pending until the process exits.
            _ = pumpInput;
            if (pumpSize is not null)
            {
                await Quietly(pumpSize);
            }
        }
    }

    public static byte[] Resize(int cols, int rows)
    {
        var frame = new byte[5];
        frame[0] = ResizeFrame;
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(1), (ushort)Math.Clamp(cols, 1, MaxSize));
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(3), (ushort)Math.Clamp(rows, 1, MaxSize));
        return frame;
    }

    private async Task<int> PumpOutputAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[128 * 1024];
        int? exitCode = null;
        var exited = false;
        string? message = null;
        while (true)
        {
            var length = 0;
            ValueWebSocketReceiveResult received;
            do
            {
                if (length == buffer.Length)
                {
                    Array.Resize(ref buffer, buffer.Length * 2);
                }

                try
                {
                    received = await socket.ReceiveAsync(buffer.AsMemory(length), cancellationToken);
                }
                catch (Exception ex) when (detached && ex is IOException or WebSocketException or ObjectDisposedException)
                {
                    // Detached: the server may drop the connection before its close reaches us.
                    return ExitCodes.Ok;
                }

                length += received.Count;
            }
            while (!received.EndOfMessage && received.MessageType != WebSocketMessageType.Close);

            if (received.MessageType == WebSocketMessageType.Close)
            {
                break;
            }

            if (length == 0 || received.MessageType != WebSocketMessageType.Binary)
            {
                continue;
            }

            var payload = buffer.AsMemory(1, length - 1);
            switch (buffer[0])
            {
                case StdoutFrame:
                    await output.WriteAsync(payload, cancellationToken);
                    await output.FlushAsync(cancellationToken);
                    break;
                case StderrFrame:
                    await error.WriteAsync(payload, cancellationToken);
                    await error.FlushAsync(cancellationToken);
                    break;
                case ExitFrame:
                    exited = true;
                    exitCode = payload.Length == 4 ? BinaryPrimitives.ReadInt32BigEndian(payload.Span) : null;
                    break;
                case ErrorFrame:
                    message = Encoding.UTF8.GetString(payload.Span);
                    break;
                case StartedFrame:
                    onStarted?.Invoke(payload.Length > 0 && payload.Span[0] == 1);
                    break;
                case IdleWarningFrame when payload.Length == 4:
                    // \r\n: the terminal may be in raw mode.
                    var seconds = BinaryPrimitives.ReadUInt32BigEndian(payload.Span);
                    var notice = $"\r\nforest: no input or output for a while; the terminal closes in {seconds} s unless something happens.\r\n";
                    await error.WriteAsync(Encoding.UTF8.GetBytes(notice), cancellationToken);
                    await error.FlushAsync(cancellationToken);
                    break;
            }
        }

        if (socket.State == WebSocketState.CloseReceived)
        {
            using var closing = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await Quietly(socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, closing.Token));
        }

        if ((int?)socket.CloseStatus is { } code && code - RefusalCloseBase is var status and >= 400 and <= 599)
        {
            throw new CliException(
                message ?? $"The aggregator refused the terminal ({status}).",
                status switch
                {
                    401 => ExitCodes.Unauthenticated,
                    403 or 404 => ExitCodes.Denied,
                    _ => ExitCodes.Failed,
                });
        }

        if (detached)
        {
            return ExitCodes.Ok;
        }

        if (exited)
        {
            // Docker could not tell the code: the process ended all the same.
            return exitCode ?? ExitCodes.Failed;
        }

        throw new CliException(message ?? "The terminal's connection was lost.");
    }

    private async Task PumpInputAsync(Stream stream, CancellationToken cancellationToken)
    {
        try
        {
            var buffer = new byte[ReadSize + 1];
            buffer[0] = InputFrame;
            var keys = new DetachKeys();
            int read;
            while ((read = await stream.ReadAsync(buffer.AsMemory(1, ReadSize), cancellationToken)) > 0)
            {
                var detach = false;
                if (!attach)
                {
                    await SendAsync(buffer.AsMemory(0, read + 1), cancellationToken);
                }
                else if (keys.Filter(buffer.AsSpan(1, read), out detach) is { Length: > 0 } passed)
                {
                    await SendAsync((byte[])[InputFrame, .. passed], cancellationToken);
                }

                if (detach)
                {
                    detached = true;
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "detached", cancellationToken);
                    return;
                }
            }

            if (!attach)
            {
                await SendAsync(new[] { EndOfInputFrame }, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException or IOException or ObjectDisposedException)
        {
            // The session ended first.
        }
    }

    /// <summary>
    /// Finds Ctrl-P Ctrl-Q in the input. A Ctrl-P is held back until the next byte: followed by Ctrl-Q it detaches,
    /// followed by anything else both go through, as docker attach does.
    /// </summary>
    internal sealed class DetachKeys
    {
        private bool pending;

        /// <returns>What goes to the process; nothing after the detach keys.</returns>
        public byte[] Filter(ReadOnlySpan<byte> data, out bool detach)
        {
            detach = false;
            var result = new List<byte>(data.Length + 1);
            foreach (var b in data)
            {
                if (pending)
                {
                    pending = false;
                    if (b == DetachSecond)
                    {
                        detach = true;
                        break;
                    }

                    result.Add(DetachFirst);
                }

                if (b == DetachFirst)
                {
                    pending = true;
                }
                else
                {
                    result.Add(b);
                }
            }

            return [.. result];
        }
    }

    private async Task FollowSizeAsync(Func<(int Cols, int Rows)?> size, CancellationToken cancellationToken)
    {
        var last = size();
        while (!cancellationToken.IsCancellationRequested)
        {
            await Task.Delay(ResizeCheck, time, cancellationToken);
            var current = size();
            if (current is { } now && current != last)
            {
                last = current;
                await SendAsync(Resize(now.Cols, now.Rows), cancellationToken);
            }
        }
    }

    private async Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
    {
        await sendLock.WaitAsync(cancellationToken);
        try
        {
            await socket.SendAsync(frame, WebSocketMessageType.Binary, endOfMessage: true, cancellationToken);
        }
        finally
        {
            sendLock.Release();
        }
    }

    private static async Task Quietly(Task task)
    {
        try
        {
            await task;
        }
        catch
        {
            // Only the outcome of the output matters.
        }
    }
}

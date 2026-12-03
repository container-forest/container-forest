using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;
using ContainerForest.Aggregator.Api.Contracts;
using ContainerForest.Aggregator.Api.ErrorHandling;
using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Containers;
using ContainerForest.Aggregator.Domain.Common;

namespace ContainerForest.Aggregator.Api.Endpoints;

// Terminals in containers (ADR-0022), a WebSocket each, so they are not in the OpenAPI document:
//
//   GET /api/environments/{id}/containers/{container}/exec?command=sh&command=-l&tty=true&stdin=true&user=&workdir=&cols=&rows=
//   GET /api/environments/{id}/containers/{container}/attach?input=true|false&cols=&rows=
//
// Attach joins the container's main process; detaching (closing the socket) leaves it running. Without input the
// server ignores every client frame, so a watcher can neither type nor resize.
// Every check (role, token right, system container, state, limits) happens before the upgrade, so a refusal is an
// ordinary problem response. A browser cannot read the status of a refused upgrade, so a client that asks for the
// subprotocol "cf-terminal" gets the refusal on the socket instead: an error frame with the detail, then the close
// code 4000 + the HTTP status (4403, 4409, 4501, ...). Frames are binary: one type byte, then the payload.
//   client -> server: 0 input (bytes), 1 resize (cols, rows: big-endian uint16 each), 2 end of input, 3 keep alive (resets
//                     the idle timer without reaching the process; also from a watcher without input)
//   server -> client: 0 stdout, 1 stderr, 3 exit (big-endian int32; absent when Docker could not tell), 4 error (UTF-8 text),
//                     5 started, sent first (one byte: 1 when the process has a TTY; without one its line ends are a
//                     bare \n, which a terminal emulator must turn into \r\n itself),
//                     6 idle warning (big-endian uint32: seconds until the idle close; any input, output or keep alive
//                     cancels it)
// A text frame or a frame over 64 KB closes the socket. The server closes it when the process exits, after
// Terminals:IdleTimeout without input or output (warning Terminals:IdleWarning before), after Terminals:MaxLength, when
// an administrator closes it (DELETE /api/terminals/{id}), and when the agent goes away.
internal static class TerminalEndpoints
{
    public const int MaxFrameBytes = 64 * 1024;

    /// <summary>How long the end of a session waits for a send to finish and for the client to answer the close.</summary>
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(5);

    /// <summary>The subprotocol of a client that wants refusals on the socket (the panel).</summary>
    public const string Subprotocol = "cf-terminal";

    /// <summary>Added to the HTTP status of a refusal to make the close code.</summary>
    public const int RefusalCloseBase = 4000;

    public const byte InputFrame = 0;
    public const byte ResizeFrame = 1;
    public const byte EndOfInputFrame = 2;
    public const byte KeepAliveFrame = 3;
    public const byte StdoutFrame = 0;
    public const byte StderrFrame = 1;
    public const byte ExitFrame = 3;
    public const byte ErrorFrame = 4;
    public const byte StartedFrame = 5;
    public const byte IdleWarningFrame = 6;

    public static IEndpointRouteBuilder MapTerminalEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/environments/{id:guid}/containers/{containerId}/exec", ExecAsync)
            .WithName("ExecInContainer")
            .ExcludeFromDescription();
        app.MapGet("/api/environments/{id:guid}/containers/{containerId}/attach", AttachAsync)
            .WithName("AttachToContainer")
            .ExcludeFromDescription();

        var open = app.MapGroup("/api/terminals")
            .WithTags("Containers")
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden);
        open.MapGet("/", async (TerminalService terminals, CancellationToken ct) =>
                (await terminals.ListOpenAsync(ct)).Select(ToResponse).ToList())
            .WithName("ListOpenTerminals")
            .WithSummary("The terminals open on the aggregator; administrators only.");
        open.MapDelete("/{terminalId:guid}", async (Guid terminalId, TerminalService terminals, CancellationToken ct) =>
            {
                await terminals.CloseAsync(terminalId, ct);
                return TypedResults.NoContent();
            })
            .WithName("CloseTerminal")
            .WithSummary("Closes someone's terminal: an exec is hung up, an attach detaches; administrators only.")
            .ProducesProblem(StatusCodes.Status404NotFound);
        return app;
    }

    private static OpenTerminalResponse ToResponse(OpenTerminal t) =>
        new(
            t.Id,
            t.UserId.Value,
            t.UserName,
            t.EnvironmentId.Value,
            t.EnvironmentName,
            t.ContainerName,
            t.Kind == TerminalKind.Exec ? "exec" : "attach",
            t.Input,
            t.Details,
            t.StartedAt);

    private static Task ExecAsync(
        Guid id, string containerId, HttpContext http, TerminalService terminals, TerminalOptions options, TimeProvider time, ILoggerFactory loggers) =>
        RunAsync(http, input: true, options, time, loggers, () =>
        {
            var query = http.Request.Query;
            var request = new ExecRequest(
                [.. query["command"].Where(a => a is not null).Select(a => a!)],
                Flag(query["tty"], true),
                Flag(query["stdin"], true),
                query["user"].FirstOrDefault(),
                query["workdir"].FirstOrDefault(),
                Number(query["cols"]),
                Number(query["rows"]));
            return terminals.OpenExecAsync(EnvironmentId.From(id), containerId, request, http.RequestAborted);
        });

    private static Task AttachAsync(
        Guid id, string containerId, HttpContext http, TerminalService terminals, TerminalOptions options, TimeProvider time, ILoggerFactory loggers)
    {
        var query = http.Request.Query;
        var input = query["input"].Count == 0 || bool.TryParse(query["input"][0], out var parsed) && parsed;
        return RunAsync(http, input, options, time, loggers, () =>
        {
            if (query["input"] is [{ } value] && !bool.TryParse(value, out _))
            {
                throw new DomainValidationException("input is true or false.");
            }

            var request = new AttachRequest(input, Number(query["cols"]), Number(query["rows"]));
            return terminals.OpenAttachAsync(EnvironmentId.From(id), containerId, request, http.RequestAborted);
        });
    }

    /// <param name="input">Whether the client's input, resize and end-of-input frames go to the session.</param>
    private static async Task RunAsync(
        HttpContext http, bool input, TerminalOptions options, TimeProvider time, ILoggerFactory loggers, Func<Task<ContainerTerminal>> open)
    {
        // A browser sends the session cookie with a WebSocket from any site: only the panel's own origin may open one.
        if (http.Request.Headers.Origin is [{ } origin] && !IsOwnOrigin(origin, http.Request))
        {
            throw new AccessDeniedException("A terminal can only be opened from the panel's own site.");
        }

        if (!http.WebSockets.IsWebSocketRequest)
        {
            throw new DomainValidationException("A terminal is opened with a WebSocket request.");
        }

        var subprotocol = http.WebSockets.WebSocketRequestedProtocols.Contains(Subprotocol) ? Subprotocol : null;
        ContainerTerminal terminal;
        try
        {
            terminal = await open();
        }
        catch (Exception ex) when (subprotocol is not null && ProblemDetailsExceptionHandler.Classify(ex) is ({ } status and > 0, _))
        {
            await RefuseAsync(http, status, ex.Message);
            return;
        }

        var (exitCode, reason) = (default(int?), "connection lost");
        try
        {
            using var socket = await http.WebSockets.AcceptWebSocketAsync(subprotocol);
            (exitCode, reason) = await new TerminalPump(socket, terminal.Session, input, options, time).RunAsync(http.RequestAborted, terminal.CloseRequested);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            loggers.CreateLogger(typeof(TerminalEndpoints)).LogDebug("Terminal in {Container} lost its connection: {Reason}", terminal.ContainerName, ex.Message);
        }
        finally
        {
            await terminal.EndAsync(exitCode, reason);
        }
    }

    /// <summary>Accepts the socket only to say why the terminal is refused, then closes it.</summary>
    private static async Task RefuseAsync(HttpContext http, int status, string detail)
    {
        try
        {
            using var socket = await http.WebSockets.AcceptWebSocketAsync(Subprotocol);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var text = Encoding.UTF8.GetBytes(detail);
            await socket.SendAsync((byte[])[ErrorFrame, .. text], WebSocketMessageType.Binary, endOfMessage: true, timeout.Token);
            await socket.CloseAsync((WebSocketCloseStatus)(RefusalCloseBase + status), null, timeout.Token);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
        {
            // The client is gone already.
        }
    }

    private static bool IsOwnOrigin(string origin, HttpRequest request) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var uri)
        && string.Equals(uri.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase)
        && string.Equals(uri.IsDefaultPort ? uri.Host : $"{uri.Host}:{uri.Port}", request.Host.Value, StringComparison.OrdinalIgnoreCase);

    private static bool Flag(Microsoft.Extensions.Primitives.StringValues value, bool fallback) =>
        value.Count == 0 ? fallback
        : bool.TryParse(value[0], out var parsed) ? parsed
        : throw new DomainValidationException("tty and stdin are true or false.");

    private static int Number(Microsoft.Extensions.Primitives.StringValues value) =>
        value.Count == 0 ? 0
        : int.TryParse(value[0], out var parsed) ? parsed
        : throw new DomainValidationException("cols and rows are whole numbers.");

    /// <summary>Copies frames between a WebSocket and a terminal session until one of them ends.</summary>
    private sealed class TerminalPump(WebSocket socket, ITerminalSession session, bool input, TerminalOptions options, TimeProvider time)
    {
        private readonly SemaphoreSlim sendLock = new(1, 1);
        private readonly CancellationTokenSource idle = new(options.IdleTimeout, time);
        private readonly TimeSpan warnAfter = options.IdleTimeout - options.IdleWarningBefore;
        private ITimer? warning;
        private CancellationToken stopping;
        private CancellationToken socketToken;

        /// <param name="closeRequested">Cancelled when an administrator closes the session.</param>
        public async Task<(int? ExitCode, string Reason)> RunAsync(CancellationToken requestAborted, CancellationToken closeRequested)
        {
            // Cancelling a pending send or receive aborts a WebSocket on Kestrel, and then the client never learns why the
            // session ended. So socket calls only stop when the request is gone; ending the session is a close handshake.
            socketToken = requestAborted;
            using var lifetime = new CancellationTokenSource(options.MaxLength, time);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(requestAborted, lifetime.Token, idle.Token, closeRequested);
            stopping = stop.Token;
            await SendAsync(StartedFrame, new[] { session.Tty ? (byte)1 : (byte)0 }, stop.Token);
            using var warningTimer = warning = time.CreateTimer(_ => _ = WarnAsync(), null, warnAfter, Timeout.InfiniteTimeSpan);
            var output = PumpOutputAsync(stop.Token);
            var input = PumpInputAsync(stop.Token);
            await Task.WhenAny(output, input);
            await stop.CancelAsync();

            // A send blocked on a client that doesn't read can only end by aborting the socket.
            if (!await FinishesAsync(output))
            {
                socket.Abort();
            }

            var (exited, exitCode) = await Quietly(output);
            var closedByClient = input.IsCompletedSuccessfully && input.Result;
            var reason = exited ? "exited"
                : idle.IsCancellationRequested ? "idle"
                : lifetime.IsCancellationRequested ? "too long"
                : closeRequested.IsCancellationRequested ? "closed by an administrator"
                : closedByClient || requestAborted.IsCancellationRequested ? "closed by the user"
                : "ended by the agent";

            var message = reason switch
            {
                "idle" => $"The terminal was closed after {options.IdleTimeout.TotalMinutes:0} minutes without input or output.",
                "too long" => $"The terminal was closed after {options.MaxLength.TotalHours:0.#} hours.",
                "closed by an administrator" => "An administrator closed the terminal.",
                "ended by the agent" => "The agent ended the session: it may have disconnected.",
                _ => null,
            };
            using var closing = new CancellationTokenSource(CloseTimeout);
            try
            {
                if (socket.State == WebSocketState.Open && message is not null)
                {
                    await SendAsync(ErrorFrame, Encoding.UTF8.GetBytes(message), closing.Token);
                }

                if (socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, reason, closing.Token);
                }
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException)
            {
                // The client is gone already.
            }

            // The input pump reads the client's answer to the close; a client that never answers is cut off.
            if (!await FinishesAsync(input))
            {
                socket.Abort();
            }

            await Quietly(input);
            idle.Dispose();
            return (exitCode, reason);
        }

        private async Task<bool> FinishesAsync(Task task)
        {
            using var timeout = new CancellationTokenSource(CloseTimeout, time);
            try
            {
                await task.WaitAsync(timeout.Token);
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                return false;
            }
            catch
            {
                // Its result is read later.
            }

            return true;
        }

        /// <returns>Whether the process exited, and its exit code.</returns>
        private async Task<(bool Exited, int? ExitCode)> PumpOutputAsync(CancellationToken cancellationToken)
        {
            await foreach (var terminalEvent in session.ReadAllAsync(cancellationToken))
            {
                Touch();
                switch (terminalEvent)
                {
                    case TerminalOutputEvent output:
                        await SendAsync(output.IsStderr ? StderrFrame : StdoutFrame, output.Data, cancellationToken);
                        break;
                    case TerminalExitEvent exit:
                        var code = new byte[exit.ExitCode is null ? 0 : 4];
                        if (exit.ExitCode is { } value)
                        {
                            BinaryPrimitives.WriteInt32BigEndian(code, value);
                        }

                        await SendAsync(ExitFrame, code, cancellationToken);
                        return (true, exit.ExitCode);
                }
            }

            return (false, null);
        }

        /// <returns>True when the client closed the socket.</returns>
        private async Task<bool> PumpInputAsync(CancellationToken cancellationToken)
        {
            var buffer = new byte[MaxFrameBytes + 1];
            while (true)
            {
                var length = 0;
                ValueWebSocketReceiveResult received;
                do
                {
                    received = await socket.ReceiveAsync(buffer.AsMemory(length), socketToken);
                    length += received.Count;
                    if (received.MessageType == WebSocketMessageType.Close)
                    {
                        return true;
                    }

                    if (length > MaxFrameBytes)
                    {
                        await socket.CloseOutputAsync(WebSocketCloseStatus.MessageTooBig, "frame too big", socketToken);
                        return true;
                    }
                }
                while (!received.EndOfMessage);

                if (received.MessageType == WebSocketMessageType.Text)
                {
                    await socket.CloseOutputAsync(WebSocketCloseStatus.InvalidMessageType, "binary frames only", socketToken);
                    return true;
                }

                // Once the session is ending, frames are only read until the client answers the close.
                if (length == 0 || cancellationToken.IsCancellationRequested)
                {
                    continue;
                }

                if (buffer[0] == KeepAliveFrame)
                {
                    Touch();
                    continue;
                }

                if (!input)
                {
                    continue;
                }

                Touch();
                var payload = buffer.AsMemory(1, length - 1);
                switch (buffer[0])
                {
                    case InputFrame when payload.Length > 0:
                        await session.SendInputAsync(payload.ToArray(), cancellationToken);
                        break;
                    case ResizeFrame when payload.Length == 4:
                        var cols = BinaryPrimitives.ReadUInt16BigEndian(payload.Span);
                        var rows = BinaryPrimitives.ReadUInt16BigEndian(payload.Span[2..]);
                        if (cols is > 0 and <= TerminalService.MaxSize && rows is > 0 and <= TerminalService.MaxSize)
                        {
                            await session.ResizeAsync(cols, rows, cancellationToken);
                        }

                        break;
                    case EndOfInputFrame:
                        await session.CloseInputAsync(cancellationToken);
                        break;
                }
            }
        }

        /// <summary>Input, output or a keep alive: restarts the idle timer and its warning.</summary>
        private void Touch()
        {
            idle.CancelAfter(options.IdleTimeout);
            warning?.Change(warnAfter, Timeout.InfiniteTimeSpan);
        }

        private async Task WarnAsync()
        {
            try
            {
                var seconds = new byte[4];
                BinaryPrimitives.WriteUInt32BigEndian(seconds, (uint)Math.Ceiling(options.IdleWarningBefore.TotalSeconds));
                await SendAsync(IdleWarningFrame, seconds, stopping);
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or ObjectDisposedException)
            {
                // The session is ending anyway.
            }
        }

        private async Task SendAsync(byte type, ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
        {
            var frame = new byte[data.Length + 1];
            frame[0] = type;
            data.CopyTo(frame.AsMemory(1));
            await sendLock.WaitAsync(cancellationToken);
            try
            {
                await socket.SendAsync(frame, WebSocketMessageType.Binary, endOfMessage: true, socketToken);
            }
            finally
            {
                sendLock.Release();
            }
        }

        private static async Task<T> Quietly<T>(Task<T> task)
        {
            try
            {
                return await task;
            }
            catch
            {
                return default!;
            }
        }
    }
}

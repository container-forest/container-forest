using ContainerForest.Agent.Docker;
using ContainerForest.Contracts.Agent;
using Google.Protobuf;

namespace ContainerForest.Agent.Terminals;

/// <summary>
/// Copies one exec's bytes between Docker and its Terminal call (ADR-0022) until the process ends its output, the
/// aggregator ends the call, or the Connect session ends. The content never reaches the agent's log.
/// </summary>
public sealed class TerminalSession(
    IDockerGateway docker,
    ITerminalCall call,
    ITerminalStream stream,
    string execId,
    bool tty,
    bool stdin,
    TimeProvider time,
    ILogger logger)
{
    /// <summary>Output is read and sent in pieces up to this size; gRPC flow control slows the read for a slow reader.</summary>
    public const int ChunkSize = 32 * 1024;

    /// <summary>How long the agent asks Docker for the exit code after the output ended.</summary>
    public static readonly TimeSpan ExitCodeWait = TimeSpan.FromSeconds(2);

    public async Task RunAsync(CancellationToken sessionToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        var input = PumpInputAsync(stop);
        try
        {
            await PumpOutputAsync(stop.Token);
            var exitCode = await WaitForExitCodeAsync(stop.Token);
            await call.SendAsync(
                new TerminalUp { Exit = new TerminalExit { HasExitCode = exitCode is not null, ExitCode = exitCode ?? 0 } },
                stop.Token);
            await call.CompleteAsync();
            logger.LogInformation("Exec {ExecId} ended with code {ExitCode}", execId, exitCode?.ToString() ?? "unknown");
        }
        catch (Exception ex) when (stop.IsCancellationRequested || ex is OperationCanceledException)
        {
            // The aggregator or the session ended it; hanging up below ends a shell with a TTY.
            logger.LogInformation("Exec {ExecId} closed by the aggregator", execId);
        }
        catch (Exception ex)
        {
            logger.LogWarning("Exec {ExecId} failed: {Reason}", execId, ex.Message);
        }
        finally
        {
            await stop.CancelAsync();
            stream.Dispose();
            await input;
            call.Dispose();
        }
    }

    private async Task PumpOutputAsync(CancellationToken cancellationToken)
    {
        var buffer = new byte[ChunkSize];
        while (await stream.ReadAsync(buffer, cancellationToken) is { } chunk)
        {
            if (chunk.Count == 0)
            {
                continue;
            }

            await call.SendAsync(
                new TerminalUp
                {
                    Output = new TerminalOutput
                    {
                        Stream = chunk.IsStderr ? TerminalStream.Stderr : TerminalStream.Stdout,
                        Data = ByteString.CopyFrom(buffer, 0, chunk.Count),
                    },
                },
                cancellationToken);
        }
    }

    /// <summary>Until the aggregator ends the call; then the whole session stops.</summary>
    private async Task PumpInputAsync(CancellationTokenSource stop)
    {
        try
        {
            await foreach (var message in call.ReadAllAsync(stop.Token))
            {
                switch (message.BodyCase)
                {
                    case TerminalDown.BodyOneofCase.Input when stdin:
                        await stream.WriteAsync(message.Input.Data.Memory, stop.Token);
                        break;
                    case TerminalDown.BodyOneofCase.Resize when tty && message.Resize is { Cols: > 0, Rows: > 0 } size:
                        await docker.ResizeExecAsync(execId, (int)size.Cols, (int)size.Rows, stop.Token);
                        break;
                    case TerminalDown.BodyOneofCase.Close when stdin:
                        stream.CloseInput();
                        break;
                }
            }
        }
        catch (Exception ex) when (!stop.IsCancellationRequested && ex is not OperationCanceledException)
        {
            logger.LogDebug("Input of exec {ExecId} ended: {Reason}", execId, ex.Message);
        }
        catch (Exception)
        {
            // The session is ending anyway.
        }
        finally
        {
            await stop.CancelAsync();
        }
    }

    // The output ends a moment before Docker records the exit code.
    private async Task<int?> WaitForExitCodeAsync(CancellationToken cancellationToken)
    {
        var start = time.GetTimestamp();
        while (true)
        {
            try
            {
                if (await docker.GetExecExitCodeAsync(execId, cancellationToken) is { } code)
                {
                    return code;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return null;
            }

            if (time.GetElapsedTime(start) >= ExitCodeWait)
            {
                return null;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), time, cancellationToken);
        }
    }
}

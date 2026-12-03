using System.Threading.Channels;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Contracts.Agent;
using Google.Protobuf;
using Grpc.Core;

namespace ContainerForest.Aggregator.Infrastructure.Agents;

/// <summary>
/// One Terminal call of an agent (ADR-0022), seen as a session. The gRPC handler runs <see cref="RunAsync"/> for as
/// long as the call lives; disposing the session ends it, which ends the call and so the session on the agent.
/// </summary>
public sealed class AgentTerminal : ITerminalSession
{
    /// <summary>Output messages waiting for the reader; a full buffer slows the agent through gRPC flow control.</summary>
    public const int Capacity = 64;

    public bool Tty { get; set; }

    private readonly IAsyncStreamReader<TerminalUp> fromAgent;
    private readonly IAsyncStreamWriter<TerminalDown> toAgent;
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly CancellationTokenSource stop = new();
    private readonly TaskCompletionSource ran = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Channel<TerminalEvent> events = Channel.CreateBounded<TerminalEvent>(
        new BoundedChannelOptions(Capacity) { SingleReader = true, SingleWriter = true });

    public AgentTerminal(IAsyncStreamReader<TerminalUp> fromAgent, IAsyncStreamWriter<TerminalDown> toAgent)
    {
        this.fromAgent = fromAgent;
        this.toAgent = toAgent;
    }

    /// <summary>Copies what the agent sends until it ends the call, the call breaks, or the session is disposed.</summary>
    public async Task RunAsync(CancellationToken callAborted)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(callAborted, stop.Token);
        try
        {
            while (await fromAgent.MoveNext(linked.Token))
            {
                var message = fromAgent.Current;
                TerminalEvent? terminalEvent = message.BodyCase switch
                {
                    TerminalUp.BodyOneofCase.Output => new TerminalOutputEvent(
                        message.Output.Stream == TerminalStream.Stderr, message.Output.Data.Memory),
                    TerminalUp.BodyOneofCase.Exit => new TerminalExitEvent(message.Exit.HasExitCode ? message.Exit.ExitCode : null),
                    _ => null,
                };
                if (terminalEvent is not null)
                {
                    await events.Writer.WriteAsync(terminalEvent, linked.Token);
                }
            }

            events.Writer.TryComplete();
        }
        catch (Exception) when (linked.IsCancellationRequested)
        {
            events.Writer.TryComplete();
        }
        catch (Exception ex)
        {
            // A broken call: the reader sees the end without an exit, as when the agent goes away.
            events.Writer.TryComplete();
            ran.TrySetException(ex);
            return;
        }
        finally
        {
            ran.TrySetResult();
        }
    }

    public IAsyncEnumerable<TerminalEvent> ReadAllAsync(CancellationToken cancellationToken) =>
        events.Reader.ReadAllAsync(cancellationToken);

    public Task SendInputAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) =>
        WriteAsync(new TerminalDown { Input = new TerminalInput { Data = ByteString.CopyFrom(data.Span) } }, cancellationToken);

    public Task ResizeAsync(int cols, int rows, CancellationToken cancellationToken) =>
        WriteAsync(new TerminalDown { Resize = new TerminalResize { Cols = (uint)cols, Rows = (uint)rows } }, cancellationToken);

    public Task CloseInputAsync(CancellationToken cancellationToken) =>
        WriteAsync(new TerminalDown { Close = new TerminalClose() }, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        await stop.CancelAsync();
        try
        {
            await ran.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        catch
        {
            // The call is ending whatever its outcome.
        }
    }

    // gRPC forbids concurrent writes to one stream.
    private async Task WriteAsync(TerminalDown message, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stop.Token);
        await writeLock.WaitAsync(linked.Token);
        try
        {
            await toAgent.WriteAsync(message, linked.Token);
        }
        finally
        {
            writeLock.Release();
        }
    }
}

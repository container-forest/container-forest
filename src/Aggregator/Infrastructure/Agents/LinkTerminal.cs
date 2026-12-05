using System.Threading.Channels;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Contracts.Agent;
using Google.Protobuf;
using Microsoft.Extensions.Logging;

namespace ContainerForest.Aggregator.Infrastructure.Agents;

/// <summary>
/// A terminal session (ADR-0022) whose messages travel on the agent's link (ADR-0023) instead of on a Terminal call.
/// The Connect read loop hands it what the agent sends and must never wait for the browser, so the output is queued
/// up to <see cref="MaxQueuedMessages"/>; a reader that falls further behind loses the session. The agent's output is
/// already slowed by its connections' budgets, so this takes a reader that stopped reading altogether.
/// </summary>
public sealed class LinkTerminal : IAgentTerminal
{
    /// <summary>Output pieces of at most 1 KB each waiting for the browser.</summary>
    public const int MaxQueuedMessages = 4096;

    /// <summary>How long telling the agent that the session is closed may wait for a session with room.</summary>
    public static readonly TimeSpan EndTimeout = TimeSpan.FromSeconds(10);

    private readonly AgentLink link;
    private readonly ILogger logger;
    private readonly SemaphoreSlim writeLock = new(1, 1);
    private readonly CancellationTokenSource stop = new();
    private readonly Channel<TerminalEvent> events = Channel.CreateBounded<TerminalEvent>(
        new BoundedChannelOptions(MaxQueuedMessages) { SingleReader = true, SingleWriter = true });

    private int endedByAgent;
    private int disposed;

    public LinkTerminal(string sessionId, AgentLink link, ILogger logger)
    {
        SessionId = sessionId;
        this.link = link;
        this.logger = logger;
    }

    public string SessionId { get; }

    public bool Tty { get; set; }

    public IAsyncEnumerable<TerminalEvent> ReadAllAsync(CancellationToken cancellationToken) =>
        events.Reader.ReadAllAsync(cancellationToken);

    /// <summary>A message from the agent for this session, from the Connect read loop; never waits.</summary>
    public void Deliver(LinkTerminalUp frame)
    {
        TerminalEvent? terminalEvent = frame.Message?.BodyCase switch
        {
            TerminalUp.BodyOneofCase.Output => new TerminalOutputEvent(
                frame.Message.Output.Stream == TerminalStream.Stderr, frame.Message.Output.Data.Memory),
            TerminalUp.BodyOneofCase.Exit => new TerminalExitEvent(frame.Message.Exit.HasExitCode ? frame.Message.Exit.ExitCode : null),
            _ => null,
        };
        if (terminalEvent is not null && !events.Writer.TryWrite(terminalEvent) && !events.Reader.Completion.IsCompleted)
        {
            logger.LogWarning(
                "Terminal session {SessionId} of environment {EnvironmentId} closed: its reader fell {Max} messages behind",
                SessionId, link.Current?.EnvironmentId, MaxQueuedMessages);
            _ = DisposeAsync().AsTask();
            return;
        }

        if (frame.End)
        {
            Interlocked.Exchange(ref endedByAgent, 1);
            Finish();
        }
    }

    /// <summary>The link was lost: the agent has ended the session too.</summary>
    public void Abort()
    {
        Interlocked.Exchange(ref endedByAgent, 1);
        Finish();
    }

    public Task SendInputAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) =>
        WriteAsync(new TerminalDown { Input = new TerminalInput { Data = ByteString.CopyFrom(data.Span) } }, end: false, cancellationToken);

    public Task ResizeAsync(int cols, int rows, CancellationToken cancellationToken) =>
        WriteAsync(new TerminalDown { Resize = new TerminalResize { Cols = (uint)cols, Rows = (uint)rows } }, end: false, cancellationToken);

    public Task CloseInputAsync(CancellationToken cancellationToken) =>
        WriteAsync(new TerminalDown { Close = new TerminalClose() }, end: false, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        await stop.CancelAsync();
        Finish();
        if (Volatile.Read(ref endedByAgent) != 0)
        {
            return;
        }

        // Ends the session on the agent, as ending the call would.
        using var timeout = new CancellationTokenSource(EndTimeout);
        try
        {
            await WriteFrameAsync(null, end: true, timeout.Token);
        }
        catch (Exception ex)
        {
            logger.LogDebug("Could not tell the agent that terminal session {SessionId} is closed: {Reason}", SessionId, ex.Message);
        }
    }

    private void Finish()
    {
        link.ForgetTerminal(this);
        events.Writer.TryComplete();
    }

    private async Task WriteAsync(TerminalDown message, bool end, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, stop.Token);
        if (Volatile.Read(ref endedByAgent) != 0)
        {
            // Like writing to a call the agent has ended: the session is over.
            throw new OperationCanceledException("The agent ended the terminal session.");
        }

        await WriteFrameAsync(message, end, linked.Token);
    }

    // One writer at a time keeps the order: input, a resize and the end may go over different sessions of the link.
    private async Task WriteFrameAsync(TerminalDown? message, bool end, CancellationToken cancellationToken)
    {
        await writeLock.WaitAsync(cancellationToken);
        try
        {
            var session = link.Current ?? throw new OperationCanceledException("The agent's link has no session.");
            var frame = new LinkTerminalDown { SessionId = SessionId, End = end };
            if (message is not null)
            {
                frame.Message = message;
            }

            await session.WriteAsync(new ControllerMessage { TerminalDown = frame }, cancellationToken);
        }
        finally
        {
            writeLock.Release();
        }
    }
}

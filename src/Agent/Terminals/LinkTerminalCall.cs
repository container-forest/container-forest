using System.Threading.Channels;
using ContainerForest.Agent.Connection;
using ContainerForest.Contracts.Agent;
using Google.Protobuf;

namespace ContainerForest.Agent.Terminals;

/// <summary>
/// A terminal session's messages on the agent's link (ADR-0023) instead of on a Terminal call: a capped connection
/// would freeze under the output, and each session ends within seconds. The messages go out like any other, waiting
/// for a session with room, so a slow network slows the output instead of losing it.
/// </summary>
public sealed class LinkTerminalCall : ITerminalCall
{
    /// <summary>Output goes out in pieces up to this size, so a screenful appears as it comes instead of all at once.</summary>
    public const int MaxOutputPieceBytes = 1024;

    /// <summary>How long ending the agent's side may wait for a session with room.</summary>
    public static readonly TimeSpan EndTimeout = TimeSpan.FromSeconds(30);

    private readonly AgentLink link;
    private readonly Channel<TerminalDown> incoming = Channel.CreateUnbounded<TerminalDown>(new UnboundedChannelOptions { SingleReader = true });
    private int ended;
    private int disposed;

    public LinkTerminalCall(AgentLink link, string sessionId)
    {
        this.link = link;
        SessionId = sessionId;
    }

    public string SessionId { get; }

    public async Task SendAsync(TerminalUp message, CancellationToken cancellationToken)
    {
        if (message.BodyCase != TerminalUp.BodyOneofCase.Output || message.Output.Data.Length <= MaxOutputPieceBytes)
        {
            await WriteAsync(message, end: false, cancellationToken);
            return;
        }

        var data = message.Output.Data.Memory;
        for (var offset = 0; offset < data.Length; offset += MaxOutputPieceBytes)
        {
            var piece = data.Slice(offset, Math.Min(MaxOutputPieceBytes, data.Length - offset));
            await WriteAsync(
                new TerminalUp { Output = new TerminalOutput { Stream = message.Output.Stream, Data = ByteString.CopyFrom(piece.Span) } },
                end: false,
                cancellationToken);
        }
    }

    public async Task CompleteAsync()
    {
        if (Interlocked.Exchange(ref ended, 1) != 0)
        {
            return;
        }

        using var timeout = new CancellationTokenSource(EndTimeout);
        await WriteAsync(null, end: true, timeout.Token);
    }

    public IAsyncEnumerable<TerminalDown> ReadAllAsync(CancellationToken cancellationToken) =>
        incoming.Reader.ReadAllAsync(cancellationToken);

    /// <summary>A message from the aggregator for this session; <paramref name="end"/> ends what it sends.</summary>
    internal void Deliver(TerminalDown? message, bool end)
    {
        if (message is not null)
        {
            incoming.Writer.TryWrite(message);
        }

        if (end)
        {
            // The aggregator closed the session: nothing is owed to it any more.
            Interlocked.Exchange(ref ended, 1);
            incoming.Writer.TryComplete();
        }
    }

    /// <summary>
    /// The link was lost, which ends the session. Not marked as ended: the aggregator may have kept the link, and with it
    /// the user's terminal, so <see cref="Dispose"/> tells it on the next session.
    /// </summary>
    internal void Abort() => incoming.Writer.TryComplete();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        link.ForgetTerminal(this);
        incoming.Writer.TryComplete();

        // A terminal that failed before it said goodbye: tell the aggregator, as ending the call would.
        if (Interlocked.Exchange(ref ended, 1) == 0)
        {
            _ = SendEndAsync(link, SessionId);
        }
    }

    /// <summary>Tells the aggregator that the session is over on this side; never throws.</summary>
    internal static async Task SendEndAsync(AgentLink link, string sessionId)
    {
        try
        {
            using var timeout = new CancellationTokenSource(EndTimeout);
            await link.WriteAsync(
                new AgentMessage { TerminalUp = new LinkTerminalUp { SessionId = sessionId, End = true } }, timeout.Token);
        }
        catch
        {
            // No session for too long: the aggregator has closed the link, and the terminal with it.
        }
    }

    private Task WriteAsync(TerminalUp? message, bool end, CancellationToken cancellationToken)
    {
        var frame = new LinkTerminalUp { SessionId = SessionId, End = end };
        if (message is not null)
        {
            frame.Message = message;
        }

        return link.WriteAsync(new AgentMessage { TerminalUp = frame }, cancellationToken);
    }
}

using System.Threading.Channels;
using ContainerForest.Agent.Connection;
using ContainerForest.Agent.Terminals;
using ContainerForest.Contracts.Agent;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;

namespace ContainerForest.Agent.Tests.Terminals;

/// <summary>Terminal sessions on the agent's link with capped connections (ADR-0023).</summary>
public sealed class LinkTerminalCallTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(5);

    private readonly AgentLink link = new(100_000, CancellationToken.None, NullLogger.Instance);
    private readonly RecordingWriter writer = new();
    private readonly SessionBudget budget;
    private readonly IDisposable attachment;

    public LinkTerminalCallTests()
    {
        budget = link.CreateBudget(new ConnectionMeter());
        attachment = link.Attach(writer, budget);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => attachment.Dispose();

    [Fact]
    public async Task Output_goes_on_the_link_in_small_pieces_tagged_with_the_session()
    {
        var (call, _) = link.OpenTerminal("t1");
        var data = Enumerable.Range(0, 2500).Select(i => (byte)i).ToArray();

        await call.SendAsync(new TerminalUp { Output = new TerminalOutput { Stream = TerminalStream.Stderr, Data = ByteString.CopyFrom(data) } }, Ct);

        var frames = writer.Drain();
        Assert.Equal(3, frames.Count);
        Assert.All(frames, f =>
        {
            Assert.Equal("t1", f.TerminalUp.SessionId);
            Assert.False(f.TerminalUp.End);
            Assert.Equal(TerminalStream.Stderr, f.TerminalUp.Message.Output.Stream);
            Assert.True(f.TerminalUp.Message.Output.Data.Length <= LinkTerminalCall.MaxOutputPieceBytes);
        });
        Assert.Equal(data, frames.SelectMany(f => f.TerminalUp.Message.Output.Data.ToByteArray()));
    }

    [Fact]
    public async Task What_the_aggregator_sends_reaches_its_session_and_its_end_ends_the_input()
    {
        var (call, _) = link.OpenTerminal("t1");
        var (other, _) = link.OpenTerminal("t2");

        link.Receive(Down("t1", new TerminalDown { Input = new TerminalInput { Data = ByteString.CopyFromUtf8("ls\n") } }), budget, NoCommand);
        link.Receive(Down("t1", null, end: true), budget, NoCommand);

        var received = await ReadAllAsync(call);
        Assert.Equal("ls\n", Assert.Single(received).Input.Data.ToStringUtf8());

        // The other session is still open.
        link.Receive(Down("t2", new TerminalDown { Close = new TerminalClose() }), budget, NoCommand);
        await using var reading = other.ReadAllAsync(Ct).GetAsyncEnumerator(Ct);
        Assert.True(await reading.MoveNextAsync().AsTask().WaitAsync(Patience, Ct));
        Assert.Equal(TerminalDown.BodyOneofCase.Close, reading.Current.BodyCase);
    }

    [Fact]
    public async Task A_message_for_a_session_in_fragments_reaches_it_too()
    {
        var (call, _) = link.OpenTerminal("t1");
        var input = new byte[5000];
        var whole = Down("t1", new TerminalDown { Input = new TerminalInput { Data = ByteString.CopyFrom(input) } });

        foreach (var piece in new FragmentSplitter().Split(whole, 2048)!)
        {
            link.Receive(new ControllerMessage { Fragment = piece }, budget, NoCommand);
        }

        link.Receive(Down("t1", null, end: true), budget, NoCommand);
        Assert.Equal(5000, Assert.Single(await ReadAllAsync(call)).Input.Data.Length);
    }

    [Fact]
    public async Task A_lost_link_ends_its_sessions_and_their_token()
    {
        var (call, session) = link.OpenTerminal("t1");

        link.Lost();

        Assert.Empty(await ReadAllAsync(call));
        Assert.True(session.IsCancellationRequested);
    }

    [Fact]
    public async Task A_session_the_lost_link_ended_tells_the_aggregator_on_the_next_session()
    {
        // The aggregator may keep the link for its next session: unless told, it keeps the user's terminal open, and
        // what they type goes nowhere.
        var (call, _) = link.OpenTerminal("t1");
        attachment.Dispose();
        link.Lost();
        call.Dispose();

        var next = new RecordingWriter();
        using var nextAttachment = link.Attach(next, link.CreateBudget(new ConnectionMeter()));

        var end = await next.NextAsync();
        Assert.Equal("t1", end.TerminalUp.SessionId);
        Assert.True(end.TerminalUp.End);
    }

    [Fact]
    public async Task Input_for_a_session_that_is_gone_is_answered_with_its_end()
    {
        link.Receive(Down("gone", new TerminalDown { Input = new TerminalInput { Data = ByteString.CopyFromUtf8("ls\n") } }), budget, NoCommand);
        link.Receive(Down("gone", null, end: true), budget, NoCommand);

        var end = await writer.NextAsync();
        Assert.Equal("gone", end.TerminalUp.SessionId);
        Assert.True(end.TerminalUp.End);
        Assert.Empty(writer.Drain());
    }

    [Fact]
    public async Task A_session_that_ends_says_so_once_and_is_forgotten()
    {
        var (call, _) = link.OpenTerminal("t1");

        await call.CompleteAsync();
        call.Dispose();

        var end = Assert.Single(writer.Drain());
        Assert.True(end.TerminalUp.End);
        Assert.Equal(0, link.OpenTerminals);
    }

    [Fact]
    public async Task A_session_disposed_without_an_end_still_tells_the_aggregator()
    {
        var (call, _) = link.OpenTerminal("t1");

        call.Dispose();

        var end = await writer.NextAsync();
        Assert.Equal("t1", end.TerminalUp.SessionId);
        Assert.True(end.TerminalUp.End);
        Assert.Equal(0, link.OpenTerminals);
    }

    [Fact]
    public void The_connector_opens_terminals_on_the_link_while_it_is_used()
    {
        var connector = new TerminalConnector();
        using (connector.UseLink(link))
        {
            var (call, _) = connector.Open("t1");
            Assert.IsType<LinkTerminalCall>(call);
            call.Dispose();
        }

        Assert.Throws<InvalidOperationException>(() => connector.Open("t2"));
    }

    private static void NoCommand(ControllerMessage command) => Assert.Fail($"{command.BodyCase} is not for a terminal.");

    private static ControllerMessage Down(string sessionId, TerminalDown? message, bool end = false)
    {
        var frame = new LinkTerminalDown { SessionId = sessionId, End = end };
        if (message is not null)
        {
            frame.Message = message;
        }

        return new ControllerMessage { TerminalDown = frame };
    }

    private static async Task<List<TerminalDown>> ReadAllAsync(ITerminalCall call)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(Patience);
        var messages = new List<TerminalDown>();
        await foreach (var message in call.ReadAllAsync(timeout.Token))
        {
            messages.Add(message);
        }

        return messages;
    }

    private sealed class RecordingWriter : IAgentMessageWriter
    {
        private readonly Channel<AgentMessage> written = Channel.CreateUnbounded<AgentMessage>();

        public Task WriteAsync(AgentMessage message, CancellationToken cancellationToken)
        {
            written.Writer.TryWrite(message);
            return Task.CompletedTask;
        }

        public List<AgentMessage> Drain()
        {
            var messages = new List<AgentMessage>();
            while (written.Reader.TryRead(out var message))
            {
                messages.Add(message);
            }

            return messages;
        }

        public async Task<AgentMessage> NextAsync() =>
            await written.Reader.ReadAsync(Ct).AsTask().WaitAsync(Patience, Ct);
    }
}

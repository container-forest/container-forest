using System.Net.WebSockets;
using System.Text;
using ContainerForest.Contracts.Agent;
using Google.Protobuf;

namespace ContainerForest.Aggregator.Api.Tests;

/// <summary>Terminal sessions on the agent's link with capped connections (ADR-0023), from the browser to the agent.</summary>
public class LinkTerminalTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Exec_on_the_link_copies_bytes_both_ways_until_the_process_exits()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync(linkId: "link-1");

        var (socket, open) = await OpenExecAsync(app, agent);
        using (socket)
        {
            await socket.SendAsync(Frame(0, "ls\n"), WebSocketMessageType.Binary, true, Ct);
            await socket.SendAsync(new byte[] { 1, 0, 120, 0, 40 }, WebSocketMessageType.Binary, true, Ct);
            var input = await NextDownAsync(agent);
            Assert.Equal((open.SessionId, "ls\n"), (input.SessionId, input.Message.Input.Data.ToStringUtf8()));
            Assert.Equal((120u, 40u), ((await NextDownAsync(agent)).Message.Resize.Cols, 40u));

            await SendUpAsync(agent, open.SessionId, new TerminalUp { Output = new TerminalOutput { Stream = TerminalStream.Stdout, Data = ByteString.CopyFromUtf8("bin\n") } });
            await SendUpAsync(agent, open.SessionId, new TerminalUp { Exit = new TerminalExit { HasExitCode = true, ExitCode = 2 } }, end: true);

            Assert.Equal(Frame(0, "bin\n"), await ReceiveAsync(socket));
            Assert.Equal(new byte[] { 3, 0, 0, 0, 2 }, await ReceiveAsync(socket));
            Assert.Equal(WebSocketMessageType.Close, (await socket.ReceiveAsync(new byte[16], Ct)).MessageType);
        }
    }

    [Fact]
    public async Task The_session_carries_on_when_the_next_session_of_the_link_takes_over()
    {
        await using var app = new AggregatorApp();
        await using var first = await app.EnrollAndConnectAsync(linkId: "link-1");
        var (socket, open) = await OpenExecAsync(app, first);
        using (socket)
        {
            await using var second = await FakeAgent.ConnectAsync(app.Gateway, first.Enrollment, "boot-1", linkId: "link-1");

            await SendUpAsync(second, open.SessionId, new TerminalUp { Output = new TerminalOutput { Stream = TerminalStream.Stdout, Data = ByteString.CopyFromUtf8("still here\n") } });
            Assert.Equal(Frame(0, "still here\n"), await ReceiveAsync(socket));

            // Input after the handover goes to the newest session.
            await socket.SendAsync(Frame(0, "exit\n"), WebSocketMessageType.Binary, true, Ct);
            Assert.Equal("exit\n", (await NextDownAsync(second)).Message.Input.Data.ToStringUtf8());
        }
    }

    [Fact]
    public async Task Input_a_frozen_session_swallowed_comes_again_on_the_next()
    {
        await using var app = new AggregatorApp();
        await using var first = await app.EnrollAndConnectAsync(
            linkId: "link-1", linkAcks: true, linkReportsLost: true, downstreamBudgetBytes: 4000, linkDownAcks: true);
        var settled = (await first.ReceiveAsync()).LinkAck.Settled;
        Assert.True(settled > 0);
        var (socket, open) = await OpenExecAsync(app, first);
        using (socket)
        {
            await socket.SendAsync(Frame(0, "l"), WebSocketMessageType.Binary, true, Ct);
            await socket.SendAsync(Frame(0, "s"), WebSocketMessageType.Binary, true, Ct);
            var had = await first.ReceiveAsync();
            Assert.Equal("l", had.TerminalDown.Message.Input.Data.ToStringUtf8());

            // The agent never got "s": its next session says where it is.
            await using var second = await FakeAgent.ConnectAsync(
                app.Gateway, first.Enrollment, "boot-1", linkId: "link-1", linkAcks: true, linkReportsLost: true,
                downstreamBudgetBytes: 4000, linkDownAcks: true, linkReceived: had.LinkSeq);
            Assert.Equal(had.LinkSeq, (await second.ReceiveAsync()).LinkAck.Settled);
            var again = await second.ReceiveAsync();

            Assert.Equal(had.LinkSeq + 1, again.LinkSeq);
            Assert.Equal((open.SessionId, "s"), (again.TerminalDown.SessionId, again.TerminalDown.Message.Input.Data.ToStringUtf8()));
        }
    }

    [Fact]
    public async Task A_terminal_the_agent_ended_with_a_broken_session_ends_in_the_browser_too()
    {
        await using var app = new AggregatorApp();
        var first = await app.EnrollAndConnectAsync(linkId: "link-1", linkReportsLost: true, linkAcks: true, downstreamBudgetBytes: 4000);
        await first.ReceiveAsync();
        var (socket, open) = await OpenExecAsync(app, first);
        using (socket)
        {
            // The link outlives the broken session here, while the agent has ended its terminals and says so next.
            await first.DisposeAsync();
            await using var second = await FakeAgent.ConnectAsync(
                app.Gateway, first.Enrollment, "boot-1", linkId: "link-1", linkReportsLost: true, linkAcks: true, downstreamBudgetBytes: 4000);
            await second.SendAsync(new AgentMessage { TerminalUp = new LinkTerminalUp { SessionId = open.SessionId, End = true } });

            var error = await ReceiveAsync(socket);
            Assert.Equal(4, error[0]);
            Assert.Contains("ended the session", Encoding.UTF8.GetString(error.AsSpan(1)));
        }
    }

    [Fact]
    public async Task Closing_the_socket_ends_the_session_on_the_agent()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync(linkId: "link-1");
        var (socket, open) = await OpenExecAsync(app, agent);

        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", Ct);

        var end = await NextDownAsync(agent);
        Assert.Equal(open.SessionId, end.SessionId);
        Assert.True(end.End);
        socket.Dispose();
    }

    [Fact]
    public async Task A_lost_link_ends_the_session_in_the_browser()
    {
        await using var app = new AggregatorApp();
        var agent = await app.EnrollAndConnectAsync(linkId: "link-1");
        var (socket, _) = await OpenExecAsync(app, agent);
        using (socket)
        {
            await agent.DisposeAsync();

            var error = await ReceiveAsync(socket);
            Assert.Equal(4, error[0]);
            Assert.Contains("ended the session", Encoding.UTF8.GetString(error.AsSpan(1)));
        }
    }

    [Fact]
    public async Task A_claim_with_a_wrong_secret_is_refused_on_the_link()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync(linkId: "link-1");

        var connecting = Socket(app).ConnectAsync(ExecUri(app, agent), Ct);
        await TerminalEndpointsTests.AnswerListAsync(agent);
        var open = (await agent.ReceiveAsync()).OpenTerminal;
        await SendUpAsync(agent, open.SessionId, new TerminalUp { Hello = new TerminalHello { SessionId = open.SessionId, SessionSecret = ByteString.CopyFrom(new byte[32]) } });

        var refusal = await NextDownAsync(agent);
        Assert.Equal(open.SessionId, refusal.SessionId);
        Assert.True(refusal.End);
        _ = connecting;
    }

    /// <summary>Opens an exec in web-app-1 on the link, the way a capped agent does, and reads the started frame.</summary>
    private static async Task<(WebSocket Socket, OpenTerminal Open)> OpenExecAsync(AggregatorApp app, FakeAgent agent)
    {
        var connecting = Socket(app).ConnectAsync(ExecUri(app, agent), Ct);
        await TerminalEndpointsTests.AnswerListAsync(agent);
        var request = await agent.ReceiveAsync();
        var open = request.OpenTerminal;
        await SendUpAsync(agent, open.SessionId, new TerminalUp { Hello = new TerminalHello { SessionId = open.SessionId, SessionSecret = open.SessionSecret } });
        await agent.SendAsync(new AgentMessage
        {
            Result = new CommandResult { RequestId = request.RequestId, TerminalStarted = new TerminalStarted { ExecId = "e1", Tty = true } },
        });
        var socket = await connecting;
        Assert.Equal(new byte[] { 5, 1 }, await ReceiveAsync(socket));
        return (socket, open);
    }

    private static Task SendUpAsync(FakeAgent agent, string sessionId, TerminalUp message, bool end = false) =>
        agent.SendAsync(new AgentMessage { TerminalUp = new LinkTerminalUp { SessionId = sessionId, Message = message, End = end } });

    private static async Task<LinkTerminalDown> NextDownAsync(FakeAgent agent)
    {
        var message = await agent.ReceiveAsync();
        Assert.Equal(ControllerMessage.BodyOneofCase.TerminalDown, message.BodyCase);
        return message.TerminalDown;
    }

    private static Microsoft.AspNetCore.TestHost.WebSocketClient Socket(AggregatorApp app)
    {
        var client = app.Server.CreateWebSocketClient();
        client.ConfigureRequest = request => request.Headers[AggregatorApp.DevUserHeader] = AggregatorApp.AdminUserName;
        return client;
    }

    private static Uri ExecUri(AggregatorApp app, FakeAgent agent) =>
        new(app.Server.BaseAddress, $"/api/environments/{agent.EnvironmentId}/containers/web-app-1/exec?command=sh&cols=80&rows=24");

    private static async Task<byte[]> ReceiveAsync(WebSocket socket)
    {
        var buffer = new byte[1024];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var received = await socket.ReceiveAsync(buffer, timeout.Token);
        Assert.Equal(WebSocketMessageType.Binary, received.MessageType);
        return buffer[..received.Count];
    }

    private static byte[] Frame(byte type, string text) => [type, .. Encoding.UTF8.GetBytes(text)];
}

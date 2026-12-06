using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using ContainerForest.Aggregator.Api.Contracts;
using ContainerForest.Contracts.Agent;
using Google.Protobuf;

namespace ContainerForest.Aggregator.Api.Tests;

public class TerminalEndpointsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Exec_copies_bytes_both_ways_until_the_process_exits()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();

        var connecting = Socket(app).ConnectAsync(ExecUri(app, agent, "command=sh&command=-l&cols=80&rows=24"), Ct);
        await AnswerListAsync(agent);
        var open = await agent.ReceiveAsync();
        Assert.Equal(ControllerMessage.BodyOneofCase.OpenTerminal, open.BodyCase);
        Assert.Equal(["sh", "-l"], open.OpenTerminal.Command);
        Assert.Equal(
            (TerminalKind.Exec, "c1", true, true, 80u, 24u),
            (open.OpenTerminal.Kind, open.OpenTerminal.ContainerId, open.OpenTerminal.Tty, open.OpenTerminal.Stdin,
                open.OpenTerminal.Cols, open.OpenTerminal.Rows));

        using var call = await OpenCallAsync(app, agent, open.OpenTerminal);
        await agent.SendAsync(new AgentMessage
        {
            Result = new CommandResult { RequestId = open.RequestId, TerminalStarted = new TerminalStarted { ExecId = "e1", Tty = true } },
        });
        using var socket = await connecting;
        Assert.Equal(new byte[] { 5, 1 }, await ReceiveAsync(socket));

        await socket.SendAsync(Frame(0, "ls\n"), WebSocketMessageType.Binary, true, Ct);
        await socket.SendAsync(new byte[] { 1, 0, 120, 0, 40 }, WebSocketMessageType.Binary, true, Ct);
        Assert.Equal("ls\n", (await NextAsync(call)).Input.Data.ToStringUtf8());
        Assert.Equal((120u, 40u), ((await NextAsync(call)).Resize.Cols, call.ResponseStream.Current.Resize.Rows));

        await call.RequestStream.WriteAsync(new TerminalUp { Output = new TerminalOutput { Stream = TerminalStream.Stdout, Data = ByteString.CopyFromUtf8("bin\n") } }, Ct);
        await call.RequestStream.WriteAsync(new TerminalUp { Exit = new TerminalExit { HasExitCode = true, ExitCode = 2 } }, Ct);

        Assert.Equal(Frame(0, "bin\n"), await ReceiveAsync(socket));
        Assert.Equal(new byte[] { 3, 0, 0, 0, 2 }, await ReceiveAsync(socket));
        var closing = await socket.ReceiveAsync(new byte[16], Ct);
        Assert.Equal(WebSocketMessageType.Close, closing.MessageType);
    }

    [Fact]
    public async Task Read_only_attach_shows_output_and_drops_every_client_frame()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();

        var connecting = Socket(app).ConnectAsync(
            new Uri(app.Server.BaseAddress, $"/api/environments/{agent.EnvironmentId}/containers/web-app-1/attach?input=false&cols=80&rows=24"), Ct);
        await AnswerListAsync(agent);
        var open = await agent.ReceiveAsync();
        Assert.Equal((TerminalKind.Attach, false), (open.OpenTerminal.Kind, open.OpenTerminal.Stdin));

        using var call = await OpenCallAsync(app, agent, open.OpenTerminal);
        await agent.SendAsync(new AgentMessage
        {
            Result = new CommandResult { RequestId = open.RequestId, TerminalStarted = new TerminalStarted() },
        });
        using var socket = await connecting;

        // No TTY: the client has to turn bare \n line ends into \r\n itself.
        Assert.Equal(new byte[] { 5, 0 }, await ReceiveAsync(socket));

        await socket.SendAsync(Frame(0, "rm -rf /\n"), WebSocketMessageType.Binary, true, Ct);
        await socket.SendAsync(new byte[] { 1, 0, 120, 0, 40 }, WebSocketMessageType.Binary, true, Ct);
        await call.RequestStream.WriteAsync(new TerminalUp { Output = new TerminalOutput { Stream = TerminalStream.Stdout, Data = ByteString.CopyFromUtf8("tick\n") } }, Ct);
        Assert.Equal(Frame(0, "tick\n"), await ReceiveAsync(socket));

        // Closing the socket detaches: the agent's call ends without having received a single frame.
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, Ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        Assert.False(await call.ResponseStream.MoveNext(timeout.Token));
    }

    [Fact]
    public async Task An_idle_session_is_warned_and_a_keep_alive_postpones_the_close()
    {
        await using var app = new AggregatorApp
        {
            Customize = b =>
            {
                b.UseSetting("Terminals:IdleTimeout", "00:00:03");
                b.UseSetting("Terminals:IdleWarning", "00:00:01");
            },
        };
        await using var agent = await app.EnrollAndConnectAsync();
        var (socket, call) = await OpenExecAsync(app, agent);
        using var _ = socket;
        using var __ = call;

        Assert.Equal(new byte[] { 6, 0, 0, 0, 1 }, await ReceiveAsync(socket));
        await socket.SendAsync(new byte[] { 3 }, WebSocketMessageType.Binary, true, Ct);

        // Without the keep alive the idle close would come a second after the warning; instead the next warning does.
        Assert.Equal(new byte[] { 6, 0, 0, 0, 1 }, await ReceiveAsync(socket));
        var closed = await ReceiveAsync(socket);
        Assert.Equal(4, closed[0]);
        Assert.Contains("without input or output", Encoding.UTF8.GetString(closed.AsSpan(1)));
    }

    [Fact]
    public async Task An_administrator_closes_someone_elses_terminal()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        var (socket, call) = await OpenExecAsync(app, agent);
        using var _ = socket;
        using var __ = call;
        using var http = app.CreateClient();

        var open = await http.GetFromJsonAsync<List<OpenTerminalResponse>>("/api/terminals", AggregatorApp.Json, Ct);
        var terminal = Assert.Single(open!);
        Assert.Equal(("web-app-1", "exec", true, "sh, tty"), (terminal.ContainerName, terminal.Kind, terminal.Input, terminal.Details));

        var response = await http.DeleteAsync($"/api/terminals/{terminal.Id}", Ct);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var error = await ReceiveAsync(socket);
        Assert.Equal("An administrator closed the terminal.", Encoding.UTF8.GetString(error.AsSpan(1)));

        // Answer the server's close as a browser does; otherwise it waits its whole close timeout before ending the call.
        var closing = await socket.ReceiveAsync(new byte[16], Ct);
        Assert.Equal(WebSocketMessageType.Close, closing.MessageType);
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, Ct);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        Assert.False(await call.ResponseStream.MoveNext(timeout.Token));
        Assert.Equal(HttpStatusCode.NotFound, (await http.DeleteAsync($"/api/terminals/{terminal.Id}", Ct)).StatusCode);
    }

    [Theory]
    [InlineData(TerminalSupport.Full, true, true)]
    [InlineData(TerminalSupport.WatchOnly, false, true)]
    [InlineData(TerminalSupport.Unspecified, false, false)]
    public async Task The_container_list_hides_terminals_the_agent_does_not_open(TerminalSupport terminals, bool canExec, bool canAttach)
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync(terminals: terminals);
        using var http = app.CreateClient();

        var listing = http.GetStringAsync($"/api/environments/{agent.EnvironmentId}/containers", Ct);
        await AnswerListAsync(agent);
        using var json = System.Text.Json.JsonDocument.Parse(await listing);

        var container = json.RootElement.EnumerateArray().Single();
        Assert.Equal((canExec, canAttach), (container.GetProperty("canExec").GetBoolean(), container.GetProperty("canAttach").GetBoolean()));
    }

    [Fact]
    public async Task Only_administrators_list_open_terminals()
    {
        await using var app = new AggregatorApp();
        await app.CreateUserAsync("olga", isAdmin: false);
        using var http = app.CreateClientAs("olga");

        var response = await http.GetAsync("/api/terminals", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    /// <summary>Opens an exec in web-app-1 and reads the started frame.</summary>
    private static async Task<(WebSocket Socket, global::Grpc.Core.AsyncDuplexStreamingCall<TerminalUp, TerminalDown> Call)> OpenExecAsync(
        AggregatorApp app, FakeAgent agent)
    {
        var connecting = Socket(app).ConnectAsync(ExecUri(app, agent, "command=sh"), Ct);
        await AnswerListAsync(agent);
        var open = await agent.ReceiveAsync();
        var call = await OpenCallAsync(app, agent, open.OpenTerminal);
        await agent.SendAsync(new AgentMessage
        {
            Result = new CommandResult { RequestId = open.RequestId, TerminalStarted = new TerminalStarted { ExecId = "e1", Tty = true } },
        });
        var socket = await connecting;
        Assert.Equal(new byte[] { 5, 1 }, await ReceiveAsync(socket));
        return (socket, call);
    }

    [Fact]
    public async Task A_call_with_a_wrong_secret_is_refused()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();

        var connecting = Socket(app).ConnectAsync(ExecUri(app, agent, "command=sh"), Ct);
        await AnswerListAsync(agent);
        var open = (await agent.ReceiveAsync()).OpenTerminal;
        var forged = open.Clone();
        forged.SessionSecret = ByteString.CopyFrom(new byte[32]);

        using var call = await OpenCallAsync(app, agent, forged);
        var refused = await Assert.ThrowsAsync<global::Grpc.Core.RpcException>(() => call.ResponseStream.MoveNext(Ct));
        Assert.Equal(global::Grpc.Core.StatusCode.PermissionDenied, refused.StatusCode);
        _ = connecting;
    }

    [Fact]
    public async Task System_containers_have_no_terminal()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();

        var connecting = Socket(app).ConnectAsync(ExecUri(app, agent, "command=sh"), Ct);
        await AnswerListAsync(agent, system: true);

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => connecting);
        Assert.Contains("409", refused.Message);
    }

    [Fact]
    public async Task The_panel_gets_a_refusal_on_the_socket()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        var client = Socket(app);
        client.SubProtocols.Add("cf-terminal");

        var connecting = client.ConnectAsync(ExecUri(app, agent, "command=sh"), Ct);
        await AnswerListAsync(agent, system: true);
        using var socket = await connecting;

        var error = await ReceiveAsync(socket);
        Assert.Equal(4, error[0]);
        Assert.Contains("part of container-forest", Encoding.UTF8.GetString(error.AsSpan(1)));
        await socket.ReceiveAsync(new byte[16], Ct);
        Assert.Equal(4409, (int?)socket.CloseStatus);
    }

    [Fact]
    public async Task Another_site_cannot_open_a_terminal()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/api/environments/{agent.EnvironmentId}/containers/web-app-1/exec?command=sh");
        request.Headers.Add("Origin", "https://evil.example");

        await HttpAssert.StatusAsync(HttpStatusCode.Forbidden, await app.CreateClient().SendAsync(request, Ct));
    }

    [Fact]
    public async Task A_plain_request_is_a_bad_request()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();

        await HttpAssert.StatusAsync(
            HttpStatusCode.BadRequest,
            await app.CreateClient().GetAsync($"/api/environments/{agent.EnvironmentId}/containers/web-app-1/exec?command=sh", Ct));
    }

    private static Microsoft.AspNetCore.TestHost.WebSocketClient Socket(AggregatorApp app)
    {
        var client = app.Server.CreateWebSocketClient();
        client.ConfigureRequest = request => request.Headers[AggregatorApp.DevUserHeader] = AggregatorApp.AdminUserName;
        return client;
    }

    private static Uri ExecUri(AggregatorApp app, FakeAgent agent, string query) =>
        new(app.Server.BaseAddress, $"/api/environments/{agent.EnvironmentId}/containers/web-app-1/exec?{query}");

    internal static async Task<global::Grpc.Core.AsyncDuplexStreamingCall<TerminalUp, TerminalDown>> OpenCallAsync(
        AggregatorApp app, FakeAgent agent, OpenTerminal open)
    {
        var call = app.Gateway.Terminal(FakeAgent.Credentials(agent.Enrollment.AgentId, agent.Enrollment.AgentSecret), cancellationToken: Ct);
        await call.RequestStream.WriteAsync(
            new TerminalUp { Hello = new TerminalHello { SessionId = open.SessionId, SessionSecret = open.SessionSecret } }, Ct);
        return call;
    }

    internal static async Task<TerminalDown> NextAsync(global::Grpc.Core.AsyncDuplexStreamingCall<TerminalUp, TerminalDown> call)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        Assert.True(await call.ResponseStream.MoveNext(timeout.Token));
        return call.ResponseStream.Current;
    }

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

    internal static async Task AnswerListAsync(FakeAgent agent, bool system = false)
    {
        var list = await agent.ReceiveAsync();
        Assert.Equal(ControllerMessage.BodyOneofCase.ListContainers, list.BodyCase);
        await agent.SendAsync(new AgentMessage
        {
            Result = new CommandResult
            {
                RequestId = list.RequestId,
                Containers = new ContainerList
                {
                    Items =
                    {
                        new ContainerInfo
                        {
                            Id = "c1", Name = "web-app-1", State = ContainerState.Running, Image = "nginx:1.27", StackName = "web",
                            ServiceName = "app", System = system,
                        },
                    },
                },
            },
        });
    }
}

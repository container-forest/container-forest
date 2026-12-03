using System.CommandLine;
using System.Net;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using ContainerForest.Cli.Api;
using ContainerForest.Cli.Commands;
using ContainerForest.Cli.Configuration;
using ContainerForest.Contracts.Agent;
using Google.Protobuf;

namespace ContainerForest.Aggregator.Api.Tests;

/// <summary><c>forest container exec</c> (ADR-0022) against the aggregator in memory, with a fake agent behind it.</summary>
public sealed class CliExecTests : IDisposable
{
    private readonly string configDirectory = Path.Combine(Path.GetTempPath(), $"forest-exec-{Guid.NewGuid():N}");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (Directory.Exists(configDirectory))
        {
            Directory.Delete(configDirectory, recursive: true);
        }
    }

    [Fact]
    public async Task Exec_streams_input_and_output_and_exits_with_the_commands_code()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        var token = await CreateTokenAsync(app, exec: true);
        var stdin = new MemoryStream(Encoding.UTF8.GetBytes("hello\n"));
        var stdout = new MemoryStream();
        var stderr = new MemoryStream();

        var running = RunAsync(app, stdin, stdout, stderr, "--url", "http://localhost", "--token", token,
            "container", "exec", "-i", "web-app-1", "--", "cat", "-n");
        await TerminalEndpointsTests.AnswerListAsync(agent);
        var open = await agent.ReceiveAsync();
        Assert.Equal(["cat", "-n"], open.OpenTerminal.Command);
        Assert.Equal((false, true), (open.OpenTerminal.Tty, open.OpenTerminal.Stdin));

        using var call = await TerminalEndpointsTests.OpenCallAsync(app, agent, open.OpenTerminal);
        await agent.SendAsync(new AgentMessage
        {
            Result = new CommandResult { RequestId = open.RequestId, TerminalStarted = new TerminalStarted { ExecId = "e1" } },
        });

        Assert.Equal("hello\n", (await TerminalEndpointsTests.NextAsync(call)).Input.Data.ToStringUtf8());
        Assert.Equal(TerminalDown.BodyOneofCase.Close, (await TerminalEndpointsTests.NextAsync(call)).BodyCase);
        await call.RequestStream.WriteAsync(new TerminalUp { Output = new TerminalOutput { Stream = TerminalStream.Stdout, Data = ByteString.CopyFromUtf8("1 hello\n") } }, Ct);
        await call.RequestStream.WriteAsync(new TerminalUp { Output = new TerminalOutput { Stream = TerminalStream.Stderr, Data = ByteString.CopyFromUtf8("warn\n") } }, Ct);
        await call.RequestStream.WriteAsync(new TerminalUp { Exit = new TerminalExit { HasExitCode = true, ExitCode = 3 } }, Ct);

        var (code, _, error) = await running;
        Assert.True(code == 3, error);
        Assert.Equal("1 hello\n", Encoding.UTF8.GetString(stdout.ToArray()));
        Assert.Equal("warn\n", Encoding.UTF8.GetString(stderr.ToArray()));
    }

    [Fact]
    public async Task A_token_without_the_exec_right_is_refused_with_the_aggregators_reason()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        var token = await CreateTokenAsync(app, exec: false);

        var running = RunAsync(app, null, new MemoryStream(), new MemoryStream(), "--url", "http://localhost", "--token", token,
            "container", "exec", "web-app-1", "--", "id");
        await TerminalEndpointsTests.AnswerListAsync(agent);

        var (code, _, error) = await running;
        Assert.Equal(4, code);
        Assert.Contains("without the right to exec", error);
    }

    [Fact]
    public async Task Attach_sends_keys_until_ctrl_p_ctrl_q_detaches()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        var token = await CreateTokenAsync(app, exec: true);
        var stdin = new MemoryStream([(byte)'a', (byte)'b', 0x10, 0x11, (byte)'z']);
        var stdout = new MemoryStream();

        var running = RunAsync(app, stdin, stdout, new MemoryStream(), "--url", "http://localhost", "--token", token,
            "container", "attach", "web-app-1");
        await TerminalEndpointsTests.AnswerListAsync(agent);
        var open = await agent.ReceiveAsync();
        Assert.Equal((TerminalKind.Attach, true), (open.OpenTerminal.Kind, open.OpenTerminal.Stdin));

        using var call = await TerminalEndpointsTests.OpenCallAsync(app, agent, open.OpenTerminal);
        await agent.SendAsync(new AgentMessage { Result = new CommandResult { RequestId = open.RequestId, TerminalStarted = new TerminalStarted() } });

        Assert.Equal("ab", (await TerminalEndpointsTests.NextAsync(call)).Input.Data.ToStringUtf8());
        var (code, _, error) = await running;
        Assert.True(code == 0, error);
        Assert.Contains("Detached", error);

        // Nothing after the detach keys, and no end of input: the main process keeps its stdin.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        Assert.False(await call.ResponseStream.MoveNext(timeout.Token));
    }

    [Fact]
    public async Task Read_only_attach_needs_no_exec_right_and_ends_with_the_containers_exit_code()
    {
        await using var app = new AggregatorApp();
        await using var agent = await app.EnrollAndConnectAsync();
        var token = await CreateTokenAsync(app, exec: false);
        var stdout = new MemoryStream();

        var running = RunAsync(app, null, stdout, new MemoryStream(), "--url", "http://localhost", "--token", token,
            "container", "attach", "--no-stdin", "web-app-1");
        await TerminalEndpointsTests.AnswerListAsync(agent);
        var open = await agent.ReceiveAsync();
        Assert.False(open.OpenTerminal.Stdin);

        using var call = await TerminalEndpointsTests.OpenCallAsync(app, agent, open.OpenTerminal);
        await agent.SendAsync(new AgentMessage { Result = new CommandResult { RequestId = open.RequestId, TerminalStarted = new TerminalStarted() } });
        await call.RequestStream.WriteAsync(new TerminalUp { Output = new TerminalOutput { Data = ByteString.CopyFromUtf8("shutting down\n") } }, Ct);
        await call.RequestStream.WriteAsync(new TerminalUp { Exit = new TerminalExit { HasExitCode = true, ExitCode = 143 } }, Ct);

        var (code, _, _) = await running;
        Assert.Equal(143, code);
        Assert.Equal("shutting down\n", Encoding.UTF8.GetString(stdout.ToArray()));
    }

    [Fact]
    public async Task The_idle_warning_goes_to_stderr()
    {
        await using var app = new AggregatorApp
        {
            Customize = b =>
            {
                b.UseSetting("Terminals:IdleTimeout", "00:00:02");
                b.UseSetting("Terminals:IdleWarning", "00:00:01");
            },
        };
        await using var agent = await app.EnrollAndConnectAsync();
        var token = await CreateTokenAsync(app, exec: false);
        var stderr = new MemoryStream();

        var running = RunAsync(app, null, new MemoryStream(), stderr, "--url", "http://localhost", "--token", token,
            "container", "attach", "--no-stdin", "web-app-1");
        await TerminalEndpointsTests.AnswerListAsync(agent);
        var open = await agent.ReceiveAsync();
        using var call = await TerminalEndpointsTests.OpenCallAsync(app, agent, open.OpenTerminal);
        await agent.SendAsync(new AgentMessage { Result = new CommandResult { RequestId = open.RequestId, TerminalStarted = new TerminalStarted() } });

        var (code, _, error) = await running;

        Assert.NotEqual(0, code);
        Assert.Contains("the terminal closes in 1 s", Encoding.UTF8.GetString(stderr.ToArray()));
        Assert.Contains("without input or output", error);
    }

    private async Task<(int Code, string Output, string Error)> RunAsync(
        AggregatorApp app, Stream? stdin, Stream stdout, Stream stderr, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var host = new CliHost(
            output,
            error,
            new StringReader(""),
            _ => null,
            new ConfigStore(configDirectory),
            new ForestApiFactory(() => app.Server.CreateHandler(), (url, headers, subprotocol, ct) => ConnectAsync(app, url, headers, subprotocol, ct)),
            new NoBrowser(),
            TimeProvider.System,
            standardInput: stdin ?? new MemoryStream(),
            standardOutput: stdout,
            standardError: stderr);
        var code = await ForestCli.Build(host).Parse(args).InvokeAsync(new InvocationConfiguration { Output = output, Error = error }, Ct);
        return (code, output.ToString(), error.ToString());
    }

    private static Task<WebSocket> ConnectAsync(
        AggregatorApp app, Uri url, IReadOnlyDictionary<string, string> headers, string subprotocol, CancellationToken ct)
    {
        var client = app.Server.CreateWebSocketClient();
        client.SubProtocols.Add(subprotocol);
        client.ConfigureRequest = request =>
        {
            foreach (var (name, value) in headers)
            {
                request.Headers[name] = value;
            }
        };
        return client.ConnectAsync(new Uri(app.Server.BaseAddress, url.PathAndQuery), ct);
    }

    private static async Task<string> CreateTokenAsync(AggregatorApp app, bool exec)
    {
        var response = await app.CreateClient().PostAsJsonAsync("/api/me/tokens", new { name = "cli", readOnly = false, exec }, Ct);
        await HttpAssert.StatusAsync(HttpStatusCode.Created, response);
        return (await response.Content.ReadFromJsonAsync<JsonElement>(AggregatorApp.Json, Ct)).GetProperty("token").GetString()!;
    }

    private sealed class NoBrowser : ContainerForest.Cli.Login.IBrowser
    {
        public bool TryOpen(Uri page) => false;
    }
}

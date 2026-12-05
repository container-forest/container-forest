using System.Text;
using System.Threading.Channels;
using ContainerForest.Agent.Commands;
using ContainerForest.Agent.Configuration;
using ContainerForest.Agent.Terminals;
using ContainerForest.Contracts.Agent;
using Google.Protobuf;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ContainerForest.Agent.Tests.Terminals;

public class OpenTerminalHandlerTests
{
    private static readonly ByteString Secret = ByteString.CopyFrom(new byte[OpenTerminalHandler.SecretLength]);

    private readonly FakeDockerGateway docker = new();
    private readonly FakeTerminalLink link = new();
    private readonly AgentOptions options = new();
    private readonly RecordingProgress progress = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Exec_says_hello_before_it_starts_and_answers_started()
    {
        var result = await Handler().HandleAsync(Message(Exec("sh")), progress, Ct);

        Assert.Null(result.Error);
        Assert.Equal(("exec-1", true), (result.TerminalStarted.ExecId, result.TerminalStarted.Tty));
        Assert.Equal("s1", (await link.Call.SentAsync()).Hello.SessionId);
        Assert.Equal(["exec create web-1", "exec start exec-1 tty=True", "exec resize exec-1 120x40"], docker.Calls);
        Assert.Equal(new[] { "sh" }, docker.LastExec!.Command);
    }

    [Fact]
    public async Task Output_goes_up_and_the_exit_code_ends_the_call()
    {
        await Handler().HandleAsync(Message(Exec("sh")), progress, Ct);
        await link.Call.SentAsync();

        docker.ExecStream.Write("hello\n");
        docker.ExecStream.Write("oops\n", stderr: true);
        docker.ExecExitCode = 3;
        docker.ExecStream.End();

        var first = (await link.Call.SentAsync()).Output;
        var second = (await link.Call.SentAsync()).Output;
        var exit = (await link.Call.SentAsync()).Exit;
        Assert.Equal(("hello\n", TerminalStream.Stdout), (first.Data.ToStringUtf8(), first.Stream));
        Assert.Equal(TerminalStream.Stderr, second.Stream);
        Assert.Equal((true, 3), (exit.HasExitCode, exit.ExitCode));
        await link.Call.Completed.WaitAsync(Ct);
    }

    [Fact]
    public async Task Input_resize_and_close_reach_the_exec()
    {
        await Handler().HandleAsync(Message(Exec("sh")), progress, Ct);
        await link.Call.SentAsync();

        link.Call.Receive(new TerminalDown { Input = new TerminalInput { Data = ByteString.CopyFromUtf8("ls\n") } });
        link.Call.Receive(new TerminalDown { Resize = new TerminalResize { Cols = 80, Rows = 24 } });
        link.Call.Receive(new TerminalDown { Close = new TerminalClose() });

        await Eventually(() => docker.ExecStream.InputClosed);
        Assert.Equal("ls\n", Encoding.UTF8.GetString(docker.ExecStream.Input));
        Assert.Contains("exec resize exec-1 80x24", docker.Calls);
    }

    [Fact]
    public async Task Aggregator_ending_the_call_hangs_up_the_exec()
    {
        await Handler().HandleAsync(Message(Exec("sh")), progress, Ct);
        await link.Call.SentAsync();

        link.Call.EndFromAggregator();

        await Eventually(() => docker.ExecStream.Disposed && link.Call.Disposed);
    }

    [Fact]
    public async Task Input_without_stdin_is_ignored()
    {
        var command = Exec("cat");
        command.Stdin = false;
        await Handler().HandleAsync(Message(command), progress, Ct);
        await link.Call.SentAsync();

        link.Call.Receive(new TerminalDown { Input = new TerminalInput { Data = ByteString.CopyFromUtf8("secret") } });
        link.Call.EndFromAggregator();

        await Eventually(() => docker.ExecStream.Disposed);
        Assert.Empty(docker.ExecStream.Input);
    }

    [Fact]
    public async Task Disabled_exec_is_unsupported_and_never_reaches_docker()
    {
        options.Exec.Enabled = false;

        var result = await Handler().HandleAsync(Message(Exec("sh")), progress, Ct);

        Assert.Equal(ErrorCode.Unsupported, result.Error.Code);
        Assert.Empty(docker.Calls);
        Assert.False(link.Opened);
    }

    [Fact]
    public async Task Attach_with_input_joins_the_main_process_and_resizes_it()
    {
        var result = await Handler().HandleAsync(Message(Attach(stdin: true)), progress, Ct);

        Assert.Null(result.Error);
        Assert.True(result.TerminalStarted.Tty);
        Assert.Equal("s1", (await link.Call.SentAsync()).Hello.SessionId);
        Assert.Equal(["attach web-1 stdin=True", "resize web-1 120x40"], docker.Calls);

        link.Call.Receive(new TerminalDown { Input = new TerminalInput { Data = ByteString.CopyFromUtf8("q") } });
        link.Call.Receive(new TerminalDown { Close = new TerminalClose() });
        link.Call.Receive(new TerminalDown { Resize = new TerminalResize { Cols = 80, Rows = 24 } });
        await Eventually(() => docker.Calls.Contains("resize web-1 80x24"));
        Assert.Equal("q", Encoding.UTF8.GetString(docker.AttachStream.Input));

        // End of input would end the main process: attach never closes its stdin.
        Assert.False(docker.AttachStream.InputClosed);
    }

    [Fact]
    public async Task Read_only_attach_neither_types_nor_resizes()
    {
        await Handler().HandleAsync(Message(Attach(stdin: false)), progress, Ct);
        await link.Call.SentAsync();

        link.Call.Receive(new TerminalDown { Input = new TerminalInput { Data = ByteString.CopyFromUtf8("rm -rf /\n") } });
        link.Call.Receive(new TerminalDown { Resize = new TerminalResize { Cols = 80, Rows = 24 } });
        link.Call.EndFromAggregator();

        await Eventually(() => docker.AttachStream.Disposed);
        Assert.Empty(docker.AttachStream.Input);
        Assert.Equal(["attach web-1 stdin=False"], docker.Calls);
    }

    [Fact]
    public async Task Read_only_attach_works_with_exec_turned_off_but_input_does_not()
    {
        options.Exec.Enabled = false;

        Assert.Null((await Handler().HandleAsync(Message(Attach(stdin: false)), progress, Ct)).Error);
        Assert.Equal(ErrorCode.Unsupported, (await Handler().HandleAsync(Message(Attach(stdin: true)), progress, Ct)).Error.Code);
    }

    [Fact]
    public async Task Attach_ends_with_the_containers_exit_code()
    {
        await Handler().HandleAsync(Message(Attach(stdin: false)), progress, Ct);
        await link.Call.SentAsync();

        docker.AttachStream.Write("bye\n");
        docker.ContainerExitCode = 137;
        docker.AttachStream.End();

        Assert.Equal("bye\n", (await link.Call.SentAsync()).Output.Data.ToStringUtf8());
        var exit = (await link.Call.SentAsync()).Exit;
        Assert.Equal((true, 137), (exit.HasExitCode, exit.ExitCode));
    }

    public static TheoryData<string, Action<OpenTerminal>> InvalidCommands => new()
    {
        { "no command", c => c.Command.Clear() },
        { "empty program", c => c.Command[0] = "" },
        { "NUL in an argument", c => c.Command.Add("a\0b") },
        { "NUL in the user", c => c.User = "root\0" },
        { "huge size", c => c.Cols = 5000 },
        { "short secret", c => c.SessionSecret = ByteString.CopyFromUtf8("x") },
        { "no session", c => c.SessionId = "" },
        { "bad container id", c => c.ContainerId = "../containers" },
    };

    [Theory]
    [MemberData(nameof(InvalidCommands))]
    public async Task Invalid_commands_never_reach_docker(string why, Action<OpenTerminal> spoil)
    {
        var command = Exec("sh");
        spoil(command);

        var result = await Handler().HandleAsync(Message(command), progress, Ct);

        Assert.True(result.Error?.Code == ErrorCode.InvalidArgument, why);
        Assert.Empty(docker.Calls);
    }

    [Fact]
    public async Task Container_that_is_not_running_fails_before_any_call()
    {
        docker.Failure = new DockerCommandFailedException("Docker refused the command: container web-1 is not running");

        var result = await Handler().HandleAsync(Message(Exec("sh")), progress, Ct);

        Assert.Equal(ErrorCode.CommandFailed, result.Error.Code);
        Assert.False(link.Opened);
    }

    private OpenTerminalHandler Handler() =>
        new(docker, link, Options.Create(options), TimeProvider.System, NullLogger<OpenTerminalHandler>.Instance);

    private static OpenTerminal Exec(params string[] command) => new()
    {
        Kind = TerminalKind.Exec,
        ContainerId = "web-1",
        Command = { command },
        Tty = true,
        Stdin = true,
        Cols = 120,
        Rows = 40,
        SessionId = "s1",
        SessionSecret = Secret,
    };

    private static OpenTerminal Attach(bool stdin) => new()
    {
        Kind = TerminalKind.Attach,
        ContainerId = "web-1",
        Tty = true,
        Stdin = stdin,
        Cols = 120,
        Rows = 40,
        SessionId = "s1",
        SessionSecret = Secret,
    };

    private static ControllerMessage Message(OpenTerminal command) => new() { RequestId = "r", OpenTerminal = command };

    private static async Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++)
        {
            await Task.Delay(10, Ct);
        }

        Assert.True(condition());
    }

    private sealed class FakeTerminalLink : ITerminalLink
    {
        public FakeTerminalCall Call { get; } = new();

        public bool Opened { get; private set; }

        public TerminalCallHandle Open(string sessionId)
        {
            Opened = true;
            return new TerminalCallHandle(Call, CancellationToken.None);
        }
    }

    internal sealed class FakeTerminalCall : ITerminalCall
    {
        private readonly Channel<TerminalUp> sent = Channel.CreateUnbounded<TerminalUp>();
        private readonly Channel<TerminalDown> received = Channel.CreateUnbounded<TerminalDown>();
        private readonly TaskCompletionSource completed = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task Completed => completed.Task;

        public bool Disposed { get; private set; }

        public async Task<TerminalUp> SentAsync() => await sent.Reader.ReadAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct);

        public void Receive(TerminalDown message) => received.Writer.TryWrite(message);

        public void EndFromAggregator() => received.Writer.TryComplete();

        public Task SendAsync(TerminalUp message, CancellationToken cancellationToken)
        {
            sent.Writer.TryWrite(message);
            return Task.CompletedTask;
        }

        public Task CompleteAsync()
        {
            completed.TrySetResult();
            return Task.CompletedTask;
        }

        public IAsyncEnumerable<TerminalDown> ReadAllAsync(CancellationToken cancellationToken) => received.Reader.ReadAllAsync(cancellationToken);

        public void Dispose() => Disposed = true;
    }
}

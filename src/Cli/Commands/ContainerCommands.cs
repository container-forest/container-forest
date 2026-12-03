using System.CommandLine;
using ContainerForest.Cli.Api;
using ContainerForest.Cli.Api.Generated.Models;
using ContainerForest.Cli.Output;
using ContainerForest.Cli.Terminals;

namespace ContainerForest.Cli.Commands;

internal sealed class ContainerListCommand() : EnvironmentCommand("list", "List the environment's containers as its agent sees them now.")
{
    private readonly Option<string?> stack = new("--stack") { Description = "Only containers of this stack." };
    private readonly Option<bool> running = new("--running") { Description = "Only running containers." };

    protected override void Configure(Command command)
    {
        base.Configure(command);
        command.Add(stack);
        command.Add(running);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, EnvironmentResponse environment)
    {
        var containers = (await context.Api.ListContainersAsync(environment.Id!.Value, context.CancellationToken))
            .Where(c => context.Value(stack) is not { } name || c.StackName == name)
            .Where(c => !context.Value(running) || c.State == ContainerState.Running)
            .OrderBy(c => c.StackName ?? "￿", StringComparer.Ordinal)
            .ThenBy(c => c.Name, StringComparer.Ordinal)
            .ToList();
        await context.Output.ListAsync(
            containers,
            items =>
            {
                var table = new Table("NAME", "STATE", "STACK", "IMAGE", "STATUS");
                foreach (var c in items)
                {
                    table.AddRow(c.Name, c.State?.ToString().ToLowerInvariant(), c.StackName, c.Image, c.StatusText);
                }

                return table;
            },
            "No containers match.");
        return ExitCodes.Ok;
    }
}

/// <summary><c>forest container start|stop|restart|remove NAME</c>; remove needs <c>--yes</c>.</summary>
internal sealed class ContainerControlCommand(ContainerAction action, string description)
    : EnvironmentCommand(action.ToString().ToLowerInvariant(), description)
{
    private readonly Argument<string> container = new("container") { Description = "Container name, id or unique id prefix." };

    private readonly Option<int?> timeout = new("--timeout", "-t")
    {
        Description = "Seconds to wait for the container to stop before killing it (0-300; 0 kills at once).",
    };

    private readonly Option<bool> yes = Confirmation.Option();

    protected override void Configure(Command command)
    {
        base.Configure(command);
        command.Add(container);
        if (action is ContainerAction.Stop or ContainerAction.Restart)
        {
            command.Add(timeout);
        }

        if (action == ContainerAction.Remove)
        {
            command.Add(yes);
        }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, EnvironmentResponse environment)
    {
        var name = context.Value(container);
        if (action == ContainerAction.Remove)
        {
            Confirmation.Require(context, yes, $"remove the container {name}");
        }

        await context.Api.ControlContainerAsync(environment.Id!.Value, name, action, context.Value(timeout), context.CancellationToken);
        context.Output.Done(action switch
        {
            ContainerAction.Start => $"Started {name}.",
            ContainerAction.Stop => $"Stopped {name}.",
            ContainerAction.Remove => $"Removed {name}.",
            _ => $"Restarted {name}.",
        });
        return ExitCodes.Ok;
    }
}

/// <summary><c>forest container logs NAME [-f]</c>: the end of a container's log; with <c>-f</c> new lines as they come.</summary>
internal sealed class ContainerLogsCommand() : EnvironmentCommand("logs", "Show a container's log.")
{
    private static readonly TimeSpan FollowInterval = TimeSpan.FromSeconds(2);

    /// <summary>The aggregator's upper bound for one read: enough to catch up after a reconnect or a poll.</summary>
    private const int MaxTail = 5000;

    private readonly Argument<string> container = new("container") { Description = "Container name, id or unique id prefix." };
    private readonly Option<int> tail = new("--tail", "-n") { Description = "Lines from the end (1-5000).", DefaultValueFactory = _ => 200 };
    private readonly Option<DateTimeOffset?> since = new("--since") { Description = "Only lines from this time on (ISO 8601)." };
    private readonly Option<bool> follow = new("--follow", "-f") { Description = "Keep showing new lines until Ctrl+C." };
    private readonly Option<bool> timestamps = new("--timestamps") { Description = "Show each line's time." };

    protected override void Configure(Command command)
    {
        base.Configure(command);
        command.Add(container);
        command.Add(tail);
        command.Add(since);
        command.Add(follow);
        command.Add(timestamps);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, EnvironmentResponse environment)
    {
        var environmentId = environment.Id!.Value;
        var name = context.Value(container);
        var follower = new LogFollower();
        if (!context.Value(follow))
        {
            var once = await context.Api.GetContainerLogsAsync(environmentId, name, context.Value(tail), context.Value(since), context.CancellationToken);
            await WriteAsync(context, follower.Accept(once));
            return ExitCodes.Ok;
        }

        try
        {
            await StreamAsync(context, environmentId, name, follower);
            return ExitCodes.Ok;
        }
        catch (ServerProblemException ex) when (ContainerLogEvents.IsUnsupported(ex))
        {
            // An aggregator or agent from before ADR-0022: ask again every few seconds.
        }

        var lines = await context.Api.GetContainerLogsAsync(
            environmentId, name, follower.Since is null ? context.Value(tail) : MaxTail, follower.Since ?? context.Value(since), context.CancellationToken);
        await WriteAsync(context, follower.Accept(lines));
        while (true)
        {
            await Task.Delay(FollowInterval, context.Host.Time, context.CancellationToken);
            lines = await context.Api.GetContainerLogsAsync(environmentId, name, MaxTail, follower.Since, context.CancellationToken);
            await WriteAsync(context, follower.Accept(lines));
        }
    }

    /// <summary>
    /// Follows the log until the container stops. The aggregator ends a follow every few minutes so the token is
    /// checked again; the CLI then reconnects from the newest line it has shown.
    /// </summary>
    private async Task StreamAsync(CommandContext context, Guid environmentId, string name, LogFollower follower)
    {
        while (true)
        {
            var (tailLines, from) = follower.Since is { } newest
                ? (MaxTail, newest)
                : (context.Value(tail), context.Value(since));
            await foreach (var e in context.Api.FollowContainerLogsAsync(environmentId, name, tailLines, from, context.CancellationToken))
            {
                if (e.DroppedLines > 0)
                {
                    await context.Output.Error.WriteLineAsync($"[forest: {e.DroppedLines} lines skipped, the container writes faster than a follow sends]");
                }

                await WriteAsync(context, follower.Accept(e.Lines));
                if (e.End)
                {
                    return;
                }
            }
        }
    }

    private async Task WriteAsync(CommandContext context, IReadOnlyList<ContainerLogLineResponse> lines)
    {
        foreach (var line in lines)
        {
            // Container output goes where the container wrote it: stderr lines to standard error.
            var writer = line.Stream == LogStream.Stderr ? context.Output.Error : context.Output.Out;
            var text = context.Value(timestamps) ? $"{line.At?.ToString("O") ?? "-"} {line.Text}" : line.Text;
            await writer.WriteLineAsync(text);
        }

        await context.Output.Out.FlushAsync(context.CancellationToken);
    }
}

/// <summary>
/// <c>forest container exec [-i] [-t] [-u USER] [-w DIR] NAME -- COMMAND...</c>: runs a command in a running container
/// through the aggregator (ADR-0022), like <c>docker exec</c>; exits with the command's exit code.
/// </summary>
internal sealed class ContainerExecCommand() : EnvironmentCommand("exec", "Run a command in a running container (Editor; a token needs the exec right).")
{
    private readonly Argument<string> container = new("container") { Description = "Container name, id or unique id prefix." };

    private readonly Argument<string[]> command = new("command")
    {
        Description = "The program and its arguments; put them after '--' when they start with '-'.",
        Arity = ArgumentArity.OneOrMore,
    };

    private readonly Option<bool> interactive = new("--interactive", "-i") { Description = "Send standard input to the command." };
    private readonly Option<bool> tty = new("--tty", "-t") { Description = "Give the command a terminal (with -i: an interactive shell)." };
    private readonly Option<string?> user = new("--user", "-u") { Description = "Run as this user (name or uid[:gid]) instead of the container's." };
    private readonly Option<string?> workdir = new("--workdir", "-w") { Description = "Run in this directory instead of the container's." };

    protected override void Configure(Command command)
    {
        base.Configure(command);
        command.Add(container);
        command.Add(this.command);
        command.Add(interactive);
        command.Add(tty);
        command.Add(user);
        command.Add(workdir);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, EnvironmentResponse environment)
    {
        var withTty = context.Value(tty);
        var withInput = context.Value(interactive);
        var terminal = context.Host.Terminal;
        var raw = withTty && withInput && terminal is { IsTerminal: true };
        if (withTty && withInput && !raw && terminal is not null)
        {
            throw new CliException("-it needs a terminal: standard input or output is redirected. Leave out -t.", ExitCodes.Usage);
        }

        var size = withTty ? terminal?.Size : null;
        var query = new List<string>();
        query.AddRange(context.Value(this.command).Select(a => "command=" + Uri.EscapeDataString(a)));
        query.Add("tty=" + (withTty ? "true" : "false"));
        query.Add("stdin=" + (withInput ? "true" : "false"));
        if (context.Value(user) is { Length: > 0 } name)
        {
            query.Add("user=" + Uri.EscapeDataString(name));
        }

        if (context.Value(workdir) is { Length: > 0 } directory)
        {
            query.Add("workdir=" + Uri.EscapeDataString(directory));
        }

        if (size is { } initial)
        {
            query.Add($"cols={initial.Cols}");
            query.Add($"rows={initial.Rows}");
        }

        var path = $"api/environments/{environment.Id}/containers/{Uri.EscapeDataString(context.Value(container))}/exec?{string.Join('&', query)}";
        using var socket = await context.Host.ApiFactory.ConnectSocketAsync(context.Connection, path, ExecSession.Subprotocol, context.CancellationToken);

        var session = new ExecSession(
            socket,
            withInput ? context.Host.StandardInput : null,
            context.Host.StandardOutput,
            context.Host.StandardError,
            context.Host.Time);

        // In raw mode Ctrl+C is a byte for the command, not a signal for the CLI.
        using var rawMode = raw ? terminal!.EnterRawMode() : null;
        return await session.RunAsync(withTty && terminal is not null ? () => terminal.Size : null, context.CancellationToken);
    }
}

/// <summary>
/// <c>forest container attach [--no-stdin] NAME</c>: joins a running container's main process (ADR-0022), like
/// <c>docker attach</c>; Ctrl-P Ctrl-Q detaches and leaves it running.
/// </summary>
internal sealed class ContainerAttachCommand()
    : EnvironmentCommand("attach", "Attach to a container's main process; Ctrl-P Ctrl-Q detaches (Operator to watch, Editor to type).")
{
    private readonly Argument<string> container = new("container") { Description = "Container name, id or unique id prefix." };

    private readonly Option<bool> noStdin = new("--no-stdin")
    {
        Description = "Only watch the output (Operator; a token needs no exec right). By default your keys go to the process.",
    };

    protected override void Configure(Command command)
    {
        base.Configure(command);
        command.Add(container);
        command.Add(noStdin);
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, EnvironmentResponse environment)
    {
        var withInput = !context.Value(noStdin);
        var terminal = context.Host.Terminal;
        var raw = withInput && terminal is { IsTerminal: true };
        var size = raw ? terminal!.Size : null;
        var query = new List<string> { "input=" + (withInput ? "true" : "false") };
        if (size is { } initial)
        {
            query.Add($"cols={initial.Cols}");
            query.Add($"rows={initial.Rows}");
        }

        var path = $"api/environments/{environment.Id}/containers/{Uri.EscapeDataString(context.Value(container))}/attach?{string.Join('&', query)}";
        using var socket = await context.Host.ApiFactory.ConnectSocketAsync(context.Connection, path, ExecSession.Subprotocol, context.CancellationToken);
        if (withInput)
        {
            context.Output.Note("Attached: your keys go to the main process (Ctrl-C too). Ctrl-P Ctrl-Q detaches.");
        }

        // Raw mode only for a process with a TTY, as docker attach does: raw output has no \n → \r\n, and a process
        // without a TTY ends its lines with a bare \n.
        IDisposable? rawMode = null;
        var session = new ExecSession(
            socket,
            withInput ? context.Host.StandardInput : null,
            context.Host.StandardOutput,
            context.Host.StandardError,
            context.Host.Time,
            attach: true,
            onStarted: tty => rawMode = raw && tty ? terminal!.EnterRawMode() : null);
        int code;
        try
        {
            code = await session.RunAsync(raw ? () => terminal!.Size : null, context.CancellationToken);
        }
        finally
        {
            rawMode?.Dispose();
        }

        if (session.Detached)
        {
            context.Output.Note("Detached; the container keeps running.");
        }

        return code;
    }
}

/// <summary><c>forest unmanaged list</c>: compose projects run by hand on the host (ADR-0016).</summary>
internal sealed class UnmanagedListCommand() : EnvironmentCommand("list", "List the compose projects run by hand on the environment's host.")
{
    protected override async Task<int> ExecuteAsync(CommandContext context, EnvironmentResponse environment)
    {
        var stacks = await context.Api.ListUnmanagedStacksAsync(environment.Id!.Value, context.CancellationToken);
        await context.Output.ListAsync(
            stacks,
            items =>
            {
                var table = new Table("NAME", "STATE", "DIRECTORY", "ACTIONS");
                foreach (var s in items)
                {
                    var actions = s.IsSystem == true ? "system"
                        : s.CanDeploy == true ? "up, pull, restart, down"
                        : s.CanRestart == true ? "restart"
                        : "view only";
                    table.AddRow(s.Name, s.HasContainers == true ? "containers" : "no containers", s.Directory, actions);
                }

                return table;
            },
            "No unmanaged stacks: the agent has no unmanaged stack roots, or none has a compose project.");
        return ExitCodes.Ok;
    }
}

/// <summary><c>forest unmanaged up|pull|restart|down NAME</c>; down needs <c>--yes</c>.</summary>
internal sealed class UnmanagedControlCommand(UnmanagedStackAction action, string description)
    : EnvironmentCommand(action.ToString().ToLowerInvariant(), description)
{
    private readonly Argument<string> stack = new("stack") { Description = "The compose project name." };
    private readonly Option<int?> timeout = new("--timeout", "-t") { Description = "Seconds each container gets to stop (0-300, default 10)." };
    private readonly Option<bool> yes = Confirmation.Option();

    protected override void Configure(Command command)
    {
        base.Configure(command);
        command.Add(stack);
        if (action is UnmanagedStackAction.Restart or UnmanagedStackAction.Down)
        {
            command.Add(timeout);
        }

        if (action == UnmanagedStackAction.Down)
        {
            command.Add(yes);
        }
    }

    protected override async Task<int> ExecuteAsync(CommandContext context, EnvironmentResponse environment)
    {
        var name = context.Value(stack);
        if (action == UnmanagedStackAction.Down)
        {
            Confirmation.Require(context, yes, $"stop and remove the containers of {name}");
        }

        context.Output.Note(action switch
        {
            UnmanagedStackAction.Up => $"Bringing {name} up…",
            UnmanagedStackAction.Pull => $"Pulling the images of {name}…",
            UnmanagedStackAction.Restart => $"Restarting {name}…",
            _ => $"Taking {name} down…",
        });
        var result = await context.Api.ControlUnmanagedStackAsync(
            environment.Id!.Value, name, action, context.Value(timeout), context.CancellationToken);
        if (context.Output.IsJson)
        {
            await context.Output.ItemAsync(result, _ => []);
        }
        else
        {
            foreach (var line in result.Output ?? [])
            {
                await context.Output.Out.WriteLineAsync(line);
            }
        }

        if (result.Succeeded != true)
        {
            throw new CliException(result.Error ?? "Compose failed.");
        }

        context.Output.Done(action switch
        {
            UnmanagedStackAction.Up => $"{name} is up.",
            UnmanagedStackAction.Pull => $"Pulled the images of {name}; 'forest unmanaged up {name}' uses them.",
            UnmanagedStackAction.Restart => $"{name} restarted.",
            _ => $"{name} is down.",
        });
        return ExitCodes.Ok;
    }
}

using ContainerForest.Agent.Commands;
using ContainerForest.Agent.Configuration;
using ContainerForest.Agent.Docker;
using ContainerForest.Contracts.Agent;
using Microsoft.Extensions.Options;

namespace ContainerForest.Agent.Terminals;

/// <summary>
/// Starts a terminal session (ADR-0022): creates the exec, opens a Terminal call and says hello on it, starts the exec
/// and answers TerminalStarted; <see cref="TerminalSession"/> then copies the bytes. Exec is the agent's only command
/// with a user's argument vector: it runs inside the container through Docker's exec API, never privileged, and only
/// while Agent:Exec:Enabled allows it.
/// </summary>
public sealed class OpenTerminalHandler(
    IDockerGateway docker,
    ITerminalLink link,
    IOptions<AgentOptions> options,
    TimeProvider time,
    ILogger<OpenTerminalHandler> logger)
    : AgentCommandHandler<OpenTerminal>(logger)
{
    public const int MaxArguments = 256;
    public const int MaxArgumentLength = 4096;
    public const int MaxNameLength = 256;
    public const int MaxSize = 1000;
    public const int SecretLength = 32;

    protected override async Task<CommandResult> ExecuteAsync(
        OpenTerminal command, ICommandProgress progress, CancellationToken cancellationToken)
    {
        if (command.Kind != TerminalKind.Exec)
        {
            throw command.Kind == TerminalKind.Attach
                ? new UnsupportedOptionException("attaching to a container's console")
                : new InvalidCommandArgumentException("kind must be set.");
        }

        if (!options.Value.Exec.Enabled)
        {
            throw new ExecDisabledException();
        }

        var containerId = ContainerIds.Validate(command.ContainerId);
        var spec = Validate(command);

        var execId = await docker.CreateExecAsync(containerId, spec, cancellationToken);
        var (call, session) = link.Open();
        ITerminalStream? stream = null;
        try
        {
            await call.SendAsync(
                new TerminalUp { Hello = new TerminalHello { SessionId = command.SessionId, SessionSecret = command.SessionSecret } },
                cancellationToken);

            // Started only once the aggregator has a call to send the output to.
            stream = await docker.StartExecAsync(execId, spec.Tty, cancellationToken);
            if (spec.Tty && command.Cols > 0 && command.Rows > 0)
            {
                await docker.ResizeExecAsync(execId, (int)command.Cols, (int)command.Rows, cancellationToken);
            }
        }
        catch
        {
            stream?.Dispose();
            call.Dispose();
            throw;
        }

        // The command (argv) is the user's and may hold a secret: only its length goes to the log.
        logger.LogInformation(
            "Exec {ExecId} started in container {ContainerId} ({ArgumentCount} arguments, tty {Tty})",
            execId, containerId, spec.Command.Count, spec.Tty);
        var terminal = new TerminalSession(docker, call, stream, execId, spec.Tty, spec.Stdin, time, logger);
        _ = Task.Run(() => terminal.RunAsync(session), CancellationToken.None);
        return new CommandResult { TerminalStarted = new TerminalStarted { ExecId = execId } };
    }

    private static ExecSpec Validate(OpenTerminal command)
    {
        if (command.Command.Count is 0 or > MaxArguments)
        {
            throw new InvalidCommandArgumentException($"command must have 1 to {MaxArguments} arguments.");
        }

        if (command.Command[0].Length == 0 || command.Command.Any(a => a.Length > MaxArgumentLength || a.Contains('\0')))
        {
            throw new InvalidCommandArgumentException(
                $"command arguments must have no NUL characters and at most {MaxArgumentLength} characters, and the program a name.");
        }

        if (!IsName(command.User) || !IsName(command.WorkingDir))
        {
            throw new InvalidCommandArgumentException($"user and working_dir must have no NUL characters and at most {MaxNameLength} characters.");
        }

        if (command.Cols > MaxSize || command.Rows > MaxSize)
        {
            throw new InvalidCommandArgumentException($"cols and rows must be at most {MaxSize}.");
        }

        if (command.SessionId.Length == 0 || command.SessionSecret.Length != SecretLength)
        {
            throw new InvalidCommandArgumentException($"session_id must be set and session_secret {SecretLength} bytes.");
        }

        return new ExecSpec([.. command.Command], command.Tty, command.Stdin, command.User, command.WorkingDir);
    }

    private static bool IsName(string value) => value.Length <= MaxNameLength && !value.Contains('\0');
}

/// <summary>Agent:Exec:Enabled is off on this host.</summary>
public sealed class ExecDisabledException()
    : AgentCommandException(ErrorCode.Unsupported, "Exec is turned off on this host (Agent:Exec:Enabled).");

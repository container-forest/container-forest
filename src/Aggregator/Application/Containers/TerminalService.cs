using ContainerForest.Aggregator.Application.Access;
using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Audit;
using ContainerForest.Aggregator.Application.Common;
using ContainerForest.Aggregator.Application.Environments;
using ContainerForest.Aggregator.Application.Stacks;
using ContainerForest.Aggregator.Domain.Access;
using ContainerForest.Aggregator.Domain.Audit;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Stacks;

namespace ContainerForest.Aggregator.Application.Containers;

/// <summary>How the user attaches to a container's main process (ADR-0022).</summary>
/// <param name="Input">Type into it (Editor and the exec right); without it, watch only (Operator).</param>
public sealed record AttachRequest(bool Input, int Cols, int Rows);

/// <summary>What the user asks to run with exec (ADR-0022).</summary>
/// <param name="User">Empty or null for the container's user.</param>
/// <param name="WorkingDir">Empty or null for the container's working directory.</param>
public sealed record ExecRequest(IReadOnlyList<string> Command, bool Tty, bool Stdin, string? User, string? WorkingDir, int Cols, int Rows);

/// <summary>
/// Opens terminal sessions in containers (ADR-0022): exec and attach with input need the Editor role on the container's
/// stack (or its environment) and the exec right of an API token; attach without input needs Operator. Always a
/// running container that isn't part of container-forest, and a free slot. Every attempt, and the end of every session,
/// goes to the audit log; what the session shows never does.
/// </summary>
public sealed class TerminalService(
    CurrentActor currentActor,
    IEnvironmentRepository environments,
    IStackRepository stacks,
    IRoleAssignmentRepository roleAssignments,
    IAgentChannel agents,
    IAuditTrail audit,
    TerminalSessions sessions,
    TimeProvider time)
{
    public const int MaxArguments = 256;
    public const int MaxArgumentLength = 4096;
    public const int MaxNameLength = 256;
    public const int MaxSize = 1000;

    /// <param name="containerId">Full id, exact name or unique id prefix, see <see cref="ContainerLookup"/>.</param>
    /// <exception cref="DomainValidationException">The command or the size is invalid.</exception>
    /// <exception cref="NotFoundException">The environment or the container is invisible to the user.</exception>
    /// <exception cref="AccessDeniedException">The user is no Editor there, or the token lacks the exec right.</exception>
    /// <exception cref="DomainConflictException">A system container, a container that isn't running, or no free slot.</exception>
    public Task<ContainerTerminal> OpenExecAsync(
        EnvironmentId environmentId, string containerId, ExecRequest request, CancellationToken cancellationToken)
    {
        Validate(request);
        return OpenAsync(
            environmentId,
            containerId,
            new TerminalAudit(AuditAction.ContainerExecStarted, AuditAction.ContainerExecEnded, Describe(request)),
            input: true,
            new TerminalRequest(
                TerminalKind.Exec, request.Command, request.Tty, request.Stdin, request.User ?? "", request.WorkingDir ?? "",
                request.Cols, request.Rows),
            cancellationToken);
    }

    /// <param name="containerId">Full id, exact name or unique id prefix, see <see cref="ContainerLookup"/>.</param>
    /// <exception cref="DomainValidationException">The size is invalid.</exception>
    /// <exception cref="NotFoundException">The environment or the container is invisible to the user.</exception>
    /// <exception cref="AccessDeniedException">Not allowed: Operator to watch, Editor and the token's exec right to type.</exception>
    /// <exception cref="DomainConflictException">A system container, a container that isn't running, or no free slot.</exception>
    public Task<ContainerTerminal> OpenAttachAsync(
        EnvironmentId environmentId, string containerId, AttachRequest request, CancellationToken cancellationToken)
    {
        if (request.Cols is < 0 or > MaxSize || request.Rows is < 0 or > MaxSize)
        {
            throw new DomainValidationException($"The terminal size is at most {MaxSize} columns and rows.");
        }

        return OpenAsync(
            environmentId,
            containerId,
            new TerminalAudit(AuditAction.ContainerAttachStarted, AuditAction.ContainerAttachEnded, request.Input ? "with input" : "read-only"),
            request.Input,
            new TerminalRequest(TerminalKind.Attach, [], Tty: true, request.Input, "", "", request.Cols, request.Rows),
            cancellationToken);
    }

    private async Task<ContainerTerminal> OpenAsync(
        EnvironmentId environmentId,
        string containerId,
        TerminalAudit actions,
        bool input,
        TerminalRequest agentRequest,
        CancellationToken cancellationToken)
    {
        var actor = await currentActor.GetAsync(cancellationToken);
        var environment = await environments.FindAsync(environmentId, cancellationToken);
        var assignments = await roleAssignments.ListForUserAsync(actor.Id, cancellationToken);
        if (environment is null || !AccessPolicy.CanSee(actor, environment, assignments))
        {
            throw new NotFoundException("Environment", environmentId);
        }

        var container = ContainerLookup.Find(await agents.ListContainersAsync(environment.Id, cancellationToken), containerId);
        var stack = container.StackName is { } name && StackName.TryParse(name, out var stackName)
            ? await stacks.FindByNameAsync(environment.Id, stackName, cancellationToken)
            : null;
        var visible = stack is not null
            ? AccessPolicy.CanSee(actor, environment, stack, assignments)
            : AccessPolicy.CanPerform(actor, environment, assignments, Permission.View);
        if (!visible)
        {
            throw new NotFoundException("Container", $"'{containerId}'");
        }

        var target = new ContainerAuditTarget(container.Name, environment.Id, stack?.Id);
        var draft = new AuditDraft(actions.Started, target) { Details = actions.Details };
        return await audit.RunAsync(draft, async () =>
        {
            var permission = input ? Permission.Exec : Permission.AttachReadOnly;
            var allowed = stack is not null
                ? AccessPolicy.CanPerform(actor, environment, stack, assignments, permission)
                : AccessPolicy.CanPerform(actor, environment, assignments, permission);
            if (!allowed)
            {
                throw new AccessDeniedException(input
                    ? $"A terminal in '{container.Name}' requires the Editor role."
                    : $"Watching the console of '{container.Name}' requires the Operator role.");
            }

            if (input && !actor.Scope.CanExec)
            {
                throw new AccessDeniedException("This API token was created without the right to exec in containers.");
            }

            // The aggregator holds the age keys, and the agent the Docker socket: a shell in either is far more than a container.
            if (container.IsSystem || stack is { IsSystem: true })
            {
                throw new DomainConflictException($"'{container.Name}' is a part of container-forest: it has no terminal.");
            }

            if (container.State != ContainerState.Running)
            {
                throw new DomainConflictException($"'{container.Name}' is not running.");
            }

            var slot = sessions.Acquire(new OpenTerminal(
                Guid.CreateVersion7(),
                actor.Id,
                actor.User.UserName,
                environment.Id,
                environment.Name,
                stack?.Id,
                container.Name,
                agentRequest.Kind,
                input,
                actions.Details,
                time.GetUtcNow()));
            try
            {
                var session = await agents.OpenTerminalAsync(environment.Id, container.Id, agentRequest, cancellationToken);
                return new ContainerTerminal(session, slot, target, audit, time, actions.Ended);
            }
            catch
            {
                slot.Dispose();
                throw;
            }
        }, cancellationToken);
    }

    /// <summary>The terminals open on this aggregator, for administrators.</summary>
    /// <exception cref="AccessDeniedException">Not an administrator.</exception>
    public async Task<IReadOnlyList<OpenTerminal>> ListOpenAsync(CancellationToken cancellationToken)
    {
        await currentActor.GetAdministratorAsync(cancellationToken);
        return sessions.List();
    }

    /// <summary>
    /// Closes someone's terminal: the process of an exec is hung up, an attach detaches. Audited, with whose session it was.
    /// </summary>
    /// <exception cref="AccessDeniedException">Not an administrator, or a read-only API token.</exception>
    /// <exception cref="NotFoundException">No such terminal is open (it may have just ended).</exception>
    public async Task CloseAsync(Guid id, CancellationToken cancellationToken)
    {
        var actor = await currentActor.GetAdministratorAsync(cancellationToken);
        if (actor.Scope.IsReadOnly)
        {
            throw new AccessDeniedException("A read-only API token cannot close terminals.");
        }

        var terminal = sessions.Find(id) ?? throw new NotFoundException("Terminal", id);
        var target = new ContainerAuditTarget(terminal.ContainerName, terminal.EnvironmentId, terminal.StackId);
        var kind = terminal.Kind == TerminalKind.Exec ? "terminal" : terminal.Input ? "console (with input)" : "console (read-only)";
        var draft = new AuditDraft(AuditAction.ContainerTerminalClosed, target) { Details = $"{kind} of {terminal.UserName}" };
        await audit.RunAsync(draft, () =>
        {
            if (!sessions.RequestClose(id))
            {
                throw new NotFoundException("Terminal", id);
            }

            return Task.FromResult(true);
        }, cancellationToken);
    }

    private sealed record TerminalAudit(AuditAction Started, AuditAction Ended, string Details);

    /// <summary>The program and how many arguments follow it: the arguments may hold a secret.</summary>
    private static string Describe(ExecRequest request)
    {
        var program = request.Command.Count > 0 ? request.Command[0] : "";
        var arguments = request.Command.Count - 1;
        var parts = new List<string> { arguments > 0 ? $"{program} (+{arguments} argument(s))" : program };
        if (request.Tty)
        {
            parts.Add("tty");
        }

        if (!string.IsNullOrEmpty(request.User))
        {
            parts.Add($"as {request.User}");
        }

        return string.Join(", ", parts);
    }

    private static void Validate(ExecRequest request)
    {
        if (request.Command.Count is 0 or > MaxArguments
            || request.Command[0].Length == 0
            || request.Command.Any(a => a.Length > MaxArgumentLength || a.Contains('\0')))
        {
            throw new DomainValidationException(
                $"The command needs a program and at most {MaxArguments} arguments of at most {MaxArgumentLength} characters, without NUL.");
        }

        if (!IsName(request.User) || !IsName(request.WorkingDir))
        {
            throw new DomainValidationException($"The user and the working directory have at most {MaxNameLength} characters, without NUL.");
        }

        if (request.Cols is < 0 or > MaxSize || request.Rows is < 0 or > MaxSize)
        {
            throw new DomainValidationException($"The terminal size is at most {MaxSize} columns and rows.");
        }
    }

    private static bool IsName(string? value) => value is null || (value.Length <= MaxNameLength && !value.Contains('\0'));
}

/// <summary>An open terminal session; <see cref="EndAsync"/> records its end and gives its slot back.</summary>
public sealed class ContainerTerminal(
    ITerminalSession session,
    TerminalSlot slot,
    AuditTarget target,
    IAuditTrail audit,
    TimeProvider time,
    AuditAction endedAction = AuditAction.ContainerExecEnded)
{
    private readonly long openedAt = time.GetTimestamp();
    private int ended;

    public ITerminalSession Session => session;

    public string ContainerName => slot.Terminal.ContainerName;

    /// <summary>Cancelled when an administrator closes the session.</summary>
    public CancellationToken CloseRequested { get; } = slot.CloseRequested;

    /// <summary>Ends the session on the agent and records how long it lasted and how it ended.</summary>
    /// <param name="reason">E.g. "exited", "closed by the user", "idle"; never the session's content.</param>
    public async Task EndAsync(int? exitCode, string reason)
    {
        if (Interlocked.Exchange(ref ended, 1) != 0)
        {
            return;
        }

        try
        {
            await session.DisposeAsync();
        }
        finally
        {
            slot.Dispose();
        }

        var length = time.GetElapsedTime(openedAt);
        var details = exitCode is { } code ? $"{reason}, exit code {code}" : reason;
        await audit.RecordAsync(
            endedAction,
            AuditOutcome.Succeeded,
            target,
            $"{details}, after {length:hh\\:mm\\:ss}",
            CancellationToken.None);
    }
}

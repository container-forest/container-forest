using ContainerForest.Aggregator.Application.Agents;
using ContainerForest.Aggregator.Application.Live;
using ContainerForest.Aggregator.Application.Policies;
using ContainerForest.Aggregator.Domain.Policies;
using ContainerForest.Aggregator.Domain.Common;
using ContainerForest.Aggregator.Domain.Deployments;
using ContainerForest.Aggregator.Domain.Stacks;
using ContainerForest.Contracts.Agent;
using Google.Protobuf;
using Microsoft.Extensions.Options;
using ContainerState = ContainerForest.Aggregator.Application.Agents.ContainerState;
using LogStream = ContainerForest.Aggregator.Application.Agents.LogStream;
using ProtoContainerState = ContainerForest.Contracts.Agent.ContainerState;

namespace ContainerForest.Aggregator.Infrastructure.Agents;

/// <summary>
/// Adapter from <see cref="IAgentChannel"/> to the agent protocol. After a command that can change containers, open
/// panels are told to reload them, whether the command succeeded or not: a failed compose may have changed some.
/// </summary>
internal sealed partial class GrpcAgentChannel(
    AgentRegistry registry, TerminalBroker terminals, IOptions<AgentGatewayOptions> options, ILiveUpdates live)
    : IAgentChannel
{
    /// <summary>
    /// How long the aggregator waits for the agent's Terminal call after the agent has answered: it says hello on the
    /// call before it answers, but the call may still arrive a moment later.
    /// </summary>
    public static readonly TimeSpan TerminalClaimTimeout = TimeSpan.FromSeconds(10);

    public bool IsOnline(EnvironmentId environmentId) => registry.IsOnline(environmentId);

    public AgentTerminalSupport GetTerminalSupport(EnvironmentId environmentId) =>
        registry.TryGet(environmentId, out var session) ? session.TerminalSupport : AgentTerminalSupport.None;

    public void Disconnect(EnvironmentId environmentId, string reason) => registry.Close(environmentId, reason);

    public async Task<IReadOnlyList<ContainerSnapshot>> ListContainersAsync(
        EnvironmentId environmentId, CancellationToken cancellationToken)
    {
        var result = await SendAsync(
            environmentId, new ControllerMessage { ListContainers = new ListContainers() }, options.Value.CommandTimeout, cancellationToken);
        if (result.PayloadCase != CommandResult.PayloadOneofCase.Containers)
        {
            throw new AgentCommandFailedException(environmentId, AgentErrorKind.Internal, "Agent returned no container list.");
        }

        return result.Containers.Items.Select(ToSnapshot).ToList();
    }

    public Task StartContainerAsync(EnvironmentId environmentId, string containerId, CancellationToken cancellationToken) =>
        ChangeContainersAsync(environmentId, () => SendAsync(
            environmentId,
            new ControllerMessage { StartContainer = new StartContainer { ContainerId = containerId } },
            options.Value.CommandTimeout,
            cancellationToken));

    public Task StopContainerAsync(
        EnvironmentId environmentId, string containerId, TimeSpan stopTimeout, CancellationToken cancellationToken) =>
        ChangeContainersAsync(environmentId, () => SendAsync(
            environmentId,
            new ControllerMessage { StopContainer = new StopContainer { ContainerId = containerId, TimeoutSeconds = Seconds(stopTimeout) } },
            WaitFor(stopTimeout),
            cancellationToken));

    public Task RestartContainerAsync(
        EnvironmentId environmentId, string containerId, TimeSpan stopTimeout, CancellationToken cancellationToken) =>
        ChangeContainersAsync(environmentId, () => SendAsync(
            environmentId,
            new ControllerMessage { RestartContainer = new RestartContainer { ContainerId = containerId, TimeoutSeconds = Seconds(stopTimeout) } },
            WaitFor(stopTimeout),
            cancellationToken));

    public Task RemoveContainerAsync(EnvironmentId environmentId, string containerId, CancellationToken cancellationToken) =>
        ChangeContainersAsync(environmentId, () => SendAsync(
            environmentId,
            new ControllerMessage { RemoveContainer = new RemoveContainer { ContainerId = containerId } },
            options.Value.CommandTimeout,
            cancellationToken));

    public async Task<IReadOnlyList<HostStackFile>?> HashStackFilesAsync(
        EnvironmentId environmentId, StackName stackName, CancellationToken cancellationToken)
    {
        var result = await SendAsync(
            environmentId,
            new ControllerMessage { HashStackFiles = new HashStackFiles { StackName = stackName.Value } },
            options.Value.CommandTimeout,
            cancellationToken);
        if (result.PayloadCase != CommandResult.PayloadOneofCase.StackFileHashes)
        {
            throw new AgentCommandFailedException(environmentId, AgentErrorKind.Unsupported, "This agent version cannot check stack files.");
        }

        var hashes = result.StackFileHashes;
        return hashes.Deployed
            ? hashes.Files.Select(f => new HostStackFile(
                f.Path,
                f.State switch
                {
                    StackFileState.Present => HostFileState.Present,
                    StackFileState.Missing => HostFileState.Missing,
                    StackFileState.NotAFile => HostFileState.NotAFile,
                    _ => HostFileState.TooLarge,
                },
                f.BlobSha.Length > 0 ? f.BlobSha : null)).ToList()
            : null;
    }

    public async Task<ContainerInspection> InspectContainerAsync(
        EnvironmentId environmentId, string containerId, CancellationToken cancellationToken)
    {
        var result = await SendAsync(
            environmentId,
            new ControllerMessage { InspectContainer = new InspectContainer { ContainerId = containerId } },
            options.Value.CommandTimeout,
            cancellationToken);
        if (result.PayloadCase != CommandResult.PayloadOneofCase.ContainerDetails)
        {
            throw new AgentCommandFailedException(environmentId, AgentErrorKind.Unsupported, "This agent version cannot inspect containers.");
        }

        var d = result.ContainerDetails;
        return new ContainerInspection(
            d.Id,
            d.Image,
            d.ImageId,
            [.. d.Entrypoint],
            [.. d.Command],
            Empty(d.WorkingDir),
            Empty(d.User),
            Empty(d.Hostname),
            d.RestartPolicy is { Length: > 0 } policy ? policy : "no",
            d.RestartMaxRetries,
            d.RestartCount,
            Time(d.StartedUnixMs),
            Time(d.FinishedUnixMs),
            d.ExitCode,
            [.. d.Ports.Select(p => new ContainerPort(p.ContainerPort, p.Protocol, Empty(p.HostIp), Empty(p.HostPort)))],
            [.. d.Mounts.Select(m => new ContainerMountPoint(m.Type, Empty(m.Source), Empty(m.Name), m.Destination, m.ReadOnly))],
            d.Labels.ToDictionary(),
            [.. d.EnvNames],
            [.. d.Networks.Select(n => new ContainerNetwork(n.Name, Empty(n.IpAddress), [.. n.Aliases]))],
            d.Health is { } h
                ? new ContainerHealthCheck(
                    h.Status, h.FailingStreak, [.. h.Test], Time(h.LastCheckUnixMs),
                    h.LastCheckUnixMs > 0 ? h.LastExitCode : null, Empty(h.LastOutput))
                : null);

        static string? Empty(string value) => value.Length > 0 ? value : null;
        static DateTimeOffset? Time(long unixMs) => unixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(unixMs) : null;
    }

    public async Task<IReadOnlyList<UnmanagedStackSnapshot>> ListUnmanagedStacksAsync(
        EnvironmentId environmentId, CancellationToken cancellationToken)
    {
        var result = await SendAsync(
            environmentId, new ControllerMessage { ListUnmanagedStacks = new ListUnmanagedStacks() }, options.Value.CommandTimeout, cancellationToken);
        if (result.PayloadCase != CommandResult.PayloadOneofCase.UnmanagedStacks)
        {
            throw new AgentCommandFailedException(environmentId, AgentErrorKind.Unsupported, "This agent version has no unmanaged stacks.");
        }

        return result.UnmanagedStacks.Items
            .Select(s => new UnmanagedStackSnapshot(s.Name, s.Directory, [.. s.ConfigFiles], s.System, s.HasContainers))
            .ToList();
    }

    public Task ControlUnmanagedStackAsync(
        EnvironmentId environmentId,
        StackName stackName,
        UnmanagedStackAction action,
        TimeSpan stopTimeout,
        IReadOnlyList<RegistryLogin> registryLogins,
        Action<string> onProgress,
        CancellationToken cancellationToken)
    {
        var command = new ControlUnmanagedStack
        {
            StackName = stackName.Value,
            Operation = action switch
            {
                UnmanagedStackAction.Up => UnmanagedStackOperation.Up,
                UnmanagedStackAction.Pull => UnmanagedStackOperation.Pull,
                UnmanagedStackAction.Restart => UnmanagedStackOperation.Restart,
                UnmanagedStackAction.Down => UnmanagedStackOperation.Down,
                _ => throw new ArgumentOutOfRangeException(nameof(action), action, null),
            },
            TimeoutSeconds = Seconds(stopTimeout),
        };
        command.RegistryAuths.AddRange(registryLogins.Select(l => new RegistryAuth { Server = l.Server, Username = l.Username, Password = l.Password }));

        return ChangeContainersAsync(environmentId, () => SendAsync(
            environmentId,
            new ControllerMessage { ControlUnmanagedStack = command },
            options.Value.StackCommandTimeout,
            cancellationToken,
            onProgress));
    }

    public Task DeployStackAsync(
        EnvironmentId environmentId,
        StackBundle bundle,
        Action<string> onProgress,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var command = new DeployStack
        {
            StackName = bundle.StackName.Value,
            CommitSha = bundle.Commit.Value,
            Pull = bundle.Pull == ImagePullPolicy.Always ? PullPolicy.Always : PullPolicy.Missing,
            RestartOnFileChange = bundle.RestartOnFileChange,
            ExplicitEnvFile = bundle.ExplicitEnvFile,
        };
        command.VerifyPaths.AddRange(bundle.VerifyPaths);
        command.Files.AddRange(FilesOf(bundle));
        command.RegistryAuths.AddRange(bundle.RegistryLogins.Select(l => new RegistryAuth
        {
            Server = l.Server,
            Username = l.Username,
            Password = l.Password,
        }));

        return ChangeContainersAsync(
            environmentId, () => SendAsync(environmentId, new ControllerMessage { DeployStack = command }, timeout, cancellationToken, onProgress));
    }

    public async Task<RenderedCompose> RenderStackAsync(
        EnvironmentId environmentId, StackBundle bundle, Action<string> onProgress, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var command = new RenderStack { StackName = bundle.StackName.Value };
        command.Files.AddRange(FilesOf(bundle));
        var result = await SendAsync(environmentId, new ControllerMessage { RenderStack = command }, timeout, cancellationToken, onProgress);
        if (result.PayloadCase != CommandResult.PayloadOneofCase.RenderedStack)
        {
            // An agent that ignores the unknown command answers with an empty success.
            throw new AgentCommandFailedException(environmentId, AgentErrorKind.Unsupported, "This agent version cannot render stacks.");
        }

        var rendered = result.RenderedStack;
        return new RenderedCompose(
            rendered.ModelJson,
            rendered.StackDirectory,
            [.. rendered.AgentDirectories],
            [.. rendered.InspectedPaths.Select(p => new InspectedMount(p.Path, p.Unchecked ? null : p.Link))]);
    }

    private static IEnumerable<StackFile> FilesOf(StackBundle bundle) => bundle.Files.Select(f => new StackFile
    {
        Path = f.Path.Value,
        Content = ByteString.CopyFrom(f.Content),
        Mode = (uint)f.Mode,
        Secret = f.IsSecret,
    });

    public Task RestartStackAsync(
        EnvironmentId environmentId,
        StackName stackName,
        TimeSpan stopTimeout,
        Action<string> onProgress,
        CancellationToken cancellationToken) =>
        ChangeContainersAsync(environmentId, () => SendAsync(
            environmentId,
            new ControllerMessage { RestartStack = new RestartStack { StackName = stackName.Value, TimeoutSeconds = Seconds(stopTimeout) } },
            options.Value.StackCommandTimeout,
            cancellationToken,
            onProgress));

    public Task DownStackAsync(
        EnvironmentId environmentId,
        StackName stackName,
        TimeSpan stopTimeout,
        Action<string> onProgress,
        CancellationToken cancellationToken) =>
        ChangeContainersAsync(environmentId, () => SendAsync(
            environmentId,
            new ControllerMessage { DownStack = new DownStack { StackName = stackName.Value, TimeoutSeconds = Seconds(stopTimeout) } },
            options.Value.StackCommandTimeout,
            cancellationToken,
            onProgress));

    public async Task<IReadOnlyList<ContainerLogLine>> ReadContainerLogsAsync(
        EnvironmentId environmentId, string containerId, ContainerLogQuery query, CancellationToken cancellationToken)
    {
        var command = new StreamContainerLogs
        {
            ContainerId = containerId,
            TailLines = query.TailLines,
            Follow = false,
            SinceUnixMs = query.Since?.ToUnixTimeMilliseconds() ?? 0,
        };

        var tail = new ContainerLogTail(query.TailLines);
        await SendAsync(
            environmentId,
            new ControllerMessage { StreamContainerLogs = command },
            options.Value.CommandTimeout,
            cancellationToken,
            onLogs: tail.Add);
        return tail.ToList();
    }

    public async Task<ITerminalSession> OpenTerminalAsync(
        EnvironmentId environmentId, string containerId, TerminalRequest request, CancellationToken cancellationToken)
    {
        var pending = terminals.Register(environmentId);
        try
        {
            var command = new OpenTerminal
            {
                Kind = request.Kind == Application.Agents.TerminalKind.Attach
                    ? Contracts.Agent.TerminalKind.Attach
                    : Contracts.Agent.TerminalKind.Exec,
                ContainerId = containerId,
                Command = { request.Command },
                Tty = request.Tty,
                Stdin = request.Stdin,
                User = request.User,
                WorkingDir = request.WorkingDir,
                Cols = (uint)Math.Max(0, request.Cols),
                Rows = (uint)Math.Max(0, request.Rows),
                SessionId = pending.Id,
                SessionSecret = ByteString.CopyFrom(pending.Secret),
            };
            var started = await SendAsync(
                environmentId, new ControllerMessage { OpenTerminal = command }, options.Value.CommandTimeout, cancellationToken);
            var session = await pending.Claimed.Task.WaitAsync(TerminalClaimTimeout, cancellationToken);
            session.Tty = started.TerminalStarted?.Tty ?? false;
            return session;
        }
        catch (TimeoutException)
        {
            Abandon(pending);
            throw new AgentTimeoutException(environmentId, TerminalClaimTimeout);
        }
        catch
        {
            Abandon(pending);
            throw;
        }
    }

    public async Task<IContainerLogFollow> FollowContainerLogsAsync(
        EnvironmentId environmentId, string containerId, ContainerLogQuery query, CancellationToken cancellationToken)
    {
        var command = new StreamContainerLogs
        {
            ContainerId = containerId,
            TailLines = query.TailLines,
            Follow = true,
            SinceUnixMs = query.Since?.ToUnixTimeMilliseconds() ?? 0,
        };

        var follow = new ContainerLogFollow();

        // No time limit: the follow lasts until the reader disposes it, the container stops or the agent goes away.
        follow.Start(() => SendAsync(
            environmentId,
            new ControllerMessage { StreamContainerLogs = command },
            Timeout.InfiniteTimeSpan,
            follow.Stopping,
            onLogs: follow.Add));

        try
        {
            // Opening the log is one Docker request: the ordinary command budget applies to it.
            await Task.WhenAny(follow.Opened, follow.Completion).WaitAsync(options.Value.CommandTimeout, cancellationToken);
            if (!follow.Opened.IsCompletedSuccessfully)
            {
                // An error (or an old agent's Unsupported) is thrown here; a follow that ended at once is still a follow.
                await follow.Completion;
            }

            return follow;
        }
        catch (TimeoutException)
        {
            await follow.DisposeAsync();
            throw new AgentTimeoutException(environmentId, options.Value.CommandTimeout);
        }
        catch
        {
            await follow.DisposeAsync();
            throw;
        }
    }

    // Forgetting first: a call that claims the session after this is refused, so nothing is left running unowned.
    private void Abandon(PendingTerminal pending)
    {
        terminals.Forget(pending);
        if (pending.Claimed.Task.IsCompletedSuccessfully)
        {
            _ = pending.Claimed.Task.Result.DisposeAsync().AsTask();
        }
    }

    private async Task ChangeContainersAsync(EnvironmentId environmentId, Func<Task<CommandResult>> send)
    {
        try
        {
            await send();
        }
        catch (AgentOfflineException)
        {
            // Nothing reached the host.
            throw;
        }
        catch
        {
            await live.ContainersChangedAsync(environmentId);
            throw;
        }

        await live.ContainersChangedAsync(environmentId);
    }

    // Docker may wait the whole stop timeout before killing the process; the answer comes after that.
    private TimeSpan WaitFor(TimeSpan stopTimeout) => options.Value.CommandTimeout + stopTimeout;

    private static int Seconds(TimeSpan timeout) => (int)Math.Ceiling(timeout.TotalSeconds);

    private async Task<CommandResult> SendAsync(
        EnvironmentId environmentId,
        ControllerMessage command,
        TimeSpan timeout,
        CancellationToken cancellationToken,
        Action<string>? onProgress = null,
        Action<LogBatch>? onLogs = null)
    {
        if (!registry.TryGet(environmentId, out var session))
        {
            throw new AgentOfflineException(environmentId);
        }

        var result = await session.RequestAsync(command, timeout, cancellationToken, onProgress, onLogs);
        if (result.Error is { } error)
        {
            throw new AgentCommandFailedException(environmentId, ToErrorKind(error.Code), error.Message);
        }

        return result;
    }

    private static ContainerSnapshot ToSnapshot(ContainerInfo info) => new(
        info.Id,
        info.Name,
        ToState(info.State),
        info.Image,
        NullIfEmpty(info.StackName),
        NullIfEmpty(info.ServiceName),
        info.StatusText,
        info.CreatedUnixMs > 0 ? DateTimeOffset.FromUnixTimeMilliseconds(info.CreatedUnixMs) : null,
        info.System,
        info.Completed,
        NullIfEmpty(info.Component),
        NullIfEmpty(info.ImageRevision),
        NullIfEmpty(info.ImageVersion));

    private static ContainerState ToState(ProtoContainerState state) => state switch
    {
        ProtoContainerState.Created => ContainerState.Created,
        ProtoContainerState.Running => ContainerState.Running,
        ProtoContainerState.Paused => ContainerState.Paused,
        ProtoContainerState.Restarting => ContainerState.Restarting,
        ProtoContainerState.Removing => ContainerState.Removing,
        ProtoContainerState.Exited => ContainerState.Exited,
        ProtoContainerState.Dead => ContainerState.Dead,
        _ => ContainerState.Unknown,
    };

    private static AgentErrorKind ToErrorKind(ErrorCode code) => code switch
    {
        ErrorCode.InvalidArgument => AgentErrorKind.InvalidArgument,
        ErrorCode.NotFound => AgentErrorKind.NotFound,
        ErrorCode.DockerUnavailable => AgentErrorKind.DockerUnavailable,
        ErrorCode.CommandFailed => AgentErrorKind.CommandFailed,
        ErrorCode.Timeout => AgentErrorKind.Timeout,
        ErrorCode.Cancelled => AgentErrorKind.Cancelled,
        ErrorCode.Busy => AgentErrorKind.Busy,
        ErrorCode.Internal => AgentErrorKind.Internal,
        ErrorCode.Unsupported => AgentErrorKind.Unsupported,
        _ => AgentErrorKind.Unknown,
    };

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;
}

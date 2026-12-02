using Docker.DotNet;
using Docker.DotNet.Models;

namespace ContainerForest.Agent.Docker;

public sealed partial class DockerDotNetGateway
{
    public Task<string> CreateExecAsync(string containerId, ExecSpec spec, CancellationToken cancellationToken) =>
        CallAsync(
            containerId,
            RequestTimeout,
            async ct =>
            {
                var created = await client.Exec.CreateContainerExecAsync(
                    containerId,
                    new ContainerExecCreateParameters
                    {
                        Cmd = [.. spec.Command],
                        TTY = spec.Tty,
                        AttachStdin = spec.Stdin,
                        AttachStdout = true,
                        AttachStderr = true,
                        User = spec.User,
                        WorkingDir = spec.WorkingDir,

                        // ADR-0022: never privileged, whatever the aggregator asks.
                        Privileged = false,
                    },
                    ct);
                return created.ID;
            },
            cancellationToken);

    public async Task<ITerminalStream> StartExecAsync(string execId, bool tty, CancellationToken cancellationToken)
    {
        var stream = await CallAsync(
            containerId: null,
            RequestTimeout,
            ct => client.Exec.StartContainerExecAsync(execId, new ContainerExecStartParameters { TTY = tty, Detach = false }, ct),
            cancellationToken);
        return new MultiplexedTerminalStream(stream);
    }

    public Task ResizeExecAsync(string execId, int cols, int rows, CancellationToken cancellationToken) =>
        CallAsync(
            containerId: null,
            RequestTimeout,
            async ct =>
            {
                await client.Exec.ResizeExecTtyAsync(
                    execId, new ContainerResizeParameters { Width = cols, Height = rows }, ct);
                return true;
            },
            cancellationToken);

    public Task<int?> GetExecExitCodeAsync(string execId, CancellationToken cancellationToken) =>
        CallAsync<int?>(
            containerId: null,
            RequestTimeout,
            async ct =>
            {
                var exec = await client.Exec.InspectContainerExecAsync(execId, ct);
                return exec.Running || exec.ExitCode is not { } code ? null : (int)code;
            },
            cancellationToken);

    private sealed class MultiplexedTerminalStream(MultiplexedStream stream) : ITerminalStream
    {
        public async Task<TerminalChunk?> ReadAsync(byte[] buffer, CancellationToken cancellationToken)
        {
            var read = await stream.ReadOutputAsync(buffer, 0, buffer.Length, cancellationToken);
            return read.EOF ? null : new TerminalChunk(read.Count, read.Target == MultiplexedStream.TargetStream.StandardError);
        }

        public Task WriteAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken) =>
            stream.WriteAsync(data.ToArray(), 0, data.Length, cancellationToken);

        // Over a Unix socket or a pipe that can half-close; otherwise the process keeps its stdin until hang-up.
        public void CloseInput() => stream.CloseWrite();

        public void Dispose() => stream.Dispose();
    }
}

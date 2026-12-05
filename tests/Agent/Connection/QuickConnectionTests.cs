using ContainerForest.Agent.Commands;
using ContainerForest.Agent.Configuration;
using ContainerForest.Agent.Connection;
using ContainerForest.Agent.Enrollment;
using ContainerForest.Agent.Metrics;
using ContainerForest.Agent.Platform;
using ContainerForest.Agent.Terminals;
using ContainerForest.Contracts.Agent;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace ContainerForest.Agent.Tests.Connection;

/// <summary>AgentWorker with quick connections against real HTTP/2 connections (<see cref="ScriptedAggregator"/>).</summary>
public sealed class QuickConnectionTests : IAsyncLifetime
{
    // Below ConnectionOptions.MinSessionLifetime: the worker reads options without validation, which keeps the test short.
    private static readonly TimeSpan Lifetime = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private readonly FakeDockerGateway docker = new();
    private readonly string dataDirectory = Directory.CreateTempSubdirectory("cf-agent-quick-").FullName;
    private ScriptedAggregator aggregator = null!;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => aggregator = await ScriptedAggregator.StartAsync(Ct);

    public async ValueTask DisposeAsync()
    {
        await aggregator.DisposeAsync();
        Directory.Delete(dataDirectory, recursive: true);
    }

    [Fact]
    public async Task Each_session_gets_a_fresh_connection_and_the_next_one_connects_before_the_old_one_closes()
    {
        var worker = await CreateWorkerAsync(Lifetime);
        await worker.StartAsync(Ct);

        var first = await NextCallAsync();
        var second = await NextCallAsync();
        var third = await NextCallAsync();
        await second.Closed.Task.WaitAsync(Patience, Ct);
        await worker.StopAsync(Ct);

        Assert.Equal(3, new[] { first.ConnectionId, second.ConnectionId, third.ConnectionId }.Distinct().Count());
        Assert.True(first.Closed.Task.IsCompleted);
        Assert.Equal(2, aggregator.MaxOpen);
        await third.Closed.Task.WaitAsync(Patience, Ct);
    }

    [Fact]
    public async Task A_running_command_holds_the_session_until_it_ends()
    {
        docker.StopGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = await CreateWorkerAsync(Lifetime);
        await worker.StartAsync(Ct);

        var first = await NextCallAsync();
        first.Outgoing.Writer.TryWrite(new ControllerMessage
        {
            RequestId = "r1",
            RestartContainer = new RestartContainer { ContainerId = "c1", TimeoutSeconds = 300 },
        });
        await Task.Delay(Lifetime * 4, Ct);
        Assert.Single(aggregator.Calls);

        docker.StopGate.SetResult();
        var result = await NextResultAsync(first);
        Assert.Equal("r1", result.RequestId);
        Assert.Null(result.Error);

        var second = await NextCallAsync();
        Assert.NotEqual(first.ConnectionId, second.ConnectionId);
        await first.Closed.Task.WaitAsync(Patience, Ct);
        await worker.StopAsync(Ct);
    }

    [Fact]
    public async Task Without_quick_connections_the_session_stays()
    {
        var worker = await CreateWorkerAsync(TimeSpan.Zero);
        await worker.StartAsync(Ct);

        await NextCallAsync();
        await Task.Delay(Lifetime * 4, Ct);
        await worker.StopAsync(Ct);

        Assert.Single(aggregator.Calls);
    }

    private async Task<ScriptedAggregator.ConnectCall> NextCallAsync() =>
        await aggregator.Arrivals.Reader.ReadAsync(Ct).AsTask().WaitAsync(Patience, Ct);

    private static async Task<CommandResult> NextResultAsync(ScriptedAggregator.ConnectCall call)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(Patience);
        await foreach (var message in call.Received.Reader.ReadAllAsync(timeout.Token))
        {
            if (message.Result is { } result)
            {
                return result;
            }
        }

        throw new InvalidOperationException("The session ended without a result.");
    }

    private async Task<AgentWorker> CreateWorkerAsync(TimeSpan sessionLifetime)
    {
        var options = Options.Create(new AgentOptions
        {
            ControllerUrl = aggregator.Url,
            DataDirectory = dataDirectory,
            HeartbeatInterval = TimeSpan.FromMinutes(1),
            MetricsInterval = TimeSpan.Zero,
            Connection = new ConnectionOptions { SessionLifetime = sessionLifetime },
        });
        var credentialStore = new CredentialStore(options);
        await credentialStore.SaveAsync(new AgentCredentials("0199a8f0-0000-7000-8000-000000000001", "s3cret"), Ct);

        var dispatcher = new CommandDispatcher(
            [new RestartContainerHandler(docker, NullLogger<RestartContainerHandler>.Instance)],
            NullLogger<CommandDispatcher>.Instance);
        var terminals = new TerminalConnector();
        var metricsCollector = new MetricsCollector(
            new FakeMetricsGateway(), options, TimeProvider.System, NullLogger<MetricsCollector>.Instance);
        var runner = new AgentSessionRunner(
            dispatcher,
            new ContainerEventForwarder(docker, TimeProvider.System, NullLogger<ContainerEventForwarder>.Instance),
            metricsCollector,
            new MetricsForwarder(metricsCollector, options, TimeProvider.System, NullLogger<MetricsForwarder>.Instance),
            terminals,
            docker,
            new StubBootIds(),
            options,
            TimeProvider.System,
            NullLogger<AgentSessionRunner>.Instance);
        return new AgentWorker(
            new AgentEnroller(credentialStore, options, NullLogger<AgentEnroller>.Instance),
            credentialStore,
            runner,
            new AgentChannelFactory(options),
            dispatcher,
            terminals,
            options,
            new ApplicationLifetime(NullLogger<ApplicationLifetime>.Instance),
            TimeProvider.System,
            NullLogger<AgentWorker>.Instance);
    }

    private sealed class StubBootIds : IBootIdProvider
    {
        public string GetBootId() => "boot-42";
    }
}

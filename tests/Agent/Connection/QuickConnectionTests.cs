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

    [Fact]
    public async Task Capped_sessions_say_hello_with_their_link_and_a_budget_for_the_aggregator()
    {
        var worker = await CreateWorkerAsync(new ConnectionOptions { SessionBytes = 12_000 });
        await worker.StartAsync(Ct);

        var first = await NextCallAsync();
        first.Outgoing.Writer.TryWrite(new ControllerMessage { SessionFull = new SessionFull() });
        var second = await NextCallAsync();
        await first.Closed.Task.WaitAsync(Patience, Ct);
        await worker.StopAsync(Ct);

        Assert.NotEqual(first.ConnectionId, second.ConnectionId);
        Assert.Equal(32, first.Hello.LinkId.Length);
        Assert.Equal(first.Hello.LinkId, second.Hello.LinkId);
        Assert.InRange(first.Hello.DownstreamBudgetBytes, 1024u, 12_000u);
        Assert.True(first.Hello.LinkAcks);
        Assert.Equal(0ul, first.Hello.LinkAcked);
    }

    [Fact]
    public async Task A_result_its_session_lost_goes_again_on_the_next()
    {
        var worker = await CreateWorkerAsync(new ConnectionOptions { SessionBytes = 12_000 });
        await worker.StartAsync(Ct);

        var first = await NextCallAsync();
        first.Outgoing.Writer.TryWrite(new ControllerMessage { LinkAck = new LinkAck { Received = 0 } });
        first.Outgoing.Writer.TryWrite(new ControllerMessage
        {
            RequestId = "r1",
            RestartContainer = new RestartContainer { ContainerId = "c1", TimeoutSeconds = 1 },
        });
        var lost = await NextMessageAsync(first, m => m.Result is not null);

        // As if the connection had frozen: the aggregator never acknowledges it, and the session makes way.
        first.Outgoing.Writer.TryWrite(new ControllerMessage { SessionFull = new SessionFull() });
        var second = await NextCallAsync();
        var again = await NextMessageAsync(second, m => m.Result is not null);
        await worker.StopAsync(Ct);

        Assert.Equal("r1", again.Result.RequestId);
        Assert.True(again.LinkSeq > 0);
        Assert.Equal(lost.LinkSeq, again.LinkSeq);
        Assert.True(second.Hello.LinkAcked < again.LinkSeq);
    }

    [Fact]
    public async Task A_command_the_lost_link_cancelled_reports_it_on_the_next_session()
    {
        docker.StopGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = await CreateWorkerAsync(new ConnectionOptions { SessionBytes = 12_000 });
        await worker.StartAsync(Ct);

        var first = await NextCallAsync();
        first.Outgoing.Writer.TryWrite(new ControllerMessage
        {
            RequestId = "r1",
            RestartContainer = new RestartContainer { ContainerId = "c1", TimeoutSeconds = 300 },
        });
        await docker.StopStarted.Task.WaitAsync(Patience, Ct);
        await first.Aborting.CancelAsync();

        var second = await NextCallAsync();
        var result = await NextResultAsync(second);
        await worker.StopAsync(Ct);

        Assert.True(first.Hello.LinkReportsLost);
        Assert.Equal("r1", result.RequestId);
        Assert.Equal(ErrorCode.Cancelled, result.Error.Code);
        Assert.Equal(AgentSessionRunner.LostConnectionMessage, result.Error.Message);
    }

    [Fact]
    public async Task A_stalled_session_is_cancelled_only_once_the_aggregator_acknowledges_the_next()
    {
        // A budget no session spends in the test: only the stall makes it rotate.
        var worker = await CreateWorkerAsync(new ConnectionOptions { SessionBytes = 1_000_000 });
        await worker.StartAsync(Ct);

        var first = await NextCallAsync();
        first.Outgoing.Writer.TryWrite(new ControllerMessage { LinkAck = new LinkAck { Received = 0 } });
        first.Outgoing.Writer.TryWrite(new ControllerMessage
        {
            RequestId = "r1",
            RestartContainer = new RestartContainer { ContainerId = "c1", TimeoutSeconds = 1 },
        });
        var result = await NextMessageAsync(first, m => m.Result is not null);

        // The result is never acknowledged: after StallTimeout the session counts as stalled and the next one connects.
        var second = await aggregator.Arrivals.Reader.ReadAsync(Ct).AsTask().WaitAsync(AgentLink.StallTimeout + Patience, Ct);
        await Task.Delay(TimeSpan.FromMilliseconds(500), Ct);
        Assert.False(first.Closed.Task.IsCompleted, "The stalled session ended before the aggregator had the next one.");

        second.Outgoing.Writer.TryWrite(new ControllerMessage { LinkAck = new LinkAck { Received = 0 } });
        await first.Closed.Task.WaitAsync(Patience, Ct);
        var again = await NextMessageAsync(second, m => m.Result is not null);
        await worker.StopAsync(Ct);

        Assert.Equal(result.LinkSeq, again.LinkSeq);
    }

    [Fact]
    public async Task A_command_carries_on_over_a_capped_rotation_and_answers_on_the_next_session()
    {
        docker.StopGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var worker = await CreateWorkerAsync(new ConnectionOptions { SessionBytes = 12_000 });
        await worker.StartAsync(Ct);

        var first = await NextCallAsync();
        first.Outgoing.Writer.TryWrite(new ControllerMessage
        {
            RequestId = "r1",
            RestartContainer = new RestartContainer { ContainerId = "c1", TimeoutSeconds = 300 },
        });
        await docker.StopStarted.Task.WaitAsync(Patience, Ct);
        first.Outgoing.Writer.TryWrite(new ControllerMessage { SessionFull = new SessionFull() });

        // Unlike a rotation by time, a full session makes way at once, with the command still running.
        var second = await NextCallAsync();
        await first.Closed.Task.WaitAsync(Patience, Ct);
        docker.StopGate.SetResult();
        var result = await NextResultAsync(second);
        await worker.StopAsync(Ct);

        Assert.Equal("r1", result.RequestId);
        Assert.Null(result.Error);
    }

    [Fact]
    public async Task A_command_in_fragments_is_joined_and_run()
    {
        var worker = await CreateWorkerAsync(new ConnectionOptions { SessionBytes = 12_000 });
        await worker.StartAsync(Ct);
        var call = await NextCallAsync();

        var command = new ControllerMessage
        {
            RequestId = "r2",
            RestartContainer = new RestartContainer { ContainerId = new string('c', 600), TimeoutSeconds = 1 },
        };
        foreach (var piece in new FragmentSplitter().Split(command, 100)!)
        {
            call.Outgoing.Writer.TryWrite(new ControllerMessage { Fragment = piece });
        }

        var result = await NextResultAsync(call);
        await worker.StopAsync(Ct);

        Assert.Equal("r2", result.RequestId);
    }

    [Fact]
    public async Task A_capped_agent_sends_resource_usage()
    {
        var worker = await CreateWorkerAsync(new ConnectionOptions { SessionBytes = 12_000 }, metricsInterval: TimeSpan.FromSeconds(1));
        await worker.StartAsync(Ct);
        var call = await NextCallAsync();

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(Patience);
        MetricsSample? sample = null;
        await foreach (var message in call.Received.Reader.ReadAllAsync(timeout.Token))
        {
            if (message.Metrics is { } metrics)
            {
                sample = metrics;
                break;
            }
        }

        await worker.StopAsync(Ct);
        Assert.NotNull(sample);
        Assert.NotEqual(MetricsSource.Unspecified, call.Hello.MetricsSource);
    }

    [Fact]
    public async Task Capped_sessions_move_to_a_fresh_connection_before_their_bytes_run_out()
    {
        // Cleartext HTTP/2 costs little per connection; 3000 bytes still fit only some twenty results each.
        var worker = await CreateWorkerAsync(new ConnectionOptions { SessionBytes = 3000 });
        await worker.StartAsync(Ct);
        var first = await NextCallAsync();

        var answered = new HashSet<string>();
        for (var i = 0; i < 60; i++)
        {
            var newest = aggregator.Calls.Last();
            newest.Outgoing.Writer.TryWrite(new ControllerMessage
            {
                RequestId = $"r{i}",
                RestartContainer = new RestartContainer { ContainerId = "c1", TimeoutSeconds = 1 },
            });
            await Task.Delay(50, Ct);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(Patience);
        while (answered.Count < 60)
        {
            foreach (var call in aggregator.Calls)
            {
                while (call.Received.Reader.TryRead(out var message))
                {
                    if (message.Result is { } result)
                    {
                        answered.Add(result.RequestId);
                    }
                }
            }

            await Task.Delay(20, timeout.Token);
        }

        await worker.StopAsync(Ct);
        Assert.True(aggregator.Calls.Count > 2, $"{aggregator.Calls.Count} sessions");
        Assert.Equal(aggregator.Calls.Count, aggregator.Calls.Select(c => c.ConnectionId).Distinct().Count());
        Assert.Single(aggregator.Calls.Select(c => c.Hello.LinkId).Distinct());
    }

    [Fact]
    public async Task A_failed_connection_after_many_good_rotations_is_retried_at_once()
    {
        // Every other attempt fails. Without a reset after each good session the waits would double: 1, 2, 4, 8 s ...
        var attempt = 0;
        aggregator.Refuse = () => Interlocked.Increment(ref attempt) % 2 == 0;
        var worker = await CreateWorkerAsync(Lifetime);
        await worker.StartAsync(Ct);

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(Patience);
        while (aggregator.Refused < 6)
        {
            await Task.Delay(50, timeout.Token);
        }

        await worker.StopAsync(Ct);
        Assert.True(aggregator.Calls.Count >= 6, $"{aggregator.Calls.Count} sessions");
    }

    private async Task<ScriptedAggregator.ConnectCall> NextCallAsync() =>
        await aggregator.Arrivals.Reader.ReadAsync(Ct).AsTask().WaitAsync(Patience, Ct);

    private static async Task<AgentMessage> NextMessageAsync(ScriptedAggregator.ConnectCall call, Func<AgentMessage, bool> match)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        timeout.CancelAfter(Patience);
        await foreach (var message in call.Received.Reader.ReadAllAsync(timeout.Token))
        {
            if (match(message))
            {
                return message;
            }
        }

        throw new InvalidOperationException("The session ended without the message.");
    }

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

    private Task<AgentWorker> CreateWorkerAsync(TimeSpan sessionLifetime) =>
        CreateWorkerAsync(new ConnectionOptions { SessionLifetime = sessionLifetime });

    private async Task<AgentWorker> CreateWorkerAsync(ConnectionOptions connection, TimeSpan? metricsInterval = null)
    {
        var options = Options.Create(new AgentOptions
        {
            ControllerUrl = aggregator.Url,
            DataDirectory = dataDirectory,
            HeartbeatInterval = TimeSpan.FromMinutes(1),
            MetricsInterval = metricsInterval ?? TimeSpan.Zero,
            Connection = connection,
        });
        var credentialStore = new CredentialStore(options);
        await credentialStore.SaveAsync(new AgentCredentials("0199a8f0-0000-7000-8000-000000000001", "s3cret"), Ct);

        var dispatcher = new CommandDispatcher(
            [new RestartContainerHandler(docker, NullLogger<RestartContainerHandler>.Instance)],
            NullLogger<CommandDispatcher>.Instance);
        var terminals = new TerminalConnector();
        var metricsCollector = new MetricsCollector(
            new FakeMetricsGateway(), options, TimeProvider.System, NullLogger<MetricsCollector>.Instance);
        var events = new ContainerEventForwarder(docker, TimeProvider.System, NullLogger<ContainerEventForwarder>.Instance);
        var metrics = new MetricsForwarder(metricsCollector, options, TimeProvider.System, NullLogger<MetricsForwarder>.Instance);
        var runner = new AgentSessionRunner(
            dispatcher,
            events,
            metricsCollector,
            metrics,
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
            events,
            metrics,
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

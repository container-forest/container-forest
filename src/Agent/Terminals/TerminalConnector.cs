using ContainerForest.Agent.Connection;
using ContainerForest.Agent.Enrollment;
using ContainerForest.Contracts.Agent;
using Grpc.Core;

namespace ContainerForest.Agent.Terminals;

/// <summary>
/// Knows the current connection to the aggregator, so a command handler can open a Terminal call with the agent's
/// credentials. <see cref="AgentSessionRunner"/> registers each Connect session here while it lives.
/// </summary>
public sealed class TerminalConnector : ITerminalLink
{
    private Connection? current;
    private AgentLink? link;
    private int openCalls;

    /// <summary>Terminal calls opened and not yet disposed. Quick connections don't retire a session while one is open.</summary>
    public int OpenCalls => Volatile.Read(ref openCalls);

    /// <summary>Registers a Connect session; disposing the result forgets it.</summary>
    public IDisposable Register(AgentGateway.AgentGatewayClient gateway, AgentCredentials credentials, CancellationToken session)
    {
        var connection = new Connection(gateway, credentials, session);
        Volatile.Write(ref current, connection);
        return new Registration(this, connection);
    }

    /// <summary>
    /// Capped connections (ADR-0023): terminals go on the link while it lives, since a Terminal call would share a
    /// capped connection. Disposing the result goes back to Terminal calls.
    /// </summary>
    public IDisposable UseLink(AgentLink agentLink)
    {
        Volatile.Write(ref link, agentLink);
        return new LinkRegistration(this, agentLink);
    }

    public TerminalCallHandle Open(string sessionId)
    {
        if (Volatile.Read(ref link) is { } agentLink)
        {
            return agentLink.OpenTerminal(sessionId);
        }

        var connection = Volatile.Read(ref current)
            ?? throw new InvalidOperationException("The agent is not connected to the aggregator.");
        var call = connection.Gateway.Terminal(
            new Metadata
            {
                { AgentSessionRunner.AgentIdHeader, connection.Credentials.AgentId },
                { AgentSessionRunner.AgentSecretHeader, connection.Credentials.AgentSecret },
            },
            cancellationToken: connection.Session);
        Interlocked.Increment(ref openCalls);
        return new TerminalCallHandle(new GrpcTerminalCall(this, call), connection.Session);
    }

    private sealed record Connection(AgentGateway.AgentGatewayClient Gateway, AgentCredentials Credentials, CancellationToken Session);

    private sealed class Registration(TerminalConnector owner, Connection connection) : IDisposable
    {
        public void Dispose() => Interlocked.CompareExchange(ref owner.current, null, connection);
    }

    private sealed class LinkRegistration(TerminalConnector owner, AgentLink agentLink) : IDisposable
    {
        public void Dispose() => Interlocked.CompareExchange(ref owner.link, null, agentLink);
    }

    private sealed class GrpcTerminalCall(TerminalConnector owner, AsyncDuplexStreamingCall<TerminalUp, TerminalDown> call) : ITerminalCall
    {
        public Task SendAsync(TerminalUp message, CancellationToken cancellationToken) =>
            call.RequestStream.WriteAsync(message, cancellationToken);

        public Task CompleteAsync() => call.RequestStream.CompleteAsync();

        public IAsyncEnumerable<TerminalDown> ReadAllAsync(CancellationToken cancellationToken) =>
            call.ResponseStream.ReadAllAsync(cancellationToken);

        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                Interlocked.Decrement(ref owner.openCalls);
                call.Dispose();
            }
        }
    }
}

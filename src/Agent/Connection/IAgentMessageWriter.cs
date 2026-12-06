using ContainerForest.Contracts.Agent;

namespace ContainerForest.Agent.Connection;

/// <summary>Where messages to the aggregator go: one session's stream, or the link over all of them (ADR-0023).</summary>
public interface IAgentMessageWriter
{
    Task WriteAsync(AgentMessage message, CancellationToken cancellationToken);
}

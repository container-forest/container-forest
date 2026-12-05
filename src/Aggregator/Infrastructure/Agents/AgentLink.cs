using System.Collections.Concurrent;
using ContainerForest.Contracts.Agent;

namespace ContainerForest.Aggregator.Infrastructure.Agents;

/// <summary>
/// What the sessions of one agent process share (ADR-0023): the requests waiting for results and the fragments in
/// flight. A session whose Hello names the link of the environment's current session takes it over, so a request sent
/// on one session can get its result on the next. An agent without a link id gets a link of its own per session.
/// </summary>
public sealed class AgentLink(string id)
{
    /// <summary>The largest message the agent may send in fragments, as gRPC's default for a whole one.</summary>
    public const int MaxFragmentedMessageBytes = 4 * 1024 * 1024;

    /// <summary>Empty for an agent without links.</summary>
    public string Id { get; } = id;

    internal ConcurrentDictionary<string, PendingRequest> Pending { get; } = new();

    /// <summary>Joins the agent's fragments, whichever session of the link they come on.</summary>
    public FragmentAssembler<AgentMessage> Incoming { get; } = new(AgentMessage.Parser, MaxFragmentedMessageBytes);

    /// <summary>Cuts the aggregator's messages to the agent, numbering them across the link's sessions.</summary>
    public FragmentSplitter Outgoing { get; } = new();

    internal sealed record PendingRequest(
        TaskCompletionSource<CommandResult> Completion, Action<string>? OnProgress, Action<LogBatch>? OnLogs);
}

using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using ContainerForest.Aggregator.Domain.Common;
using Microsoft.Extensions.Logging;

namespace ContainerForest.Aggregator.Infrastructure.Agents;

/// <summary>Live sessions, at most one per environment.</summary>
public sealed class AgentRegistry(ILogger<AgentRegistry> logger)
{
    private readonly ConcurrentDictionary<EnvironmentId, AgentSession> sessions = new();

    /// <summary>
    /// Registers a new session; the newest connection wins. An existing session of the same link (ADR-0023) is handed
    /// over to the new one, any other existing session of the agent is closed.
    /// </summary>
    public void Open(AgentSession session)
    {
        while (true)
        {
            if (sessions.TryGetValue(session.EnvironmentId, out var existing))
            {
                var sameLink = session.LinkId.Length > 0 && existing.LinkId == session.LinkId;
                if (sameLink)
                {
                    // Before the swap, so nothing reaches the new session without the link's requests.
                    session.TakeOver(existing);
                }

                if (sessions.TryUpdate(session.EnvironmentId, session, existing))
                {
                    if (sameLink)
                    {
                        logger.LogDebug(
                            "Environment {EnvironmentId} moved from session {PreviousSessionId} to {SessionId} of the same link",
                            session.EnvironmentId, existing.SessionId, session.SessionId);
                        return;
                    }

                    logger.LogWarning(
                        "Environment {EnvironmentId} connected again; closing the previous session {SessionId}",
                        session.EnvironmentId, existing.SessionId);
                    existing.Close("replaced by a new connection");
                    return;
                }
            }
            else if (sessions.TryAdd(session.EnvironmentId, session))
            {
                return;
            }
        }
    }

    /// <summary>
    /// Closes the session and unregisters it. Returns false when a newer session had already replaced it,
    /// so the caller must not record a disconnect for the environment.
    /// </summary>
    public bool Remove(AgentSession session, string reason)
    {
        session.Close(reason);
        return sessions.TryRemove(KeyValuePair.Create(session.EnvironmentId, session));
    }

    /// <summary>
    /// Closes the environment's session, if any. It stays registered until its Connect call ends and removes it,
    /// which records the disconnect as for any other lost connection.
    /// </summary>
    public void Close(EnvironmentId environmentId, string reason)
    {
        if (sessions.TryGetValue(environmentId, out var session))
        {
            session.Close(reason);
        }
    }

    /// <summary>
    /// The environment's live session. <see cref="Open"/> hands the old session of a link over before it registers the
    /// new one: in between, the registered session is handed over, and the link's newest session is the live one.
    /// </summary>
    public bool TryGet(EnvironmentId environmentId, [NotNullWhen(true)] out AgentSession? session)
    {
        if (!sessions.TryGetValue(environmentId, out var registered))
        {
            session = null;
            return false;
        }

        session = registered.IsHandedOver ? registered.Link.Current : registered;
        return session is not null && !session.IsClosed;
    }

    public bool IsOnline(EnvironmentId environmentId) => TryGet(environmentId, out _);
}

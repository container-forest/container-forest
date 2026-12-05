# ADR-0023. Capped connections: sessions of one link, a byte budget per connection, fragments

- Status: accepted
- Date: 2026-12-05

## Context

Some networks freeze a TCP connection to certain destinations once a few KB have gone through it: every connection from one host to the aggregator stopped after 16-24 KB, in either direction, whatever its age, while new connections kept working. Quick connections (`Agent:Connection:SessionLifetime`, v0.15) replace the session by time, which doesn't help: the TLS handshake, Hello and one container list already pass the limit, and a deployment bundle or a long command output alone is larger than it.

So no TCP connection may carry more than a part of the limit, and no message may need more than a part of one connection. Moving the aggregator or putting a relay in front of it was not an option.

Options considered:

1. **Rotate by bytes only**, with the current protocol. A command that is running when its session is replaced loses its result (the aggregator fails requests of a replaced session), and a message larger than a connection's budget can never be sent. Rejected.
2. **A generic TCP-over-short-HTTP tunnel** next to the agent and the aggregator (for example Xray's XHTTP). An extra component on both ends whose streaming download still runs into the cap. Rejected.
3. **Sessions of one link, a budget per connection and fragments, in the agent protocol** (chosen).

## Decision

1. **A link** is one agent process. The agent sends a random `link_id` in every `Hello`. A new session with the link of the environment's current session takes it over (`AgentSession.TakeOver`): the requests waiting for results and the fragments in flight belong to the link, not to a session, so a result may come on another session than its command. The old session keeps delivering what the agent still sends on it until the agent ends it. An agent without a link id is treated as before: the new session closes the old one.
2. **The agent counts the bytes on the wire** (TLS, HTTP/2 framing and pings included) with a counting stream under the connection (`SocketsHttpHandler.ConnectCallback`). Before a session's connection has carried `Agent:Connection:SessionBytes` in both directions together, the agent opens the next session on a fresh connection and ends the old one gracefully: it closes its side of the call, and the aggregator ends the call after reading everything. Commands, container events and resource usage run on the link, so a deployment carries on while the sessions change under it. Only a session that breaks by itself cancels the link's commands, as a lost connection did before.
3. **The aggregator has a budget too.** The agent gives it in `Hello` (`downstream_budget_bytes`, about two fifths of what is left after the connection's own cost). Past it the aggregator sends `SessionFull`, which makes the agent rotate at once, and holds what follows for the link's next session (at most 30 s, then the environment counts as disconnected).
4. **Large messages travel as `Fragment`s** of at most 2 KB in both directions, numbered per sender and link, in order, possibly over several sessions. Repeated pieces are skipped, so a piece whose write seemed to fail can be sent again on the next session.
5. **TLS sessions are resumed** by .NET across the new connections without extra code: a resumed handshake costs about 3.6 KB instead of about 7 KB.

The protocol changes are compatible additions (new `oneof` cases and `Hello` fields). An agent sends link ids and fragments only with `SessionBytes` set, which needs an aggregator that knows them.

## Consequences

- Each session still costs a Hello and a database write on the aggregator; with a 12 KB budget a busy agent opens a new connection every few seconds, an idle one about once a minute.
- Terminals (ADR-0022) use their own calls on the session's connection and are not split: over a capped network they last only until the session is replaced. Live log follows work, but slowly.
- A connection that freezes anyway (a budget set too close to the network's limit) is noticed by the HTTP/2 pings after about 40 s; its commands fail as on any lost connection.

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
6. **Terminals (ADR-0022) run on the link**, not on Terminal calls, which would share a capped connection, freeze under their output and end with the session. The Terminal call's messages travel as `LinkTerminalUp` and `LinkTerminalDown` on `Connect`, tagged with the terminal session's id. The agent's first message carries `TerminalHello`, and the aggregator checks it with the same `TerminalBroker` as a call, the environment coming from the `Connect` call. `end = true` takes the place of ending the call: the agent's after the exit or a failure, the aggregator's when the session is closed. A lost link ends its terminals on both sides. Output goes in pieces of at most 1 KB and waits for room like everything else, so a slow network slows it instead of losing it; the aggregator queues at most 4096 pieces for the browser and closes a session whose reader falls further behind.

The protocol changes are compatible additions (new `oneof` cases and `Hello` fields). An agent sends link ids, fragments and terminals on the link only with `SessionBytes` set, which needs an aggregator that knows them (both came in the same version).

## Consequences

- Each session still costs a Hello and a database write on the aggregator; with a 12 KB budget a busy agent opens a new connection every few seconds, an idle one about once a minute.
- Terminals (ADR-0022) work over a capped network, but slowly: with a 12 KB budget each connection carries a few KB of output, so typing feels normal and a long output comes in bursts. Live log follows work, but slowly, too.
- A connection that freezes anyway (a budget set too close to the network's limit) is noticed by the HTTP/2 pings after about 40 s; its commands fail as on any lost connection. Since the amendment below, a frozen session is noticed by its missing acks and loses nothing.

## Amendment (2026-12-06): acknowledgements

A deployment on a capped host stayed `running` for 15 minutes and then failed with "did not answer within 900 s", although compose had finished in 17 s. A capture on the host showed why: the network froze the agent's direction of some connections at about 9.7-10.4 KB (TLS included, both directions together) for the agent's traffic of small messages, below the budget of 12000 and well below the 16-24 KB measured with bulk transfers. The deployment's last output lines and its result were in the frozen tail of a session that was being retired. Writing them had succeeded (they were in the socket's buffer), so nothing was sent again; the graceful retirement gave up after 10 s and cancelled the session, which counts as a normal rotation, and the aggregator waited for a result that never came. The limit itself is fuzzy: neither bytes, packets nor age separate frozen connections from healthy ones cleanly, so a lower budget makes this rarer but can't rule it out.

So delivery from the agent no longer depends on a connection getting its bytes through:

1. **The agent numbers its messages** on the link (`AgentMessage.link_seq`, from 1 up; not Hello or heartbeats, which belong to a session) and says so in `Hello` (`link_acks`).
2. **The aggregator handles numbered messages in their order**, whichever session they come on: it skips a number it has had and holds one that comes early (at most 4096) until the gap before it is filled. It acknowledges what it has handled with a cumulative `LinkAck` on the link's newest session: about 0.5 s after messages came, right after a `Hello`, and at once when the agent ends its side of a session.
3. **The agent keeps every message until it is acknowledged** (at most 1 MB; past that the oldest are given up on, with a warning). When a session ends, its messages get 2 s for their ack, and those still without one are written again on the current session with their numbers.
4. **A session whose message waits 10 s for its ack is stalled**: the agent opens the next session and cancels the stalled one at once instead of retiring it gracefully, and its messages go again without waiting. A result lost this way arrives some 10-15 s late instead of never.
5. **`Hello.link_acked`** is the number up to which the agent sends nothing again (acknowledged or given up on). A link the aggregator starts for the session (after a lost session, or after the aggregator restarted) waits for the number after it; a link it takes over moves on to it if behind, so a message the agent gave up on never holds back the rest.

Both sides stay compatible: an aggregator that doesn't know acks never sends `LinkAck`, and the agent then sends nothing again (it only starts once the first ack has come). An agent that doesn't number its messages gets no acks, and its messages are handled as they come.

At the same time the agent disposes each session's HTTP handler with its channel (`GrpcChannelOptions.DisposeHttpClient`). Before, a retired session's connection stayed open with HTTP/2 pings every 20 s until the network froze it; dozens of such connections were open on a capped host at any time.

## Amendment (2026-12-07): a stalled session's reset

A deployment on R1 failed with "disconnected before answering" although compose finished a second later. A message waited 10 s for its ack, so the agent opened the next session and cancelled the stalled one at once. The reset reached the aggregator 5 ms before the next session's Hello: the aggregator saw a lost connection, the link had no successor yet, and the deployment's request failed. The result came on the next session and was dropped.

1. **The agent cancels a stalled session only after the aggregator's first `LinkAck` on the next one** (at most 5 s). The aggregator sends that ack right after it has registered the session, so the link has moved there by then. The stalled connection carries nothing anyway, so the wait costs nothing.
2. **A command the lost link cancelled answers on the next session** with `ERROR_CODE_CANCELLED` ("The agent lost its connection to the aggregator ..."), where it used to send nothing. The agent says so in `Hello.link_reports_lost`.
3. **For such an agent the aggregator treats an abrupt end like a graceful one**: the session waits up to `HelloTimeout` for its successor, its writes going there, before it is closed. Requests then fail only when no session of the link comes: when the link was lost, they get the agent's failed results instead of waiting until their timeout.

Older agents don't send `link_reports_lost`, so an abrupt end still fails their requests at once (their commands are cancelled without a result). An older aggregator ignores the field and has the race until it is upgraded; the agent's own part (1) already avoids it.

## Amendment (2026-12-25): acknowledgements both ways, and terminals of a broken session

Terminals on R1 stopped responding while the panel still showed them as connected. Three causes:

- **The aggregator's messages had no acks.** Keys typed into a session that then froze were written to its socket and lost without an error, and so was any command. An idle agent had nothing waiting for an ack either, so it didn't notice the frozen connection.
- **A broken session ended the agent's terminals silently.** When a session ends by itself, the agent cancels the link's commands and terminals. Since the previous amendment the aggregator keeps the link for the next session, but only commands reported their end there: the browser's terminal stayed open for good, with nothing behind it.
- **A frozen session that was being retired held its messages for 10 s.** They went again only once its graceful end had timed out. The aggregator holds back everything after a gap, so no output appeared meanwhile, and as the later sessions got no acks either, their messages went again and again and used up connection after connection.

So:

1. **The aggregator numbers its messages too** (`ControllerMessage.link_seq`; not `LinkAck` and `SessionFull`) for an agent with `Hello.link_down_acks`. The agent handles them once and in order and answers with a `LinkAck` after about 0.5 s; `Hello.link_received` says the same for a new session. What a replaced session didn't get acknowledged within 2 s of its writing goes again on the current one. Past 1 MB without an ack, further messages wait (a bundle may be up to 64 MB) instead of being given up on.
2. **A link object the aggregator starts** (after a restart or a lost link) numbers from 1,000,000 above `link_received`, so a leftover of the previous one can't pass for a new message. `LinkAck.settled` tells the agent where the numbers go on.
3. **Closing a link drops what wasn't acknowledged**: its requests have failed, and a command reported as failed must not run later (invariant 7).
4. **The agent sends a replaced session's messages again after 2 s**, whether or not the session has ended yet.
5. **A message counts as stalled after 5 s**, not 10. While a terminal is open on a quiet link, the agent sends a numbered `Heartbeat` every 2 s, so a frozen connection is replaced within about 8 s, also when nobody gets any output.
6. **A terminal the lost link ended says so on the next session**, and input for a terminal the agent doesn't have is answered with its end. The browser then shows that the agent ended the session.

The cost is about 45 bytes per ack or probe: with an open, idle terminal a connection lasts about a minute. Older agents don't set `link_down_acks` and get no numbers; an older aggregator ignores the field, and the agent then sends no acks.

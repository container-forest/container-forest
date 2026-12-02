# ADR-0022. Container terminals (exec and attach) and live logs

- Status: accepted
- Date: 2026-12-02

## Context

The panel and the CLI read a container's log once, and "following" it means asking again every 5 seconds. There is no way to get a shell in a container or to see and type into the console of its main process (a game server, a REPL) without SSH to the host. `Permission.Exec` (Editor) and the role table's "exec / console" column have existed since the start, without code behind them.

Two things stood in the way:

1. **Security invariant 5:** the agent runs only a fixed set of typed commands, never "an arbitrary shell command". `docker exec` is exactly an arbitrary command, even though it runs inside a container rather than on the host.
2. **Transport.** Everything between the aggregator and an agent travels on one bidi `Connect` stream, and clients talk to the aggregator in request/response REST. A terminal needs bytes in both directions, at the pace of a person typing and of a program that can print megabytes at once.

Options considered for the agent link:

1. **Terminal bytes on the `Connect` stream**, as new `oneof` cases. The least code, but one HTTP/2 stream is ordered: a `cat` of a large file in one terminal holds up heartbeats, command results and every other terminal (head-of-line blocking), and per-session flow control is impossible. Rejected.
2. **A new gRPC call per session, opened by the agent** (chosen). HTTP/2 gives each call its own flow control, a slow browser slows only its own session, and the agent still initiates every connection (invariant 2).
3. **The aggregator connects to the Docker API** of the host for the session. Rejected long ago (see the rejected alternatives in `CLAUDE.md`).

Options for the client link:

1. **SignalR** (already used for live updates). The CLI doesn't use SignalR, binary frames and backpressure in SignalR streaming are awkward, and the hub is built around ids, not data. Rejected for terminals.
2. **A plain WebSocket** per session (chosen for terminals): binary frames, the same cookie or Bearer token as the REST API, and the CLI has `ClientWebSocket` in the BCL.
3. **Server-sent events** (chosen for live logs): logs only go one way; SSE is a plain HTTP response that `curl`, the CLI and `EventSource` read, and Caddy passes it as it comes.

## Decision

### 1. Invariant 5 is refined, not dropped

> The agent runs only a **fixed set of typed commands**. Never "run an arbitrary shell command" on the host. The only command with an argument vector from a user is **exec through the Docker exec API inside a running container**: never `privileged`, never on the host, and only when the agent allows it (`Agent:Exec:Enabled`).

`Agent:Exec:Enabled` (`CF_AGENT__EXEC__ENABLED`) is `true` by default: an Editor without an enforced compose policy is root on the host anyway, and a host where that is not acceptable turns it off. It governs exec and attach with input; read-only attach and live logs need no switch. With the switch off, the agent answers `ERROR_CODE_UNSUPPORTED` and the panel hides the terminal.

### 2. Permissions

| What | Permission | Minimum role |
|---|---|---|
| Live logs | `ViewLogs` | Viewer |
| Attach, output only | `AttachReadOnly` (new) | Operator |
| Attach with input, exec | `Exec` | Editor |

- Checked like every container action (`AuthorizedCommand`): the stack's role for a container of a managed stack, the environment's otherwise; an invisible container is a 404.
- **System containers** (the label `com.container-forest.system` or a system stack: the aggregator, which holds the age keys, the panel's Caddy and the agent, which holds the Docker socket) refuse exec and attach of any kind with a 409, before the agent. Their logs stay readable as now.
- **API tokens:** exec and attach with input need a token created with the `exec` right (`AccessScope.CanExec`, claim `cf:exec`, `ApiToken.CanExec`), like `secrets` in ADR-0010; a read-only token never has it. A panel session always has it. Read-only attach needs no flag, but a read-only token can't use it: it shows what the process prints to its console, which is more than its log, so `AccessScope.Allows` keeps the read-only list to `View` and `ViewLogs`. Live logs need only `ViewLogs`, as now.
- **Revocation:** a terminal session is closed when its user loses the permission (checked again on every `EnvironmentsChanged`), when the token or the panel session that opened it is revoked or expires, when the user is suspended, and when the agent disconnects.

### 3. Agent ↔ aggregator

- **Live logs** use the existing `StreamContainerLogs` with `follow = true` on the `Connect` stream: `LogBatch` messages until `CancelRequest` (ending with `ERROR_CODE_CANCELLED`) or the end of the container's log stream (a successful `CommandResult`). The first batch, possibly empty, goes out as soon as Docker has opened the log, so the aggregator knows the follow started. Batches go out as for a one-shot read (200 lines, or 100 ms after their first line, also when no next line comes). A follow sends at most `Agent:LogFollowLinesPerSecond` (1000) lines a second beyond its tail; the rest are counted in the new `LogBatch.dropped_lines`, so a noisy container can't take the stream from other commands. A follow has no time budget.
- **Terminals:**
  1. The aggregator sends `OpenTerminal { kind: EXEC | ATTACH, container_id, command (argv), tty, user, working_dir, stdin, cols, rows, session_id, session_secret }` on `Connect`.
  2. The agent opens `rpc Terminal(stream TerminalUp) returns (stream TerminalDown)` with its usual credentials. The first message is `TerminalHello { session_id, session_secret }`. The aggregator takes the environment from the call's authentication (invariant 3), finds a pending session of that environment with that id, and compares the secret in constant time. A session not claimed in 10 s is cancelled. The secret is 32 random bytes, kept only in memory.
  3. The `CommandResult` of `OpenTerminal` says whether the session started (`TerminalStarted`, with the exec id for exec) or why not: `NOT_FOUND`, `COMMAND_FAILED` (the container isn't running, the command doesn't exist), `UNSUPPORTED` (an old agent, or exec switched off).
  4. Down: `TerminalInput { bytes }`, `TerminalResize { cols, rows }`, `TerminalClose`. Up: `TerminalOutput { stream, bytes }`, `TerminalExit { exit_code }` (exec), then the agent ends the call. Either side ending the call ends the session.
- **On the agent:** exec is `ExecCreateContainerAsync` (`AttachStdin` only with `stdin`, `Privileged = false` always, no environment variables from the aggregator) + `StartWithConfigContainerExecAsync`, resize through `ResizeContainerExecTtyAsync`, the exit code from `InspectContainerExecAsync`. Attach is `AttachContainerAsync` with `stream=1, logs=0`; read-only attach never writes to the stream, and its stdin flag is off. Output is read in chunks of up to 32 KB and written only when the previous write finished (gRPC flow control is the backpressure). Content is never written to the agent's log.
- **Docker can't kill an exec process.** With a TTY, closing the connection hangs up the terminal and a shell exits on SIGHUP; a process without a TTY that ignores a closed stdin keeps running until it ends. The agent doesn't kill it from the host (that would be a host command); this is documented.
- **Attach is to the main process.** Ctrl-C in attach with a TTY goes to it; the panel says so before the first key. Detaching never stops the container: closing the session only closes the hijacked connection.

### 4. Aggregator ↔ clients

- `GET /api/environments/{id}/containers/{c}/exec?command=…&command=…&tty=…&stdin=…&user=…&workdir=…&cols=…&rows=…` and `GET …/attach?input=true|false&cols=…&rows=…` are WebSocket upgrades. Authentication is the session cookie or a Bearer token. **The `Origin` header must be the panel's own origin** when present (a cookie goes with a WebSocket from any site: cross-site WebSocket hijacking); the CLI sends none.
- Frames are binary: one type byte and a payload. Client → server: `0` input, `1` resize (`cols`, `rows` as two big-endian `uint16`), `2` close. Server → client: `0` stdout, `1` stderr, `3` exit (`int32` exit code), `4` error (UTF-8 text the user may see). A text frame is a protocol error.
- `GET …/logs/follow` (a path of its own, so the OpenAPI document and the generated clients keep the one-shot response as it is) answers `text/event-stream` once the agent's first batch has arrived; until then a missing container, an old agent (501) or an offline one is an ordinary problem response. Events: `lines` with `{ lines, droppedLines }` (the id is the newest line's Unix milliseconds; the first event comes at once, empty, with `retry`) and `end` when the container's log ends. The tail and `since` work as for a read and come first.
- A follow ends after **5 minutes** without `end`, and when the agent goes away: the client reconnects from its newest line (`Last-Event-ID` works too), which authenticates it and checks its role again, so revoking a token or a role stops a follow within that time. A user holds at most 20 follows (409 beyond). A slow client never blocks the agent's receive loop: the aggregator keeps a bounded queue of batches per follow and counts what doesn't fit as dropped.
- **Limits** (options `Terminals:*`, `CF_TERMINALS__*`: nothing to change from the panel): sessions per user (5) and per environment (20), an idle timeout without input or output (15 min), a maximum length (8 h), a maximum frame (64 KB). The aggregator buffers at most 256 KB per direction; past that it stops reading from the faster side.
- **The audit log** gets `ContainerExecStarted`/`ContainerExecEnded` and `ContainerAttachStarted`/`ContainerAttachEnded`: the user, the container, the program and the number of its arguments (never the arguments, which may hold a secret), TTY or read-only, the length and the exit code. The content of a session is never stored anywhere.

### 5. Clients

- **The panel:** live logs through `fetch` and a small event-stream parser instead of polling (`EventSource` hides the status of a refused follow), with polling kept for agents that answer `UNSUPPORTED`; a terminal screen with *Exec* and *Attach* tabs on xterm.js (`@xterm/xterm`, `@xterm/addon-fit`; MIT), a row of Ctrl/Esc/Tab/arrow keys on touch screens.
- **The CLI:** `forest container logs -f` reads SSE (falling back to polling against an older aggregator); `forest container exec [-i] [-t] [-u user] [-w dir] <container> -- <command…>` and `forest container attach [--no-stdin] <container>` with the detach sequence Ctrl-P Ctrl-Q. Raw terminal mode through `tcgetattr`/`tcsetattr` on Unix and `SetConsoleMode` on Windows, `SIGWINCH` through `PosixSignalRegistration`; no new dependency. `exec` exits with the process's exit code.
- **The Discord bot:** nothing. An interactive terminal doesn't fit Discord.

## Consequences

- Invariant 5 changes wording; every exec goes through a switch on the agent, an Editor role, a token right for tokens and the audit log.
- `agent.proto` gains `OpenTerminal`, the `Terminal` call and its messages, and `LogBatch.dropped_lines`, all compatible. An old agent answers `UNSUPPORTED` and an old aggregator never sends them.
- A long-lived WebSocket or SSE response per session passes through Caddy; `/api/*` already proxies WebSockets, and Caddy flushes `text/event-stream` responses as they come without configuration.
- An exec started without a TTY can outlive its session.
- Bytes of a terminal pass through the aggregator unencrypted at the application level (TLS ends at Caddy, as for everything else); a person with root on the aggregator's host can read them, as they can read everything else there.

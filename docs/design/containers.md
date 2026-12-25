# Environments, containers and logs

Aggregator paths are relative to `src/Aggregator`.

## Access

- **Environments** are created and deleted only by administrators. An administrator or the environment's administrator (ADR-0012) issues enrollment tokens, revokes the agent and changes the environment.
- **Visibility:** environment and container lists are filtered by `AccessPolicy`. An inaccessible environment is a 404, not a 403, and no request reaches the agent.
- **Slugs** (ADR-0026): every environment has a `Slug` for the panel's URLs, `^[a-z0-9][a-z0-9-]*\z`, up to 63 characters, unique. `DockerEnvironment.SlugFrom` makes it from the name on creation (with `-2`, `-3`… when taken, `UniqueSlug`); renaming the environment keeps it. Whoever changes the environment can change it (`UpdateEnvironmentRequest.slug`); the old one goes to `FormerSlugs` (at most 20), which the panel redirects. A slug another environment has now is a 409; one it had before is taken over (`ClaimSlug`). Environments from before slugs get one at the aggregator's start (`EnvironmentSlugs.FillMissingAsync` after the migrations).
- **Finding a container** (`ContainerLookup`) works as in the docker CLI: the full id, then the exact name, then a unique id prefix (an ambiguous prefix is a 409).

## Completed Compose jobs

The container list reports `completed` for an exited container with code zero when a dependent in the same Compose project names its service with the `service_completed_successfully` condition. The agent reads the condition from the dependent's `com.docker.compose.depends_on` label and the exit code from Docker's container summary. Older agents leave the flag false. The labels describe the containers as created. If a change only edits a service’s dependency conditions, recreate the dependent container when Compose keeps it with the old labels.

## Container actions

They go only through `ContainerCommandService`:

1. An environment the user can't see is a 404 before reaching the agent, so its existence isn't revealed.
2. `ListContainers` gives the state and the stack label.
3. `AuthorizedCommand` checks the permission on the stack, or on the environment for containers outside managed stacks.
4. `ContainerCommand` checks the state and sends the command.

**Removal** (`RemoveContainerCommand`, `POST .../containers/{c}/remove`) is `docker rm` without force and without volumes, only for a stopped container (created, exited, dead), with the Deploy permission (Editor) on the stack or the environment. Other states are a 409. Details: [unmanaged stacks](unmanaged-stacks.md).

**System containers can only be started:** stop/restart would cut the connection the command travels on. These are the containers of system stacks and containers labelled `com.container-forest.system: "true"` (the aggregator, the panel's Caddy, the agent in `deploy/*.yaml`). The latter are deployed by hand and have no `Stack` record, so the label is the only way to recognise them.

- The agent passes the label in `ContainerInfo.system` (`ContainerInfoMapper.SystemLabel`), the aggregator in `ContainerSnapshot.IsSystem`.
- `ContainerCommand` refuses (409) before reaching the agent.
- `ContainerResponse.isSystem` (the label or a system stack) hides the panel's buttons.
- The bot shows no *Restart* button under notifications about such containers (`ContainerDetails.system`), and `/stop` or `/restart` get `FAILED_PRECONDITION`.

**Agent responses:** a command's result arrives in `AgentSession.Complete` by `request_id`, progress (`CommandProgress`) in the `onProgress` callback, and log batches (`LogBatch`) in the same request's `onLogs` callback.

## Terminals

Exec in containers and attach to their main process (ADR-0022), from the panel's *Terminal* tab, `forest container exec` and `forest container attach`. Aggregator paths are relative to `src/Aggregator`.

**Access** (`TerminalService.OpenExecAsync`, `OpenAttachAsync`), checked before anything reaches the agent and audited (`ContainerExecStarted`, `ContainerAttachStarted`, refusals too):

- Visibility as for logs: an invisible environment or container is a 404.
- Exec and attach with input: `Permission.Exec` (Editor) on the container's stack, or on the environment for a container outside managed stacks; an API token needs the exec right (`AccessScope.CanExec`, [auth](auth.md)).
- Attach without input: `Permission.AttachReadOnly` (Operator). A read-only token can't (`AccessScope.Allows` keeps it to `View` and `ViewLogs`): a console shows more than the log.
- No terminal in system containers (the label or a system stack; 409): the aggregator holds the age keys, the agent the Docker socket.
- A running container (409 otherwise), and a free slot (`TerminalSessions`: `Terminals:MaxSessionsPerUser`, 5, and `MaxSessionsPerEnvironment`, 20; 409).
- The audit entry has the program and how many arguments follow it, never the arguments, which may hold a secret. Attach records "with input" or "read-only". `ContainerTerminal.EndAsync` records `ContainerExecEnded` or `ContainerAttachEnded` (how it ended, the exit code, the length) and gives the slot back. The container list has `canExec` and `canAttach` for hiding buttons; they also follow what the agent opens (`Hello.terminal_support`: `TERMINAL_SUPPORT_FULL`, or `TERMINAL_SUPPORT_WATCH_ONLY` with `Agent:Exec:Enabled` off, which clears `canExec`; an agent without it, or offline, clears both).
- **Open terminals:** `TerminalSessions` also holds who opened each session, where and when. `GET /api/terminals` lists them for administrators (`TerminalService.ListOpenAsync`); `DELETE /api/terminals/{id}` (`CloseAsync`, not with a read-only token) cancels the session's `CloseRequested`, so the socket ends with "An administrator closed the terminal." and the close reason `closed by an administrator`. Audited as `ContainerTerminalClosed` (whose session, never its content); the session's own end entry has the same reason. The list lives in the aggregator's memory: a restart ends every session anyway.

**Aggregator ↔ agent:**

- `GrpcAgentChannel.OpenTerminalAsync` registers a pending session in `TerminalBroker` (an id and 32 random bytes), sends `OpenTerminal` on `Connect` and waits for its result (`TerminalStarted`), then for the agent's `Terminal` call to claim the session (`TerminalClaimTimeout`, 10 s). Giving up forgets the session, so a later call is refused.
- `AgentGatewayService.Terminal` authenticates the call like `Connect`, reads `TerminalHello` within `HelloTimeout`, and `TerminalBroker.Claim` matches the id, the environment of the credentials (invariant 3) and the secret (constant time); a mismatch is `PermissionDenied` without saying why. The handler then runs `AgentTerminal.RunAsync` for as long as the session lives: output goes into a bounded channel (`AgentTerminal.Capacity`), which slows the agent through gRPC flow control; input is written under a lock. Disposing the session ends the call.
- **On the agent:** `OpenTerminalHandler` refuses with `ERROR_CODE_UNSUPPORTED` when `Agent:Exec:Enabled` is off (`ExecDisabledException`) for exec and attach with input (read-only attach needs no switch); checks the request (`ContainerIds`, at most 256 arguments of 4096 characters without NUL, the size, a 32-byte secret); creates the exec (`Privileged = false` always, no environment variables from outside), opens the call through `TerminalConnector` (registered by `AgentSessionRunner` for each `Connect` session) and says hello, then starts the exec, so its output always has somewhere to go. `TerminalSession` copies 32 KB pieces up, input, resizes and end of input down, sends `TerminalExit` with the exit code (asked for up to 2 s after the output ends), and hangs up the exec when the aggregator ends the call or the `Connect` session ends. The command and the bytes never reach the agent's log.
- **Attach on the agent:** `IDockerGateway.AttachAsync` checks that the container runs and reads its `Config.Tty`, then attaches with `stream=1, logs=0` (stdin only with input). The same `TerminalSession` runs with `TerminalTarget.Attach`: resize goes to the container's TTY, only with input (a watcher can't redraw someone else's screen); end of input is ignored (`CanCloseInput = false`), since the main process would see EOF; the exit code is the stopped container's. Hanging up detaches; the container keeps running.
- **Capped connections** (ADR-0023): an agent with `Agent:Connection:SessionBytes` runs terminals on its link instead of on `Terminal` calls. `TerminalConnector.Open` then returns a `LinkTerminalCall`, which sends the call's messages as `LinkTerminalUp` on `Connect` (output in pieces of at most 1 KB, `end` for the end of the call) and gets `LinkTerminalDown` from `AgentLink.Receive`. On the aggregator `AgentGatewayService.ReceiveTerminal` claims the session with the `TerminalHello` in the first message, the environment being the `Connect` call's, and refuses a mismatch with `end`; the session is a `LinkTerminal` held by the link (`AgentLink.Current` is where it writes, so it survives the link's session changes). Output is queued for the browser without ever stopping the `Connect` read loop (`LinkTerminal.MaxQueuedMessages`; a reader that falls further behind loses the session). Both directions are numbered and acknowledged, so input and output a frozen connection swallowed come again, and with a terminal open the agent probes a quiet connection every 2 s (`AgentLink.Probe`). A link that is lost (its session closes without a successor) ends its terminals with "The agent ended the session"; when only the agent's session broke and the link goes on, the agent reports the end of its terminals on the next session.
- Docker can't kill an exec: with a TTY the hang-up ends a shell; a process without a TTY that ignores its closed stdin runs until it ends.

**Clients:** `GET /api/environments/{id}/containers/{container}/exec` is a WebSocket (`Api/Endpoints/TerminalEndpoints.cs`, not in the OpenAPI document; the frames are described there). An `Origin` other than the request's own scheme and host is a 403 (a cookie goes with a WebSocket from any site), and a request without the upgrade a 400; refusals come before the upgrade as problem responses. `GET …/attach?input=true|false&cols=&rows=` works the same; without input the server drops every client frame but keep alive. The first frame after the upgrade is *started* with whether the process has a TTY (`TerminalStarted.tty` from the agent): without one its lines end in a bare `\n`, which a terminal emulator has to turn into `\r\n` itself. A browser can't read the status of a refused upgrade, so a client asking for the subprotocol `cf-terminal` (the panel) gets the refusal on the socket: an error frame with the detail, then the close code 4000 + the status (`ProblemDetailsExceptionHandler.Classify` maps the exception, as for a problem response). `UseWebSockets` keeps the socket alive every 30 s. The session ends when the process exits (an exit frame, then a normal close), after `Terminals:IdleTimeout` (15 min) without input or output (an *idle warning* frame `Terminals:IdleWarning`, 1 min, at most half the timeout, before; a *keep alive* frame resets the timer without reaching the process, also from a watcher), after `Terminals:MaxLength` (8 h), or when the agent goes away (an error frame first).

Ending a session is a close handshake, never a cancelled socket call: on Kestrel, cancelling a pending `ReceiveAsync` or `SendAsync` aborts the WebSocket, and the client would never see why the session ended. `TerminalPump` gives socket calls only the request's token, sends the error frame, `CloseOutputAsync` with the reason (`idle`, `too long`, `closed by an administrator`, `exited`, …), and lets the input pump read the client's answer; a client that doesn't answer within 5 s, or doesn't read, is aborted. `TestServer` doesn't abort on cancellation, so tests don't catch this.

**CLI:** `forest container exec [-i] [-t] [-u USER] [-w DIR] NAME -- CMD…` works like `docker exec`: `-i` sends standard input (its end becomes end of input), `-t` asks for a TTY, and the CLI exits with the command's exit code. It asks for the `cf-terminal` subprotocol too, so a refusal comes with the aggregator's detail. `forest container attach [--no-stdin] NAME` attaches with input unless `--no-stdin`; Ctrl-P Ctrl-Q (`ExecSession.DetachKeys`, a held Ctrl-P goes through with any other next key, as in docker) closes the socket and exits 0, leaving the container running; it never sends end of input; when the container stops, the CLI exits with its code. An idle warning is printed to stderr. Like docker attach, it switches to raw mode only when the *started* frame says the process has a TTY (raw mode turns off the terminal's `\n` → `\r\n`). With `-it` at a terminal (`ConsoleTerminal`) it switches to raw mode (Unix: `cfmakeraw` through termios on an opaque buffer; Windows: console modes with VT input) and sends the size every time it changes (checked every 250 ms); `-it` with redirected input or output is a usage error. Without `-t`, the container's stderr goes to the CLI's stderr.

## Container events

**On the agent:** while the session lives, `ContainerEventForwarder` reads Docker's event stream (`IDockerGateway.WatchContainerEventsAsync`: `System.MonitorEventsAsync` filtered by `type=container`, through a `Channel` to keep the order).

- **State after an event:** taken from `FindContainerAsync`. For `destroy` there's none, and a failed lookup doesn't cancel the event.
- **The exit code** for `die` comes from the `exitCode` attribute (`DockerDotNetGateway.ExitCodeOf`): the status after the event no longer has it if the restart policy has already started the container again.
- **The filter** (`ContainerEventFilter`) lets through only state changes: create, start, restart, stop, die, pause, unpause, destroy, rename, oom, update, `health_status*`. `exec_*` carry a command line that may contain a secret, and attach/resize/copy are noise.
- **Failures:** if Docker is unreachable or closes the stream, retry in 5 s. Events while disconnected are lost: panels reread everything after the agent reconnects anyway.

**On the aggregator:** a `ContainerEvent` goes to `ContainerEventCoalescer`: at most one `ContainersChanged` per environment per 500 ms, since `compose up` produces a create and a start for every container and each reread is a `ListContainers` on the agent. `ContainerIncidentWatch` takes the event's content (action, container state) for notifications.

## Details

`GET /api/environments/{id}/containers/{container}/details` (`ContainerInspectionService`) is docker inspect for the panel's *Details* tab: image and image id, command and entrypoint, working directory, user, hostname, restart policy and count, start and stop times, exit code, ports, mounts, networks, labels, the health check with its last result, and the names of environment variables.

- **The agent** (`InspectContainer` → `ContainerDetails`, `ContainerDetailsMapper`) drops the values of environment variables: they may be secrets, so they never leave the host. It cuts the health check's output to 2 KB. An older agent answers `ERROR_CODE_UNSUPPORTED` (501).
- **Access** is as for logs: `ViewLogs` on the stack, or on the environment outside managed stacks. A command line, a label or a check's output can carry a secret the way a log can.
- Nothing is stored; the panel keys the query by the container's id, state and health from the list, so it reloads when those change.

## Logs

Logs are read once, or followed (ADR-0022).

**On the aggregator** (`ContainerLogService`, `GET /api/environments/{id}/containers/{container}/logs`):

- `StreamContainerLogs` with `tail_lines` (1–5000, 200 by default) and `since`; the aggregator collects batches until the `CommandResult` and returns one response. For new lines, the panel asks again with `since` = the time of the last line.
- The aggregator keeps only the last `tail` lines (`ContainerLogTail`), even if the agent sends more.
- The permission is `Permission.ViewLogs` on the container's stack, or on the environment for a container outside managed stacks. An invisible container is a 404.

**Following** (`GET …/logs/follow`, ADR-0022):

- `ContainerLogService.FollowAsync` checks `ViewLogs` as for a read, takes one of the user's 20 slots (`LogFollowLimiter`; more is a 409) and calls `IAgentChannel.FollowContainerLogsAsync`. That returns only once the agent's first batch has arrived, within the command timeout, so a missing container (404), an old agent (`ERROR_CODE_UNSUPPORTED`, 501) or an offline one (503) is an ordinary error response, never a broken stream.
- `ContainerLogFollow` (Infrastructure) runs the request without a time limit. Batches come on the connection's receive loop, which mustn't wait for a slow reader: they go into a bounded channel (`Capacity` batches), and what doesn't fit is counted with the agent's `dropped_lines`.
- The endpoint answers `text/event-stream` (`Results.ServerSentEvents`; `Produces<ContainerLogEventResponse>` so the OpenAPI document describes the data, not `SseItem`): an empty `lines` event at once with `retry`, then `lines` events (`ContainerLogEventResponse`, the id is the newest line's Unix milliseconds) and `end` when the container stops. After `ContainerLogService.FollowLifetime` (5 minutes), or when the agent goes away, the stream just ends: the client reconnects from its newest line (`Last-Event-ID` works too: it becomes `since` with the full tail), which authenticates it and checks its role again. Disposing the follow when the response ends sends `CancelRequest`.
- Clients: the panel's *Live* switch ([web-panel.md](web-panel.md)) and `forest container logs -f` (`ContainerLogEvents`; on a 501, or a 404 without a detail from an aggregator without the endpoint, both fall back to polling).

**On the agent** (`StreamContainerLogsHandler`):

- **Reading:** `GetContainerLogsAsync` with `Timestamps = true`. Docker.DotNet inspects the container itself and returns a single stream, all as stdout, for a container with a TTY.
- **Parsing** (`ContainerLogParser`): lines are assembled separately for stdout and stderr, since chunks split lines and UTF-8 characters. The RFC 3339 time with nanoseconds is cut off into `timestamp_unix_ms` (a line without a time gets 0), UTF-8 is decoded replacing invalid bytes, and a line is truncated to 16 KB with "…".
- **Sending:** `LogBatcher` sends `LogBatch` messages, then a successful `CommandResult`. The handler sends `LogBatch` through `ILogSink`, implemented by the same `StreamCommandProgress`, so the `IAgentCommandHandler` signature didn't change.
- **`since`** goes to Docker as `seconds.nanoseconds` and includes the boundary: lines with the same time come back again, and dropping them is the panel's job.
- **`follow = true`** (`FollowAsync` in the handler): Docker's stream with `Follow`. Once Docker has opened it, `LogBatcher.SendNowAsync` sends an empty batch, which tells the aggregator the follow started. `LogBatcher.RunFlushLoopAsync` sends what has waited `MaxDelay`, since the next line may never come. `LogRateLimiter` (a token bucket of `Agent:LogFollowLinesPerSecond`, 1000, with room for the tail on top) lets lines through; the rest are counted (`LogBatcher.Drop`) into the next batch's `dropped_lines`, so a noisy container can't take the stream from heartbeats. The follow ends with a successful result when the container stops (Docker ends the stream), or with `ERROR_CODE_CANCELLED` on `CancelRequest`.
- **Timeout:** the 30 s budget covers only opening the stream; `CancelRequest` aborts reading. A follow has no other limit.
- **Security:** log content is never written to the agent's log.

**Docker's behaviour:** a line without a trailing `\n` is returned only once the container finishes it or exits. Docker itself splits a line longer than 16 KB into partial entries, and `tail` counts entries.

# Self-update

How container-forest updates its own parts: the aggregator, the panel's web server, the agents and the Discord bot. The decision and the options are in [ADR-0027](../adr/0027-self-update.md); this page describes the implementation.

## Pieces

| Where | What |
|---|---|
| CI (`images.yml`) | Labels every image with `org.opencontainers.image.revision`, `org.opencontainers.image.version` (`main` for builds of main) and `com.container-forest.component` (`aggregator`, `web`, `agent`, `discord-bot`). The binaries carry the commit in their informational version (`0.9.0+<sha>`). |
| Agent | Reports the component, revision and version of every container-forest container in `ListContainers`. Runs `PullSystemImage`, `UpdateSystemContainers` and `GetSystemUpdate`; the work itself is done by the helper container (agent `CLAUDE.md`, "Self-update"). |
| Aggregator, `Domain/SystemUpdates` | `UpdateRun` and its `UpdateRunItem`s: the state of a run, its steps and their rules. `SystemImageTag`: which track a compose file's tag follows and whether it takes a target. |
| Aggregator, `Application/SystemUpdates` | `SystemUpdateService` (the wizard's actions, administrators only, audited), `SystemComponentDiscovery` (finds the components on the hosts), `SystemUpdateWorker` (carries the active run forward). |
| Aggregator, `Infrastructure` | `GrpcAgentChannel.SystemUpdates` (the agent commands), `GitHubReleaseCatalog` (what can be installed), `SqliteBackupArchiver.WriteAsync` (the local backup), `SystemUpdateScheduler` (a worker pass every 2 s), `UpdateRuns`/`UpdateRunItems` tables. |
| API | `/api/system/update…` (`SystemUpdateContracts.cs`); `/api/info` also returns the aggregator's revision. |

## Discovery

`SystemComponentDiscovery` lists the containers of every online environment and keeps those with a component; for each it inspects the container to read the image reference its compose file names (the list may show an image id). From the labels it builds `FromLabel`: the version, `main @ <short sha>`, or the tag when the image has no labels. For the aggregator it also finds the mount of its data directory, so the wizard can show where the backup lands on the host.

A host whose agent is older than ADR-0027, or whose images predate the labels, reports no component at all: it is shown with "update this agent by hand once".

## What can be installed

`GitHubReleaseCatalog` asks the GitHub API of `SystemUpdates:Repository` (`container-forest/container-forest`), without a token:

- the releases (drafts and tags that are not `vX.Y.Z` left out);
- the newest commit of main whose `Images` workflow succeeded on a push: only those commits have images, and a cancelled build of a newer commit leaves its commit without them;
- the commits main has over the aggregator's revision (the compare API), for the wizard's "what changes".

Answers are kept 5 minutes (60 anonymous requests an hour). When GitHub cannot be reached the list carries a `Problem`, and the wizard still takes a typed version or commit hash.

## A run

A run is planned by `POST /api/system/update/runs` with the channel, the target tag and the components (optionally some containers only). Discovery runs again; every chosen container becomes an item. An item whose compose tag cannot take the target (pinned, another channel, another minor version) is `Skipped` with the reason from `SystemImageTag.Refuses`. Only one run is active at a time.

Steps, in order; a step whose items are all skipped is passed over:

| Step | Items | What the worker does |
|---|---|---|
| `Pull` | all | `PullSystemImage` for each item at once, in memory. Leaving the step skips what is not pulled. |
| `Backup` | none | Writes `/data/backups/forest-update-<time>.tar.gz` (database snapshot and key ring, unencrypted, directory `0700`, file `0600`); with "upload" also runs the ordinary encrypted backup to the bucket. A failed upload leaves the step done with a message. |
| `Aggregator` | `aggregator`, `web` | One `UpdateSystemContainers` per host with all its items; the aggregator's host is sent last, since its helper ends this process. |
| `Agents` | `agent` | `SystemUpdates:AgentParallelism` (3) at a time; the aggregator's own host only when the others are done. |
| `DiscordBot` | `discord-bot` | As `Aggregator`. |
| `Finish` | none | Waits for the administrator to complete the run, keeping or deleting the local backup. |

Each step waits in `Ready` until the administrator starts it, then is `Running` until no item is in progress; it ends `Done` when every item reached its goal (`Pulled`, `Updated`) or was skipped, and `Failed` otherwise. A failed step can be started again (only what failed is retried: a rolled back container is queued again), an item can be skipped, or the administrator goes on anyway. A running step can neither be left nor cancelled: a host may be in the middle of replacing a container.

## Surviving the aggregator's restart

The run is the state, the worker keeps none that matters:

- Before `UpdateSystemContainers` is sent, its items are saved as `Updating` with the update id. An aggregator that dies right after sending knows what to ask about; one that dies before sending finds that the host has no record of the update and fails the item after a minute.
- Pulls and the backup run as in-memory tasks. A pass that finds an item `Pulling` (or the backup step running) without a task starts it again: both are safe to repeat.
- The new aggregator's worker polls `GetSystemUpdate` on the host. While the host is offline or its agent restarts, the item stays `Updating`; after the health timeout plus 10 minutes it is given up as lost.
- When the helper rolls the aggregator back, it also puts back the database copy taken before the migration, which already held the `Updating` items: the old aggregator continues the same run and records the rollback.
- Every agent command resolves the container again by component, compose project and service: recreating a container changes its id.

A pass and an administrator's request never change the run at the same time (`SystemUpdateGate`).

## Settings

`SystemUpdates` in the aggregator's configuration (environment variables such as `CF_SYSTEMUPDATES__HEALTHTIMEOUTSECONDS`):

| Setting | Default | Meaning |
|---|---|---|
| `Repository` | `container-forest/container-forest` | The GitHub repository of releases and builds. |
| `GitHubApiUrl` | `https://api.github.com` | |
| `HealthTimeoutSeconds` | 300 | How long a new container has to become healthy before the helper puts the old one back. |
| `AgentParallelism` | 3 | Agents updated at once. |

## Audit

`SystemUpdateStarted` (with the target and containers), `SystemUpdateStepStarted`, `SystemUpdateItemSkipped`, `SystemUpdateCancelled` and `SystemUpdateCompleted` (also for deleting the backup of a finished run), all in the System category. What the worker does on its own is in the run's items and their logs, not in the audit log.

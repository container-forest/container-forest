# ADR-0027. Self-update: an update run the administrator steps through, carried out by a helper container on each host

- Status: accepted
- Date: 2026-12-09

## Context

The aggregator, the panel's Caddy (`web`), the agents and the Discord bot are deployed by hand from compose files, outside the pipeline (architecture, "Self-management"). Upgrading meant `docker compose pull && docker compose up -d` on every host. The system stacks were already marked as "updated through a helper container, which is not implemented yet": an agent that runs `compose up` on its own container stops itself in the middle of the command.

Installations follow one of two kinds of tag. The examples in `deploy/` use `:latest` (the last release) or a moving `X.Y`; some installations, the authors' own among them, follow `:main`, the head of the main branch. Every image is also pushed with an immutable tag: `X.Y.Z` for a release, the commit's SHA for every build.

What an update has to cover:

- the aggregator migrates its database on start, and a migration cannot be undone;
- the aggregator's host may be an environment too, and the aggregator, `web`, the agent and the bot may share one compose project (they do on the authors' L2);
- an older agent or bot works with a newer aggregator, not the other way round;
- while the aggregator restarts nothing can watch over it, so whatever replaces it must also be able to put the old one back.

Options:

1. **Watchtower-style recreation through the Docker API.** No compose files needed, but the container is no longer what its compose file says: the next manual `compose up` recreates it again, and compose's own labels go stale.
2. **The agent rewrites the version in the project's `.env`** (`CF_VERSION`). Needs write access to the administrator's files and a compose file written for it; an installation on `:main` would have to give up its tag.
3. **Retag on the host.** Pull the immutable tag of the chosen build and tag it locally as whatever moving tag the compose file names (`:main`, `:latest`, `:0.22`), then `compose up --no-deps --pull never <service>`. Compose sees a new image id behind the same reference and recreates the service. No file changes, any compose layout, and a later manual `compose pull` simply catches up with the registry.

## Decision

1. **Option 3.** A container is updatable when it runs a container-forest image (the `com.container-forest.component` label, or the image's own `org.opencontainers.image.title`), belongs to a compose project, and its tag is moving: `main`, `latest` (or no tag) or `X.Y`. A container pinned to `X.Y.Z`, a SHA or a digest is shown as pinned: the administrator changes its compose file.
2. **Channels.** `main` follows main-branch builds: the target is a commit SHA, the newest commit of main whose image build succeeded (from GitHub's API) when the run starts. `latest` and `X.Y` follow releases from the project's GitHub releases; `X.Y` only within its minor version. All selected components must follow the same channel. The target is fixed for the whole run, so a build pushed in the meantime never reaches some hosts and not others.
3. **An update run** is a record in the aggregator's database, created by an administrator and advanced by them step by step: choose a target and components, pull, back up, aggregator and `web`, agents (three at a time, the aggregator's host last), bot, finish. It survives the aggregator's restart, so the panel picks it up where it stopped. One run at a time.
4. **Typed agent commands** (invariant 5): `PullSystemImage` (container id + immutable tag), `UpdateSystemContainers` (update id, container ids, immutable tag) and `GetSystemUpdate` (update id). The agent keeps the repository of the image the container runs and only changes the tag, so the aggregator cannot point a host at another image. It checks that every container is a container-forest component of a compose project with a moving tag of the right channel.
5. **The helper** is a container the agent starts from its own image (`update-helper` mode), named `forest-update-<id>`, with the Docker socket, the agent's data directory and the compose project's directories mounted read-only at their own paths. For each container, in order, it keeps the old image under `forest-rollback-<id>`, retags, runs compose for that one service and waits until it is healthy: running without restarts for 20 s and healthy if the image has a health check; for an agent, until the new agent has connected to the aggregator (it writes a marker in its data directory after every Hello). It writes its progress to `<data>/updates/<id>/status.json`, which `GetSystemUpdate` reads.
6. **Rollback.** A container that is not healthy within its timeout (`SystemUpdates:HealthTimeoutSeconds`, 5 minutes by default) gets the old image back. For the aggregator the helper also stops it and, if the new version migrated the database, puts `aggregator.db.before-migration` back (removing the WAL files), so the old version starts on the schema it knows. The remaining containers of that command are left as they were.
7. **The backup step** writes an unencrypted archive (the database snapshot and the key ring, as in ADR-0014) to `/data/backups/` in a `0700` directory, and optionally runs the ordinary encrypted backup to the bucket. It is on the same volume as the data it copies, so it exposes nothing the volume does not; it is deleted at the end of the run on request, or later from the panel.
8. **Images carry their build:** CI labels them with `org.opencontainers.image.revision` (the commit) and `org.opencontainers.image.version`, and the agent reports both, with the component, for every container.

## Consequences

- An installation can update itself from the panel only once its agents have this version: the first update to it is by hand.
- Images must come from a registry the hosts reach without credentials (ghcr.io is public); private mirrors are a later addition.
- A host without an agent (a bot running elsewhere) is shown with the command to run by hand.
- After a successful run, `docker images` shows the moving tag on the run's build, which can be older than the registry's for `:main`; `docker compose pull` brings it up to date.
- The rollback of the aggregator loses what the new version wrote to the database during its failed minutes.

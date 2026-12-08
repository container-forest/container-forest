# ADR-0026. Panel URLs: environment slugs, names and deployment numbers in the path

- Status: accepted
- Date: 2026-12-08

## Context

The panel addressed environments by id in a query parameter (`/stacks?environment=<guid>`), and stacks and deployments by id in the path (`/stacks/<guid>`, `/deployments/<guid>`). Such links say nothing to a person who reads them in a chat, can't be typed, and the environment of a page depended on a search parameter that some pages had and others didn't. The panel redesign adds layout routes per environment, so the URL scheme has to be settled before it.

Environment names are free text (up to 64 characters, spaces and any script) and can be renamed, so they can't be URL segments themselves. Stack names are already URL-safe and unique within an environment. Containers are already addressed by name, because compose recreates them with new ids.

## Decision

1. Every page about one environment is under `/env/<slug>/…`: `stacks/<name>`, `stacks/<name>/deployments/<number>`, `unmanaged/<name>`, `containers/<name>/logs`, `keys`, and `/env/<slug>` for the environment itself. The `/env/` prefix keeps slugs from clashing with the panel's other top-level paths (`/users`, `/audit`, `/login`, …), so no slug has to be reserved.
2. An environment gets a **slug**: lowercase letters, digits and hyphens, up to 63 characters, unique. It is made from the name when the environment is created and changes only when someone edits it; renaming the environment keeps it, so links stay valid. Earlier slugs are kept (`FormerSlugs`, at most 20) and the panel redirects them to the current one; a slug another environment had before can be taken over, and then its old links lead to the new owner.
3. **Deployments are numbered within their stack** (1, 2, …), assigned when saved, with a unique index on stack and number. The API reads a deployment by number (`GET /api/stacks/{id}/deployments/{number}`).
4. The API keeps addressing everything by id. The panel maps slugs and names to ids from the lists it loads anyway (environments, the environment's stacks); lookups by name in the API can come later if another client needs them.
5. The old URLs stay as redirect-only routes for a few minor releases.

## Consequences

- Links read as what they are (`/env/l1/stacks/ananasik/deployments/48`) and survive renaming an environment.
- A slug is one more thing an administrator may change; changing it redirects old links rather than breaking them, as long as no other environment takes the old slug over.
- A deployment's number exists only once it is saved; code that queues deployments gets it from the saved entity. Numbering existing deployments was a data migration (SQLite's `ROW_NUMBER`); slugs of existing environments are filled at start-up, because SQLite can't transform the names.
- Every panel link builds paths through `src/features/navigation/paths.ts`, and pages outside an environment (the audit log, open terminals) need the environment list to link into one.

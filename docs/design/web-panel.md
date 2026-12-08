# Panel screens

Only what isn't visible from a screen's code. Paths are relative to `src/Web`. Shared conventions: [src/Web/CLAUDE.md](../../src/Web/CLAUDE.md).

## Sign-in and users

- Only the dev server's proxy handles `CF_DEV_USER` (`vite.config.ts`); the app's code has no dev authentication.
- `/login`: signing in drops the previous user's cache and puts the response into `meQuery`; signing out drops the cache. A 401 is one message, with no hints about the password policy.
- `search.redirect` accepts only paths on the same site (`/…`, not `//…`) to prevent an open redirect; after signing in, `navigate({ href: redirect ?? "/", replace: true })`.
- Users: every mutation in `src/api/users.ts` invalidates `usersQuery.queryKey`, so both the list and the card refresh. The aggregator's reasons for rejecting a password (`errors` in problem details) are shown as they are, in English, under a translated heading (`PasswordReasons`).
- A user's page (`/users/<id>`) is a header and tabs, like a stack's: *Profile* (lockout, name, access), *Roles*, *Security* (two-factor, passkeys, signing keys), *Tokens*. The cards are in `src/components/users/user-cards.tsx`.
- **System settings** (`/admin/settings`, `SettingsLayout` in `src/components/layout/settings-layout.tsx`: a section menu, each section a child route): *Sign-in* (`SignInSettingsCard`), *Resource usage*, *Image updates*, *Backup*. These are settings of the whole installation, so they left the users, environments and connections lists.
- **My account** (`/me`, the same `SettingsLayout`): *Account and security* (`/me`), *Discord*, *API tokens*, *Appearance*. The old `/account`, `/discord` (with its `linked` / `error` search, which the aggregator still sends after Discord's sign-in), `/tokens` and `/appearance` redirect there.
- **Administration** has six items: environments, repositories (with git connections as a tab), users, notifications, the audit log (with open terminals as a tab) and system settings.

## URLs

ADR-0026. Everything about one environment lives under `/env/<slug>/`, with names instead of ids; filters and `from` stay in the query string. Link builders are in `src/features/navigation/paths.ts`.

| Page | Path |
|---|---|
| Home, across environments | `/` |
| Environment, its tabs | `/env/<slug>`, `…/policy` (`access`, `registries`, `agent`) |
| Stacks | `/env/<slug>/stacks` |
| Stack, its history, a deployment | `/env/<slug>/stacks/<name>`, `…/deployments`, `…/deployments/<number>` |
| Unmanaged stack | `/env/<slug>/unmanaged/<name>` |
| Containers, a container's tabs | `/env/<slug>/containers`, `…/containers/<name>/logs` (`metrics`, `terminal`) |
| SOPS keys | `/env/<slug>/keys` |

- The layout route `routes/_authed/env/$env/route.tsx` resolves the slug against `environmentsQuery` once and puts `environmentId` into the route context; a former slug (`formerSlugs`) redirects to the same path under the current one, and an unknown one shows "no such environment". A miss in the cached list is asked again once, so a link to an environment created or re-slugged a moment ago works. `env/$env/stacks/$stack/route.tsx` does the same for a stack name (`stackId` in the context) with `stacksQuery`. A deployment's number becomes its id through `deploymentIdByNumberQuery`; the deployment itself is still `deploymentQuery`, which live updates refresh.
- Components shown only under `/env/$env` take the slug from `useEnvironmentSlug()`; pages elsewhere (the audit log, open terminals) look it up with `slugOf`, and an object of an environment the user can't see gets no link.
- **Old URLs** (`/stacks?environment=<id>`, `/stacks/<id>`, `/stacks/<id>/deployments`, `/deployments/<id>`, `/stacks/unmanaged/<id>/<name>`, `/containers?environment=<id>`, `/containers/<id>/<name>/…`, `/keys`, `/environments/<id>`) are redirect-only routes (`src/features/navigation/legacy.ts`) that keep the filters. No code links to them.
- `/` is the home page ([Home](#home)); a user who sees no environment gets a sentence there instead.
- Editing an environment's slug (*Edit environment*) moves the open page to the new slug (`withEnvironmentSlug`).

## Home

`/` (`src/routes/_authed/index.tsx`) covers every environment the user sees. `useHomeData` (`src/components/home/use-home-data.ts`) loads each environment's stacks, and, from online agents, its containers (polled every 15 s, every minute while live: older agents send no container events) and unmanaged stacks, plus `GET /api/deployments/overview` (`deploymentOverviewQuery`: the newest deployments across the visible stacks and the latest of each; deployment and stack events make it stale). The rules are plain functions in `src/features/home/model.ts`:

- **Health** of a stack (`stackHealth`): red when its latest deployment failed or a container crashed (dead, restarting, or exited with a non-zero code; exit 0 is a finished job), amber when held at an older commit, partly running or unhealthy (Docker's `(unhealthy)` in the status text), grey when not deployed or without containers.
- **Environment cards:** a square per stack, worst first, and a line with the counts of failing and amber ones, or why there are none (agent offline, not enrolled).
- **Needs attention** (`attentionOf`): agents that were online before and are offline now, stacks whose latest deployment failed, crashed and unhealthy containers, held stacks; red ones first, each with the link that helps (the deployment, the log, the stack).
- **Pinned** stacks (the same pins as the sidebar), **Recent deployments**, and for administrators **Activity**, the audit log's five newest entries.
- **Search** (`HomeSearch`, rules in `src/features/search/model.ts`): typing anywhere on the page (or `/`) starts it, unless a field, dialog or menu has the keys. Stacks (managed and unmanaged), containers (by name or image), environments (by name or slug) and the panel's pages, grouped, at most 6 per group, names that start with the query first; only what has loaded is searched. The arrows and Enter pick one; Esc clears. It is an ARIA combobox: focus stays in the field.
- **Sidebar counts:** *Home* shows the number of things needing attention, *Stacks* the environment's stacks, *Containers* its crashed and unhealthy ones. The sidebar asks nothing of the agents itself (`fetchAgents: false`): containers come from the cache the open page filled.

## Navigation, appearance, PWA

- **Navigation:** `SidebarContent` (`src/components/layout/app-sidebar.tsx`). The current environment comes from the path (`environmentPathOf`, `src/features/navigation/model.ts`; the `/env/$env` route remembers it in `localStorage` `cf-environment`), elsewhere the remembered one, else the first. Switching environments stays in the same section. Below the environment's items come *Pinned* stacks (the pin button in a stack's header, any environment, at most 10), then *Administration*, which folds and stays folded unless the open page is in it. The user's own pages (account, Discord, tokens, appearance), the language and theme, folding the sidebar and signing out are in the menu on the user's name at the bottom (`UserMenu`). Ctrl B (⌘ B) turns the sidebar into an icon rail and back. Pins, the folded group and the rail are per browser (`localStorage` `cf-pinned-stacks`, `cf-admin-open`, `cf-sidebar-rail`; `src/features/navigation/sidebar.ts`). Stack, container and key pages have no environment picker of their own, only the name in the header.
- **Back links:** a detail page's back link returns to where it was opened from. The origin is the `from` search param (`src/features/navigation/back.ts`), not history state, so it survives a reload and a new tab: `stack:<name>` (a managed stack's containers and deployments in the same environment, including the deployment its *Deploy* button starts), `unmanaged:<name>` (an unmanaged stack's containers) and `audit` (every target the audit log links to). Container pages keep it between *Logs* and *Metrics*, and approving a commit or rolling back carries it to the new deployment. Without one, or with one that doesn't fit the page (another stack's name), the link leads to the page's own list. Lists (containers, stacks, audit, users, environments) remember their last filters in memory (`useRememberListSearch`), and back links restore them; containers and stacks only for the same environment. `BackLink` and `useBack` (`src/components/navigation/back-link.tsx`) render it.
- **Theme:** light and dark, following the device by default. `ThemeToggle` next to the language (the user menu, sign-in) stores the choice in `localStorage` `cf-theme`; a choice equal to the device's theme is erased, and the panel follows the device again (`src/features/theme/model.ts`). `public/theme-init.js` sets the `dark` class before the first paint by the same rule (a separate file: the CSP blocks inline scripts). Colour themes: *Forest* (our own, the default), *Meadow* (light on pale green instead of white with its own tones; dark is Catppuccin Mocha with green) and three based on the [Catppuccin](https://github.com/catppuccin/palette) palette (MIT): *Lilac* (Latte / Macchiato, mauve, deepened to `#6411d0` / `#aa71f2`), *Lake* (Latte / Frappé, blue, deepened to `#0947c3` / `#7196ea`), *Sunset* (Latte / Mocha, peach). Each has a light and a dark variant, so the theme toggle works in any of them. You pick one from the mushrooms on the little meadow at the bottom of the *Colour theme* card on the *Appearance* page (`/me/appearance`) (`PalettePicker`: each mushroom's cap is its theme's accent because the `<svg>` has its own `data-palette`; the meadow uses the current theme's colours; the chosen one is highlighted), stored in `localStorage` `cf-palette`, as the `data-palette` attribute on `<html>` (also set by `theme-init.js`); the themes' CSS variables are in `src/styles.css`, the preview and browser bar colours in `paletteSwatches`. In light Latte, buttons have enough contrast (WCAG AA ≥ 4.5): deepened mauve and blue (7.3 and 7.8), peach deepened to `#c64e09` with white; Latte's green (3:1) wasn't used.
- **Seasonal backdrop:** `SeasonalBackdrop` (`src/features/seasons/model.ts`): leaves, butterflies with poplar fluff, falling leaves or snowflakes depending on the season. The *Appearance* page (`/me/appearance`, in *My account*; a browser setting, not an environment one, so not in the environment's *Settings*) has the *Seasonal backdrop* card and *Colour theme* below it: on/off, the season (by the calendar, or one for the whole year; the same list has *Downpour*, heavy rain the calendar never turns on: dense, long, thick slanting streaks, slow and muted so they don't tire the eyes). Everything is on by default; the setting is `localStorage` `cf-backdrop` (the old `cf-season` is migrated, the former weather `rain` field is ignored). Snowflakes, fluff and the downpour have separate colours in the light theme. Density is `density` (particles per 100,000 px²) within `minCount`/`maxCount`: on Full HD that's ~45 leaves, ~105 snowflakes, ~85 bits of fluff and ~18 butterflies, and up to 240 streaks in a downpour.
- With `prefers-reduced-motion` and in a hidden tab the backdrop doesn't draw. It shows only through transparent areas: cards and the sidebar cover it, and it must stay that way.
- **PWA:**
  - `scripts/pwa-icons.sh` renders the icons in `public/icons` from `public/logo.svg` and `pwa/*.svg`; the PNGs are committed.
  - The service worker is the `pwa/sw.js` template, which the `pwaServiceWorker` plugin in `vite.config.ts` completes at build time with the list of all the version's files. The cache is named by the list's hash, and the old one is deleted.
  - The SW never touches `/api/*`, `/hubs/*`, non-GET requests or other origins; navigation is network first, falling back to the cached `index.html`.
  - It's registered only in a production build (`setUpApp` in `src/features/pwa/model.ts`). Offline, `_authed` shows `ConnectionError` and reloads itself on the `online` event.
  - To check locally: `npm run build && npm run preview`. Caddy serves the manifest as `application/manifest+json`; `sw.js` and the icons are `no-cache`.

## Stack page

A managed stack's page is a header and tabs, each tab a child route of `routes/_authed/env/$env/stacks/$stack/route.tsx`, so it has its own URL:

- **Header** (`StackHeader`, `src/components/stacks/stack-header.tsx`, on every tab): name, a status pill (`stackStatusOf`: deploying, held, not deployed, or running n/m of the stack's containers), the deployed commit, branch, compose file and time, and the actions: *Deploy* with *Deploy and pull images* in its menu, *Restart*, and *Down* behind ⋯. A deployment opens its page; restart and down show compose's output in a dialog. A rollback hold is a banner under the header.
- **Tabs** (`visibleStackTabs`): *Overview* (containers, resource usage, latest deployments), *Deployments* (the history with its status filter), *Secrets*, *Automation* (deploy on push, restart after file changes, the deploy hook, image updates and the image hook), *Policy* (signed commits and image digests, compose policy allowances), *Settings* (source, removing the stack). A system stack has only *Overview*, *Deployments* and *Settings*; *Policy* is hidden from someone who can neither deploy nor see allowances.
- The cards themselves are in `src/components/stacks/stack-cards.tsx` and the components they were before.
- A single deployment's page (`…/deployments/<number>`) is under the same route but keeps its own header, without the tabs.

## Containers and logs

- A container's pages share the layout `env/$env/containers/$container/route.tsx`: `PageHeader` (state, image, stack, status) and `ContainerTabs` (`RouteTabs`; the active tab comes from the route), so the tab routes render only their content.
- Shared components: `ContainerTable` (the containers screen and `StackContainersCard` on managed and unmanaged stack pages), `StackQuickActions` (the same order of icons as for containers).
- `/env/<slug>/containers`: filters in search params (`stack`, `state`, `q`). Polling stays on even with a live connection because older agents don't send events (`pollingInterval`). Which buttons are available follows the aggregator's `ContainerCommand` rules. Result messages are kept as translation keys so switching the language translates them.
- Removing a container is the fifth button of `ContainerTable`, only with `canRemove` and for a stopped container. Its confirmation has no stop timeout (`takesStopTimeout`).
- `/env/<slug>/stacks`: filters in search params, as on the containers screen. `kind` is all, managed or unmanaged; `state` is running (a managed stack deployed, an unmanaged one with containers) or not; `q` searches by name, repository, branch, compose file and directory. The rules are `filterStacks` and `filterUnmanagedStacks` in `src/features/stacks/model.ts`. *Refresh* rereads both lists.
- Unmanaged stacks (ADR-0016) are a section under the table on the stacks page, `UnmanagedStacksSection`, and the stack page `/env/<slug>/unmanaged/<name>`; details in [unmanaged-stacks.md](unmanaged-stacks.md#panel).
- Logs (`/env/<slug>/containers/<name>/logs`; the container is addressed by name, so the link survives compose recreating it):
  - The container in the path is a name, not an id, so the link survives compose recreating the container.
  - `containerLogsQuery` takes the tail (`tail`) the first time, and each refetch only lines with `since` = the latest time among those loaded, appending them (`mergeLines`). A different `tail` is a different key and a fresh load.
  - The `since` boundary is inclusive, so lines with the same time are dropped when they match (stream + text) one already loaded.
  - `src/features/container-logs/ansi.ts` parses ANSI colours; the 16 basic ones are the CSS variables `--ansi-0…15`. Without colours, and in search, copying and the downloaded file, escape sequences are stripped.
  - The request isn't retried for 404, 501 (an agent that can't read logs) and 503: otherwise the screen would sit on *Loading* for a long time.
  - *Live* (the search param keeps its old name `auto`) follows the log (ADR-0022): `runLive` in the screen calls `followLogs` (`src/features/container-logs/live.ts`: `fetch` with a small `SseParser`, not `EventSource`, which hides the status of a refused follow) from `nextSince` of the loaded lines and writes what comes into the query's data (`appendLines`), so the screen shows one list either way. It reconnects at once when the aggregator ends the stream (every 5 minutes), every 5 s while the container is stopped (`end`) and after a failure; an agent answering 501 makes the screen poll every 5 s instead. Skipped lines (`droppedLines`) add up in a notice. A stream isn't a query, so this is the one `fetch` started from `useEffect`.

## Terminal

ADR-0022, [containers.md](containers.md#terminals). The *Terminal* tab of a container (`/env/<slug>/containers/<name>/terminal`, in `ContainerTabs` only with `canExec` or `canAttach` from the containers list; `availableModes` gives *Exec* and *Attach*); `ContainerTerminal` in `src/components/terminal`, frames and parsing in `src/features/terminal/model.ts`.

- **xterm.js** (`@xterm/xterm`, `@xterm/addon-fit`, `@xterm/addon-search`, `@xterm/addon-web-links`) is loaded only with this route's lazy chunk. The terminal is dark in both themes. `FitAddon` follows a `ResizeObserver` on its box, and each new size is sent as a resize frame.
- **Nothing opens on its own:** the session starts with *Connect* (every session is audited). The command field is split by `parseCommand` (spaces, quotes, no shell expansion); empty means bash, or sh without bash (`DEFAULT_COMMAND`). *User* is optional.
- **Refusals:** the socket asks for the subprotocol `cf-terminal`, so a refusal arrives as an error frame and the close code 4000 + status; `refusalMessageKey` gives the panel's own text, with the aggregator's English detail under it. An exit frame shows the exit code; an error frame before a close (idle, too long, the agent gone) is shown as the reason.
- **Attach** joins the main process from now on; *Type into the console* is offered only with `canExec`, otherwise it is read-only (xterm's `disableStdin`, no resize frames). The screen says that Ctrl+C goes to that process. For a process without a TTY (the *started* frame) xterm gets `convertEol`, or bare `\n` line ends would draw a staircase.
- **Idle warning:** the *idle warning* frame shows a banner counting down to the close, with *Stay connected* (a keep-alive frame); any input or output hides it. A session the server ended itself shows why from the close reason (`serverCloseKey`: idle, too long, closed by an administrator) instead of *The connection was lost*.
- **Search and links:** *Search* (or Ctrl+Shift+F in the terminal; plain Ctrl+F belongs to the program) opens a field over the terminal: Enter and the arrows find the next and previous match in the scrollback, Esc closes it. URLs in the output are links (`WebLinksAddon`), opened in a new tab without `window.opener`.
- **Touch keys:** below `md`, a bar with Ctrl (a toggle for the next letter, `withControl`), Esc, Tab, arrows, ^C and ^D.
- The session's content lives only in xterm's buffer; leaving the page closes the socket and ends the shell.
- **Tokens:** `TokenOptionsFields` has the exec box (cleared and disabled by *Read-only*, like *Decrypt secrets*); the CLI approval page ticks it when `execRequested`.

## Open terminals

`/audit/terminals` (administrators; the *Open terminals* tab of the audit log; `/terminals` redirects there): `openTerminalsQuery` polls every 5 s, with who holds each session, the container and environment, exec / attach with input / watching (`sessionKindKey`), the program as audited, when it was opened and how long it has been open (`sessionLength`, ticking every second). *Close* asks first (`ConfirmAction`) and calls `DELETE /api/terminals/{id}`.

## Resource usage

ADR-0017, [metrics.md](metrics.md). Components are in `src/components/metrics`, logic without React in `src/features/metrics/model.ts`.

- **Where:** the *Metrics* tab of a container (`/env/<slug>/containers/<name>/metrics`, next to *Logs*: `ContainerTabs`; the container is a name, so its history stays readable after it is gone), `StackMetricsCard` on a managed stack's page, `UnmanagedStackMetricsCard` on an unmanaged one's (the same view without deployment markers), `EnvironmentMetricsCard` on an environment's page, and `MetricsSettingsCard` (retention and alert thresholds) in the system settings (`/admin/settings/resource-usage`). The range is a search param on the container tab and local state in the cards; `RangePicker` sits above the graphs it scopes.
- **Queries:** `containerMetricsQuery`, `stackMetricsQuery`, `unmanagedStackMetricsQuery`, `environmentMetricsQuery`, `currentMetricsQuery` (the disks list), all under the `metrics` key, so container events don't refetch them. They poll: every 10 s for an hour or less (raw samples), every minute for longer ranges.
- **Graphs** (`MetricChart`): one measure per graph and one axis; 2px lines, a 10% wash for a single series, stacked areas for parts of a whole (host CPU by kind, a stack's containers, an environment's stacks). A crosshair tooltip lists every series, values first. Two or more series get a legend with the latest values. CPU axes reach at least 100 % (`minTop`, so an idle container doesn't get Recharts' 0…4 scale) and counts have whole-number ticks (`integer`). Byte and rate axes step in round binary units (`binary`, `binaryTicks`: 50 MiB, 10 KiB/s rather than Recharts' decimal 47.7 MiB, 5.4 KiB/s); a scale that would pass 999 of a unit goes to 1024 of it in quarters (256 KiB … 1 MiB), so no tick reads "1000 KiB/s", which is too wide for the axis. Limits (memory, CPU quota, host total) are a muted reference line, and deployments are vertical lines (red for a failed one). Stacked graphs name the seven busiest series and sum the rest as *Other* (`stackRows`); keys follow the series' names, not their rank, so a container keeps its colour.
- **Colours:** `seriesColors` (and `--series-1…8` in `styles.css` for legend swatches) are the dataviz reference palette, the same in every panel palette, validated against the card surfaces for colour-vision deficiency. Three light-mode colours are below 3:1 against the surface, which is why the legends carry values and the stack card has a table of its containers.
- Numbers in the generated types are `number | string` (the OpenAPI document allows both); the model reads every value through `Number`.

## Environments

- The environment page is the pathless layout `env/$env/_settings.tsx`: a header (name, privacy, agent state, slug, host, agent version, last seen, *Edit environment*) and the tabs *Overview* (agent, resource usage), *Compose policy*, *Access*, *Registries* and *Agent* (enrollment, removal), each a route under `_settings/`. Their cards are in `src/components/environments/environment-cards.tsx`.
- **The enrollment token is shown once:** only the state of the component that got the response holds it (the creation dialog or the *Agent enrollment* section), not the Query cache, the URL or history state. Mutations carrying a token or a registry password have `gcTime: 0` and are reset right after success, so the response and variables don't stay in the mutation cache. The credentials form is cleared after saving.
- A new token when one has been issued or an agent is enrolled asks for confirmation: the old one stops working, and an agent with the new one will replace the current one.
- Files for the host: `compose.yaml` is `deploy/agent/compose.yaml` itself, embedded at build time (`import … from "@deploy/agent/compose.yaml?raw"`; the `@deploy` alias and `server.fs.allow` are in `vite.config.ts`), so the screen can't drift from the file in the repository. The token goes only into `.env` (`agentEnvFile`), not into the compose file, which people may commit.

## Keys

- `/env/<slug>/keys` (`src/routes/_authed/env/$env/keys.tsx`): an environment's age keys, creating a stack's key, and the how-to. Below the keys, `RecoveryKeysSection` (`src/components/keys`, ADR-0024): the recovery keys of every environment and of this one (removed ones dimmed), registering one (name, public key, description, *every environment* for administrators) and removing one, both after `ConfirmIdentityDialog`; and the re-encrypt dialog: a dry run for the environment's repositories (`POST /api/reencryptions`, optionally dropping unregistered keys), then a commit with the heads it saw (`expectedHeads`), showing per branch the status, the key changes, files with a new data key, files left out, and the removed keys whose secrets must change. The model (`recoveryKeysFor`, `reencryptionChanges`, `expectedHeads`) is in `src/features/keys/model.ts`.

## Passkeys, tokens, repositories

- **Two-factor** (ADR-0019, `src/components/two-factor`, `src/features/two-factor/model.ts`, `src/api/two-factor.ts`): on `/login` a 202 from the password step replaces the form with `TwoFactorLoginStep` (the app's code or a recovery code) and aborts the waiting passkey ceremony. `TwoFactorCard` under *Account* draws the QR code from `uqr`'s module matrix as SVG on a white background in any theme; the key and the recovery codes live only in component state, and the mutations have `gcTime: 0`. `ConfirmIdentityDialog` asks for the code too when `me.twoFactorEnabled`. With `me.twoFactorSetupRequired` the `_authed` layout redirects every page to `/me`. For administrators: the *2FA* badge, `UserTwoFactorCard` (reset, on the user's *Security* tab) and `SignInSettingsCard` in the system settings (required for administrators, for all users, the code after Discord).
- **Passkeys** (ADR-0009): the model is `src/features/passkeys/model.ts`; `NotAllowedError`/`AbortError` mean the person cancelled, not an error. On `/login` the autofill ceremony starts in a `useEffect` with an `AbortController` (an exception to "no fetch in useEffect": it isn't loading data but a ceremony that has to wait until a field is focused), and the button cancels it first; *Remember me* is read when a key is picked.
- **API tokens:** a token is shown once in the creation dialog, only in component state, and the mutation with `gcTime: 0` is reset right after success. `TokenTable` is shared with the tokens card on a user's screen (`UserTokensCard`, where an administrator can only revoke).
- **Repositories and connections:** administrators and editors see the *Repositories* link (`canSeeRepositories`); *Git connections* is a tab of the repositories page for administrators (`/repositories/connections`; `/git-connections` redirects there). `RepositoryFields` checks that a URL is under the prefix with the same logic as the aggregator (`coversUrl`, `src/features/git-connections/model.ts`). The `PUBLIC_REPOSITORY` value means no connection. A connection's token is handled like a registry password: mutations with `gcTime: 0`. `WebhookSection` is shared by repositories and connections.

## Rollback

ADR-0018. A successful deployment's screen offers *Roll back to this commit* when its commit isn't the deployed one and the user may deploy (`canRollbackTo`, `src/features/stacks/model.ts`); the new deployment keeps the back link. A rejected rollback's *Approve and deploy* retries it as a rollback with `approve`. A held stack's page shows a banner under the header on every tab (`HoldBanner`), with *Release the hold* for an Editor.

## Secrets

ADR-0020, `src/components/secrets/stack-secrets-card.tsx`, `src/features/secrets/model.ts`, `src/api/secrets.ts`.

- `StackSecretsCard` on a stack's screen lists the stack's sops files for everyone who sees the stack (`stackSecretsQuery`): format, who each is encrypted for, the selectors of a partly encrypted file, the last commit. *Reveal* (at the head or a commit picked from `stackSecretHistoryQuery`) asks for a confirmation through `ConfirmIdentityDialog` and reuses it for `CONFIRMATION_REUSE_MS`; a 422 offers *Reveal without the integrity check* (`ignoreMac`).
- Plain text lives only in the card's state, never in Query: the mutations have `gcTime: 0`. The viewer masks the values encrypted in git (`segments` over `encryptedValues`) until *Show values*, offers *Copy* and a download made in the browser (`Blob`), and closes after `REVEAL_IDLE_MS` without input or when the tab is hidden.
- The editor (only at the head, for `isEditable` files: the text formats, and binary-format ones that decode as UTF-8 without NUL) sends a dry run first and shows `lineDiff`, each line masked by the ranges of its side (`encryptedValues` of the reveal for old and unchanged lines, of the dry run for added ones), a change of recipients, and the values that would be plain in git, which need a checkbox (`allowPlainValues`); then *Commit and deploy*, with a link to the deployment.

## Image updates

ADR-0015, `src/components/images`, `src/features/images/model.ts`, `src/api/images.ts`.

- On a stack's screen: `ImagePoliciesCard` (policies, the last check's state, *What would change* for everyone who sees the stack; *Check now*, pinning a tag, unpinning, changing and removing for an Editor; the latest update commits) and `ImageHookCard` (the token is shown once, only in component state; the mutation has `gcTime: 0`).
- In the connection dialog: `PushTokenSection`, the write token next to the access token.
- In the system settings (`/admin/settings/image-updates`) an administrator sees `ImageUpdatesAdminCard`: the aggregator's public key with copy and rotate, retired keys, registry polling and its interval (fields set by the aggregator's environment are locked).

## Backup

`/admin/settings/backup`, administrators only (`src/routes/_authed/admin/settings/backup.tsx`; the old `/backup` redirects there, `src/components/backup`, `src/features/backup/model.ts`). The state and *Back up now*, the settings form, the latest runs. A field set by an environment variable is shown but can't be edited. A secret never comes from the aggregator: an empty field keeps the stored key, and the field is cleared after saving. *Save* first opens the identity confirmation dialog (`ConfirmIdentityDialog`, shared with adding a passkey), whose token goes in the same request. Description: [settings and backup](backup.md).

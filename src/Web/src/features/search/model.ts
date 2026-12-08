import { storedState } from "@/features/navigation/sidebar";
import { type Container, isActionAvailable } from "@/features/containers/model";
import type { Environment } from "@/features/environments/model";
import { type EnvironmentData, type Health, type PlacedDeployment, containerHealth, stackHealth } from "@/features/home/model";
import type { Stack } from "@/features/stacks/model";

/** Pages that are not about one environment, as search results; `admin` ones only for administrators. */
export const searchPages = [
  { key: "environments", to: "/environments", admin: true },
  { key: "repositories", to: "/repositories", admin: false },
  { key: "users", to: "/users", admin: true },
  { key: "notifications", to: "/notifications", admin: true },
  { key: "audit", to: "/audit", admin: true },
  { key: "terminals", to: "/audit/terminals", admin: true },
  { key: "systemSettings", to: "/admin/settings", admin: true },
  { key: "account", to: "/me", admin: false },
  { key: "tokens", to: "/me/tokens", admin: false },
  { key: "discord", to: "/me/discord", admin: false },
  { key: "appearance", to: "/me/appearance", admin: false },
] as const;
export type SearchPage = (typeof searchPages)[number];

/** Where the query matched in the shown name, to underline it. */
export type Match = readonly [start: number, end: number];

export type SearchResult =
  | { kind: "stack"; key: string; environment: Environment; stack: Stack; health: Health; match: Match }
  | { kind: "unmanaged"; key: string; environment: Environment; name: string; match: Match }
  | { kind: "container"; key: string; environment: Environment; container: Container; health: Health; match: Match | undefined }
  | { kind: "environment"; key: string; environment: Environment; match: Match | undefined }
  | { kind: "page"; key: string; page: SearchPage; label: string; match: Match }
  | { kind: "image"; key: string; environment: Environment; image: string; containers: number; match: Match }
  | ActionResult;

/** What a container result can do from the search: pages to open, and actions that open their confirmation there. */
export const containerActions = ["logs", "metrics", "terminal", "restart", "stop", "start"] as const;
export type ContainerSearchAction = (typeof containerActions)[number];

/** The stack's tabs, as actions of a stack result. */
export const stackActions = ["deployments", "secrets", "automation", "settings"] as const;
export type StackSearchAction = (typeof stackActions)[number];

/** Actions that change a container: the search opens the container's page with its confirmation (`?do=`), never runs one. */
export const confirmedContainerActions = ["restart", "stop", "start"] as const;
export type ConfirmedContainerAction = (typeof confirmedContainerActions)[number];

export type ActionResult =
  | { kind: "action"; key: string; environment: Environment; target: "container"; container: Container; action: ContainerSearchAction; match: Match | undefined }
  | { kind: "action"; key: string; environment: Environment; target: "stack"; stack: Stack; action: StackSearchAction; match: Match | undefined };

export interface SearchGroup {
  kind: "actions" | "stacks" | "containers" | "images" | "environments" | "pages";
  results: SearchResult[];
}

/** Results per group; the rest is one more letter away. */
export const SEARCH_GROUP_LIMIT = 6;

/** Where `query` (lower case) occurs in `text`, ignoring case. */
export function matchOf(text: string, query: string): Match | undefined {
  const at = text.toLowerCase().indexOf(query);
  return at < 0 ? undefined : [at, at + query.length];
}

/** The actions a container offers here: its pages, and the state changes the user may make right now. */
export function containerActionsOf(container: Container): ContainerSearchAction[] {
  return containerActions.filter((action) => {
    switch (action) {
      case "logs":
      case "metrics":
        return true;
      case "terminal":
        return (container.canExec || container.canAttach) && container.state === "Running";
      default:
        return isActionAvailable(action, container);
    }
  });
}

/** Actions of a container or stack result (Tab in the search); none for other results. */
export function actionsOf(result: SearchResult): ActionResult[] {
  const { environment } = result as { environment: Environment };
  switch (result.kind) {
    case "container":
      return containerActionsOf(result.container).map((action) => ({
        kind: "action",
        key: `a:${result.key}:${action}`,
        environment,
        target: "container",
        container: result.container,
        action,
        match: undefined,
      }));
    case "stack":
      return stackActions.map((action) => ({
        kind: "action",
        key: `a:${result.key}:${action}`,
        environment,
        target: "stack",
        stack: result.stack,
        action,
        match: undefined,
      }));
    default:
      return [];
  }
}

/**
 * A query that starts with an action's name and a space ("restart redis"): the action and the rest of the query.
 * `label` gives the action's name in the panel's language; the English name always works too.
 */
export function parseVerb(
  query: string,
  label: (action: ContainerSearchAction | StackSearchAction) => string,
): { action: ContainerSearchAction | StackSearchAction; rest: string } | undefined {
  const text = query.trimStart().toLowerCase();
  for (const action of [...containerActions, ...stackActions]) {
    for (const name of new Set([action, label(action).toLowerCase()])) {
      if (text.startsWith(`${name} `) && text.length > name.length + 1) {
        return { action, rest: text.slice(name.length + 1).trim() };
      }
    }
  }

  return undefined;
}

interface Candidate {
  result: SearchResult;
  name: string;
  match: Match | undefined;
}

/** Names that start with the query come first, then shorter names (closer to what was typed), then by name. */
function rank(candidates: Candidate[]): SearchResult[] {
  const starts = (c: Candidate) => (c.match?.[0] === 0 ? 0 : 1);
  return candidates
    .sort((a, b) => starts(a) - starts(b) || a.name.length - b.name.length || a.name.localeCompare(b.name))
    .slice(0, SEARCH_GROUP_LIMIT)
    .map((c) => c.result);
}

/**
 * Stacks (managed and unmanaged), containers (by name or image), images, environments (by name or slug) and pages
 * whose name contains the query, grouped in that order; a query that starts with an action's name puts that action
 * on the matching containers and stacks first. Only what has loaded is searched: an offline agent's containers aren't.
 */
export function search(
  rawQuery: string,
  data: readonly EnvironmentData[],
  latest: readonly PlacedDeployment[] | undefined,
  pageLabel: (page: SearchPage) => string,
  isAdmin: boolean,
  actionLabel: (action: ContainerSearchAction | StackSearchAction) => string = (action) => action,
): SearchGroup[] {
  const query = rawQuery.trim().toLowerCase();
  if (query === "") {
    return [];
  }

  // "restart redis": that action on what matches the rest, before what matches the whole query.
  const verb = parseVerb(query, actionLabel);
  const actions: Candidate[] = [];
  if (verb) {
    for (const { environment, stacks: managed, containers: running } of data) {
      for (const container of running ?? []) {
        const match = matchOf(container.name, verb.rest);
        if (match && (containerActionsOf(container) as string[]).includes(verb.action)) {
          const result: ActionResult = {
            kind: "action",
            key: `a:c:${environment.id}:${container.name}:${verb.action}`,
            environment,
            target: "container",
            container,
            action: verb.action as ContainerSearchAction,
            match,
          };
          actions.push({ result, name: container.name, match });
        }
      }

      for (const stack of managed ?? []) {
        const match = matchOf(stack.name, verb.rest);
        if (match && (stackActions as readonly string[]).includes(verb.action)) {
          const result: ActionResult = {
            kind: "action",
            key: `a:s:${stack.id}:${verb.action}`,
            environment,
            target: "stack",
            stack,
            action: verb.action as StackSearchAction,
            match,
          };
          actions.push({ result, name: stack.name, match });
        }
      }
    }
  }

  const latestByStack = new Map((latest ?? []).map((d) => [d.stackId, d]));
  const stacks: Candidate[] = [];
  const containers: Candidate[] = [];
  const environments: Candidate[] = [];
  const images: Candidate[] = [];
  for (const { environment, stacks: managed, unmanaged, containers: running } of data) {
    for (const stack of managed ?? []) {
      const match = matchOf(stack.name, query);
      if (match) {
        const health = stackHealth(stack, latestByStack.get(stack.id), running);
        stacks.push({ result: { kind: "stack", key: `s:${stack.id}`, environment, stack, health, match }, name: stack.name, match });
      }
    }

    for (const stack of unmanaged ?? []) {
      const match = matchOf(stack.name, query);
      if (match) {
        const key = `u:${environment.id}:${stack.name}`;
        stacks.push({ result: { kind: "unmanaged", key, environment, name: stack.name, match }, name: stack.name, match });
      }
    }

    for (const container of running ?? []) {
      const match = matchOf(container.name, query);
      if (match || container.image.toLowerCase().includes(query)) {
        const key = `c:${environment.id}:${container.name}`;
        const health = containerHealth(container);
        containers.push({ result: { kind: "container", key, environment, container, health, match }, name: container.name, match });
      }
    }

    const byImage = new Map<string, number>();
    for (const container of running ?? []) {
      byImage.set(container.image, (byImage.get(container.image) ?? 0) + 1);
    }

    for (const [image, count] of byImage) {
      const match = matchOf(image, query);
      if (match) {
        const key = `i:${environment.id}:${image}`;
        images.push({ result: { kind: "image", key, environment, image, containers: count, match }, name: image, match });
      }
    }

    const match = matchOf(environment.name, query);
    if (match || environment.slug.includes(query)) {
      environments.push({ result: { kind: "environment", key: `e:${environment.id}`, environment, match }, name: environment.name, match });
    }
  }

  const pages: Candidate[] = [];
  for (const page of searchPages) {
    const label = pageLabel(page);
    const match = matchOf(label, query);
    if (match && (isAdmin || !page.admin)) {
      pages.push({ result: { kind: "page", key: `p:${page.key}`, page, label, match }, name: label, match });
    }
  }

  const groups: SearchGroup[] = [
    { kind: "actions", results: rank(actions) },
    { kind: "stacks", results: rank(stacks) },
    { kind: "containers", results: rank(containers) },
    { kind: "images", results: rank(images) },
    { kind: "environments", results: rank(environments) },
    { kind: "pages", results: rank(pages) },
  ];
  return groups.filter((g) => g.results.length > 0);
}

/** A result chosen in the search, remembered in this browser to offer again before anything is typed. */
export interface RecentPick {
  key: string;
  name: string;
  details?: string;
  /** The panel URL it opened. */
  href: string;
}

export const MAX_RECENT_PICKS = 6;

function parseRecent(raw: unknown): RecentPick[] | undefined {
  if (!Array.isArray(raw)) {
    return undefined;
  }

  return raw
    .filter(
      (r): r is RecentPick =>
        typeof r?.key === "string" &&
        typeof r?.name === "string" &&
        typeof r?.href === "string" &&
        // Only paths of this panel: the list must never send anyone elsewhere.
        r.href.startsWith("/") &&
        !r.href.startsWith("//") &&
        (r.details === undefined || typeof r.details === "string"),
    )
    .slice(0, MAX_RECENT_PICKS);
}

export const recentPicksState = storedState("cf-search-recent", parseRecent, []);

/** Puts a pick first, without duplicates, keeping at most `MAX_RECENT_PICKS`. */
export function rememberPick(recent: readonly RecentPick[], pick: RecentPick): RecentPick[] {
  return [pick, ...recent.filter((r) => r.key !== pick.key)].slice(0, MAX_RECENT_PICKS);
}

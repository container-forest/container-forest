import type { Container } from "@/features/containers/model";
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
  | { kind: "page"; key: string; page: SearchPage; label: string; match: Match };

export interface SearchGroup {
  kind: "stacks" | "containers" | "environments" | "pages";
  results: SearchResult[];
}

/** Results per group; the rest is one more letter away. */
export const SEARCH_GROUP_LIMIT = 6;

/** Where `query` (lower case) occurs in `text`, ignoring case. */
export function matchOf(text: string, query: string): Match | undefined {
  const at = text.toLowerCase().indexOf(query);
  return at < 0 ? undefined : [at, at + query.length];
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
 * Stacks (managed and unmanaged), containers (by name or image), environments (by name or slug) and pages whose name
 * contains the query, grouped in that order. Only what has loaded is searched: an offline agent's containers aren't.
 */
export function search(
  rawQuery: string,
  data: readonly EnvironmentData[],
  latest: readonly PlacedDeployment[] | undefined,
  pageLabel: (page: SearchPage) => string,
  isAdmin: boolean,
): SearchGroup[] {
  const query = rawQuery.trim().toLowerCase();
  if (query === "") {
    return [];
  }

  const latestByStack = new Map((latest ?? []).map((d) => [d.stackId, d]));
  const stacks: Candidate[] = [];
  const containers: Candidate[] = [];
  const environments: Candidate[] = [];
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
    { kind: "stacks", results: rank(stacks) },
    { kind: "containers", results: rank(containers) },
    { kind: "environments", results: rank(environments) },
    { kind: "pages", results: rank(pages) },
  ];
  return groups.filter((g) => g.results.length > 0);
}

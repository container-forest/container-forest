import type { Environment } from "@/features/containers/model";

/**
 * Where the panel's pages about one environment live: `/env/<slug>/…`, with the stack, container and deployment by
 * name or number rather than by id (docs/design/web-panel.md#urls). The ids the API takes are looked up from the
 * lists the panel loads anyway.
 */

/** How a slug in the URL resolves: the environment, one that had this slug before (redirect), or none. */
export type SlugMatch =
  | { kind: "found"; environment: Environment }
  | { kind: "moved"; slug: string }
  | { kind: "missing" };

export function matchEnvironmentSlug(environments: readonly Environment[], slug: string): SlugMatch {
  const environment = environments.find((e) => e.slug === slug);
  if (environment !== undefined) {
    return { kind: "found", environment };
  }

  const moved = environments.find((e) => e.formerSlugs.includes(slug));
  return moved === undefined ? { kind: "missing" } : { kind: "moved", slug: moved.slug };
}

/** The same path with another environment slug, for a link that used a former one. */
export function withEnvironmentSlug(href: string, from: string, to: string): string {
  const prefix = `/env/${from}`;
  return href === prefix || href.startsWith(`${prefix}/`) || href.startsWith(`${prefix}?`) ? `/env/${to}${href.slice(prefix.length)}` : href;
}

/** The slug of an environment by id; undefined while the list loads or when the user cannot see it. */
export function slugOf(environments: readonly Environment[] | undefined, environmentId: string): string | undefined {
  return environments?.find((e) => e.id === environmentId)?.slug;
}

export const environmentLink = (env: string) => ({ to: "/env/$env", params: { env } }) as const;

export const stacksLink = (env: string) => ({ to: "/env/$env/stacks", params: { env } }) as const;

export const stackLink = (env: string, stack: string) => ({ to: "/env/$env/stacks/$stack", params: { env, stack } }) as const;

export const stackDeploymentsLink = (env: string, stack: string) =>
  ({ to: "/env/$env/stacks/$stack/deployments", params: { env, stack } }) as const;

// The OpenAPI document types integers as `number | string` (System.Text.Json may read them from strings).
export const deploymentLink = (env: string, stack: string, number: number | string) =>
  ({ to: "/env/$env/stacks/$stack/deployments/$number", params: { env, stack, number: String(number) } }) as const;

export const unmanagedStackLink = (env: string, stackName: string) =>
  ({ to: "/env/$env/unmanaged/$stackName", params: { env, stackName } }) as const;

export const containersLink = (env: string) => ({ to: "/env/$env/containers", params: { env } }) as const;

export const containerLogsLink = (env: string, container: string) =>
  ({ to: "/env/$env/containers/$container/logs", params: { env, container } }) as const;

export const containerMetricsLink = (env: string, container: string) =>
  ({ to: "/env/$env/containers/$container/metrics", params: { env, container } }) as const;

export const containerTerminalLink = (env: string, container: string) =>
  ({ to: "/env/$env/containers/$container/terminal", params: { env, container } }) as const;

export const keysLink = (env: string) => ({ to: "/env/$env/keys", params: { env } }) as const;

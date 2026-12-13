/** The parts of the panel that belong to one environment, in the order the sidebar lists them. */
export const environmentSections = ["stacks", "containers", "keys", "settings"] as const;

export type EnvironmentSection = (typeof environmentSections)[number];

/** Where the current environment is remembered between visits, like the language. */
export const ENVIRONMENT_STORAGE_KEY = "cf-environment";

/** The environment slug and section of a path under `/env/<slug>/`; a stack's pages and deployments count as stacks. */
export function environmentPathOf(pathname: string): { slug: string; section: EnvironmentSection } | undefined {
  const match = /^\/env\/([^/]+)(?:\/([^/]+))?/.exec(pathname);
  if (match === null) {
    return undefined;
  }

  const slug = decodeURIComponent(match[1] ?? "");
  switch (match[2]) {
    case "stacks":
    case "unmanaged":
      return { slug, section: "stacks" };
    case "containers":
      return { slug, section: "containers" };
    case "keys":
      return { slug, section: "keys" };
    default:
      // `/env/<slug>` itself is the environment's own page: its settings.
      return { slug, section: "settings" };
  }
}

/**
 * The environment the sidebar works with: the page's own if the user can see it, else the remembered one, else the
 * first. Undefined only when the user sees no environment at all.
 */
export function chooseEnvironment(
  environments: readonly { id: string }[],
  fromPage: string | undefined,
  remembered: string | undefined,
): string | undefined {
  const visible = (id: string | undefined) => id !== undefined && environments.some((e) => e.id === id);
  if (visible(fromPage)) {
    return fromPage;
  }

  return visible(remembered) ? remembered : environments[0]?.id;
}

export function readRememberedEnvironment(): string | undefined {
  try {
    return localStorage.getItem(ENVIRONMENT_STORAGE_KEY) ?? undefined;
  } catch {
    // Storage can be off (private mode, policies): the first environment is a fine default.
    return undefined;
  }
}

export function rememberEnvironment(id: string): void {
  try {
    localStorage.setItem(ENVIRONMENT_STORAGE_KEY, id);
  } catch {
    // Not remembering is harmless.
  }
}

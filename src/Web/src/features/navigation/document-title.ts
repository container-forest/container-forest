import type { DeploymentStatus, StackStatus } from "@/features/stacks/model";

/** The app's name in a title that has nothing more specific: home, sign-in, `index.html`. */
export const APP_TITLE = "container-forest";

/** Ends every other title. Lowercase on purpose, like the CLI; the PWA's home-screen label stays `Forest`. */
export const TITLE_SUFFIX = "forest";

const SEPARATOR = " · ";

/** What goes in front of a title: a running deployment, a finished one, something unhealthy, an open terminal. */
export type TitleMark = "⟳" | "✓" | "✗" | "●" | ">_";

export function composeTitle(parts: readonly string[], mark?: TitleMark): string {
  const title = parts.length === 0 ? APP_TITLE : [...parts, TITLE_SUFFIX].join(SEPARATOR);
  return mark === undefined ? title : `${mark} ${title}`;
}

interface Entry {
  depth: number;
  order: number;
  title: string;
}

// Every mounted DocumentTitle with its title; the deepest wins, the latest among equals. Effects run children
// first, so the order of registration alone would let a layout override its page.
const entries = new Map<string, Entry>();
let counter = 0;

function apply() {
  let best: Entry | undefined;
  for (const entry of entries.values()) {
    if (best === undefined || entry.depth > best.depth || (entry.depth === best.depth && entry.order > best.order)) {
      best = entry;
    }
  }
  document.title = best?.title ?? APP_TITLE;
}

/** Registers (or updates) one DocumentTitle's title; the returned function removes it. */
export function setTitleEntry(id: string, depth: number, title: string): () => void {
  const existing = entries.get(id);
  entries.set(id, { depth, order: existing?.order ?? ++counter, title });
  apply();
  return () => {
    entries.delete(id);
    apply();
  };
}

/** A deployment's page: spinning while it runs, then how it ended (a cancelled one gets nothing). */
export function deploymentTitleMark(status: DeploymentStatus): TitleMark | undefined {
  switch (status) {
    case "Queued":
    case "Running":
      return "⟳";
    case "Succeeded":
      return "✓";
    case "Failed":
      return "✗";
    default:
      return undefined;
  }
}

/** A stack's pages: spinning while it deploys, a dot when some or all of its containers are down. */
export function stackTitleMark(kind: StackStatus["kind"]): TitleMark | undefined {
  return kind === "deploying" ? "⟳" : kind === "partial" || kind === "stopped" ? "●" : undefined;
}

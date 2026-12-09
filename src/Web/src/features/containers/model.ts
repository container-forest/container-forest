import { z } from "zod";
import { ApiError } from "@/api/client";
import type { components } from "@/api/schema.gen";
import { type Health, containerHealth, hasCrashed, isUnhealthy } from "@/features/home/model";
import type { MessageKey } from "@/i18n";

// What the containers screen shows and allows, without React: filters, actions per state, error texts.

export type Container = components["schemas"]["ContainerResponse"];
export type ContainerState = components["schemas"]["ContainerState"];
export type Environment = components["schemas"]["EnvironmentResponse"];

export type ContainerAction = "start" | "stop" | "restart" | "remove";

/** Filter values for the stack select: every container, or only those outside compose. */
export const ALL_STACKS = "all";
export const NO_STACK = "none";

/** The chips over the list; "problems" are crashed or unhealthy containers (the home page's rules). */
export const stateFilters = ["all", "problems", "running", "stopped", "other"] as const;
export type StateFilter = (typeof stateFilters)[number];

/** The screen's table filters in its URL, so a link shows the same view; the environment is in the path. */
export const containersSearchSchema = z.object({
  stack: z.string().optional().catch(undefined),
  state: z.enum(stateFilters).optional().catch(undefined),
  q: z.string().optional().catch(undefined),
  /** One flat table instead of a group per compose project. */
  group: z.enum(["none"]).optional().catch(undefined),
});

export type ContainersSearch = z.infer<typeof containersSearchSchema>;

/** The old `/containers?environment=<id>` URL, which redirects to the environment's path with the same filters. */
export const legacyContainersSearchSchema = containersSearchSchema.extend({ environment: z.string().optional().catch(undefined) });

/** Seconds Docker waits for the process to exit before killing it; the aggregator accepts 0..300 and defaults to 10. */
export const DEFAULT_STOP_TIMEOUT = 10;
export const MAX_STOP_TIMEOUT = 300;

export function stateFilterOf(state: ContainerState): "running" | "stopped" | "other" {
  switch (state) {
    case "Running":
    case "Restarting":
      return "running";
    case "Created":
    case "Exited":
    case "Dead":
      return "stopped";
    default:
      return "other";
  }
}

export function filterContainers(containers: readonly Container[], search: ContainersSearch): Container[] {
  const stack = search.stack ?? ALL_STACKS;
  const state = search.state ?? "all";
  const text = search.q?.trim().toLowerCase() ?? "";

  return containers
    .filter((c) => stack === ALL_STACKS || (stack === NO_STACK ? c.stackName === null : c.stackName === stack))
    .filter((c) => state === "all" || (state === "problems" ? hasCrashed(c) || isUnhealthy(c) : stateFilterOf(c.state) === state))
    .filter(
      (c) =>
        text === "" ||
        c.name.toLowerCase().includes(text) ||
        c.image.toLowerCase().includes(text) ||
        c.id.toLowerCase().startsWith(text),
    )
    .sort(compareContainers);
}

/** Grouped by stack as compose names them, containers outside compose last. */
export function compareContainers(a: Container, b: Container): number {
  if ((a.stackName === null) !== (b.stackName === null)) {
    return a.stackName === null ? 1 : -1;
  }

  return (a.stackName ?? "").localeCompare(b.stackName ?? "") || a.name.localeCompare(b.name);
}

/**
 * Whether the action makes sense in the container's state, by the same rules as the aggregator's commands.
 * An unknown state is left to Docker. Hiding a button is cosmetic: the aggregator checks every action.
 */
export function isActionAvailable(action: ContainerAction, container: Container): boolean {
  // Removing takes the Editor role, like taking a stack down; the rest Operator.
  if (action === "remove" ? !container.canRemove : !container.canControl) {
    return false;
  }

  // A part of container-forest itself (the aggregator, the panel, an agent) can only be started: stopping it
  // would cut the connection the commands travel over. The aggregator refuses the rest with 409.
  if (container.isSystem && action !== "start") {
    return false;
  }

  const state = container.state;
  if (state === "Unknown") {
    return true;
  }

  switch (action) {
    case "start":
      return state === "Created" || state === "Exited";
    case "stop":
      return state === "Running" || state === "Restarting" || state === "Paused";
    case "restart":
      return state !== "Removing" && state !== "Dead";
    case "remove":
      return state === "Created" || state === "Exited" || state === "Dead";
  }
}

/** Stopping, restarting and removing are confirmed; starting is not. */
export function needsConfirmation(action: ContainerAction): action is "stop" | "restart" | "remove" {
  return action !== "start";
}

/** Only actions that stop a process ask how long Docker may wait for it. */
export function takesStopTimeout(action: ContainerAction): action is "stop" | "restart" {
  return action === "stop" || action === "restart";
}

/** The typed stop timeout, or null when it is not a whole number of seconds the aggregator accepts. */
export function parseStopTimeout(value: string): number | null {
  const text = value.trim();
  if (!/^\d{1,3}$/.test(text)) {
    return null;
  }

  const seconds = Number(text);
  return seconds <= MAX_STOP_TIMEOUT ? seconds : null;
}

/**
 * A translated explanation for a failed request. The aggregator's own messages are English, so known cases get
 * the panel's text by status; for a conflict (state, ambiguous prefix) and an agent error its detail is shown too.
 */
export function describeError(error: unknown): { key: MessageKey; detail?: string } {
  if (!(error instanceof ApiError)) {
    return { key: "containers.errors.network" };
  }

  switch (error.status) {
    case 403:
      return { key: "containers.errors.forbidden" };
    case 404:
      return { key: "containers.errors.notFound" };
    case 409:
      return { key: "containers.errors.conflict", detail: error.problem?.detail };
    case 502:
      return { key: "containers.errors.agentFailed", detail: error.problem?.detail };
    case 503:
      return { key: "containers.errors.agentOffline" };
    case 504:
      return { key: "containers.errors.agentTimeout" };
    default:
      return { key: "containers.errors.unexpected", detail: error.problem?.detail };
  }
}

/** Whether a container is under a state chip; for the chips' counts. */
export function matchesStateFilter(container: Container, state: StateFilter): boolean {
  return state === "all" || (state === "problems" ? hasCrashed(container) || isUnhealthy(container) : stateFilterOf(container.state) === state);
}

export interface ContainerGroup {
  /** The compose project, or null for containers outside compose. */
  stackName: string | null;
  containers: Container[];
  /** Crashed or unhealthy containers in the group. */
  problems: number;
  health: Health;
}

const groupRank: Record<Health, number> = { bad: 0, warn: 1, unknown: 2, ok: 3, idle: 4 };

/** Containers by compose project: groups with problems first, then by name; containers outside compose last. */
export function groupContainers(containers: readonly Container[]): ContainerGroup[] {
  const byStack = new Map<string | null, Container[]>();
  for (const container of containers) {
    byStack.set(container.stackName, [...(byStack.get(container.stackName) ?? []), container]);
  }

  return [...byStack.entries()]
    .map(([stackName, own]) => {
      const healths = own.map(containerHealth);
      const health = healths.reduce<Health>((worst, h) => (groupRank[h] < groupRank[worst] ? h : worst), "idle");
      return { stackName, containers: own, problems: own.filter((c) => hasCrashed(c) || isUnhealthy(c)).length, health };
    })
    .sort(
      (a, b) =>
        Number(a.stackName === null) - Number(b.stackName === null) ||
        Number(a.problems === 0) - Number(b.problems === 0) ||
        (a.stackName ?? "").localeCompare(b.stackName ?? ""),
    );
}


/** What the state pill of a container row says, and its colour: health counts for a running container. */
export type ContainerStateLabel = "healthy" | "unhealthy" | "starting" | "Completed" | ContainerState;
export type StateTone = "ok" | "warn" | "bad" | "idle";

export function containerStateLabel(container: Pick<Container, "state" | "statusText" | "completed">): {
  label: ContainerStateLabel;
  tone: StateTone;
} {
  if (container.completed) {
    return { label: "Completed", tone: "idle" };
  }

  if (container.state === "Running") {
    if (/\(unhealthy\)/i.test(container.statusText)) {
      return { label: "unhealthy", tone: "bad" };
    }
    if (/\(health: starting\)/i.test(container.statusText)) {
      return { label: "starting", tone: "warn" };
    }
    return /\(healthy\)/i.test(container.statusText) ? { label: "healthy", tone: "ok" } : { label: "Running", tone: "ok" };
  }

  switch (container.state) {
    case "Restarting":
      return { label: "Restarting", tone: "warn" };
    case "Dead":
      return { label: "Dead", tone: "bad" };
    case "Exited":
      return { label: "Exited", tone: /^Exited \((?!0\))/.test(container.statusText) ? "bad" : "idle" };
    default:
      return { label: container.state, tone: "idle" };
  }
}

/** How long a running container has been up, from docker's status ("Up 2 days (healthy)" → "2 days"); null otherwise. */
export function uptimeOf(container: Pick<Container, "state" | "statusText">): string | null {
  if (container.state !== "Running") {
    return null;
  }
  const match = /^Up (.+?)(?: \(.*\))?$/.exec(container.statusText);
  return match?.[1] ?? null;
}

export type ContainerDetails = components["schemas"]["ContainerDetailsResponse"];

/** Words as a shell would read them back: an argument with spaces or quotes goes in single quotes. */
export function shellJoin(words: readonly string[]): string {
  return words.map((word) => (word !== "" && /^[\w@%+=:,./-]+$/u.test(word) ? word : `'${word.replaceAll("'", `'\\''`)}'`)).join(" ");
}

/** Compose's own labels (com.docker.compose.*) apart from the rest, each sorted by key. */
export function splitLabels(labels: Readonly<Record<string, string>>): { own: [string, string][]; compose: [string, string][] } {
  const entries = Object.entries(labels).sort(([a], [b]) => a.localeCompare(b));
  return {
    own: entries.filter(([key]) => !key.startsWith("com.docker.compose.")),
    compose: entries.filter(([key]) => key.startsWith("com.docker.compose.")),
  };
}

/**
 * What changes a container's details: a new container (compose recreated it), a start or stop, a health change. The
 * Details query is keyed by it, so it reloads when the list shows such a change, without polling.
 */
export function detailsVersion(container: Pick<Container, "id" | "state" | "statusText"> | undefined): string {
  if (container === undefined) {
    return "";
  }

  const health = /\((healthy|unhealthy|health: starting)\)/u.exec(container.statusText)?.[1] ?? "";
  return `${container.id}:${container.state}:${health}`;
}

export function describeDetailsError(error: unknown): { key: MessageKey; detail?: string } {
  if (error instanceof ApiError) {
    switch (error.status) {
      case 403:
        return { key: "containerDetails.errors.forbidden" };
      case 404:
        return { key: "containerDetails.errors.notFound" };
      case 501:
        return { key: "containerDetails.errors.agentOutdated" };
      case 503:
        return { key: "containerDetails.errors.agentOffline" };
    }
  }

  return describeError(error);
}

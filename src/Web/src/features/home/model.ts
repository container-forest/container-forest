import type { components } from "@/api/schema.gen";
import type { Container } from "@/features/containers/model";
import { DISK_FULL_RATIO, agentTargetVersion, type Environment, isAgentBehind } from "@/features/environments/model";
import { type Stack, expectedStackContainers } from "@/features/stacks/model";
import type { UnmanagedStack } from "@/features/unmanaged-stacks/model";

export type PlacedDeployment = components["schemas"]["PlacedDeploymentResponse"];
export type DeploymentOverview = components["schemas"]["DeploymentOverviewResponse"];

/**
 * What the home page knows about one environment. `stacks` and `containers` are undefined while they load or when
 * they can't be read (containers of an offline agent).
 */
export interface EnvironmentData {
  environment: Environment;
  stacks: readonly Stack[] | undefined;
  unmanaged: readonly UnmanagedStack[] | undefined;
  containers: readonly Container[] | undefined;
}

/** A dot's colour: fine, worth a look, broken, nothing to run, or not known yet. */
export type Health = "ok" | "warn" | "bad" | "idle" | "unknown";

/** Docker writes the health check's verdict into the status text: "Up 2 hours (unhealthy)". */
export function isUnhealthy(container: Pick<Container, "statusText">): boolean {
  return /\(unhealthy\)/i.test(container.statusText);
}

/**
 * A container that stopped on its own: dead, restarting in a loop, or exited with a non-zero code. One that exited
 * with 0 needs no crash alert. Its completion flag determines whether it counts toward stack health.
 */
export function hasCrashed(container: Pick<Container, "state" | "statusText">): boolean {
  if (container.state === "Dead" || container.state === "Restarting") {
    return true;
  }

  if (container.state !== "Exited") {
    return false;
  }

  const code = /Exited \((-?\d+)\)/.exec(container.statusText)?.[1];
  return code !== undefined && code !== "0";
}

export function containerHealth(container: Pick<Container, "state" | "statusText">): Health {
  if (hasCrashed(container)) {
    return "bad";
  }
  if (isUnhealthy(container)) {
    return "warn";
  }
  return container.state === "Running" ? "ok" : "idle";
}

/**
 * A managed stack at a glance: its last deployment failed, or its containers crashed, is red; held at an older commit,
 * some containers down or unhealthy is amber.
 */
export function stackHealth(
  stack: Pick<Stack, "id" | "name" | "deployedCommit" | "heldCommit">,
  latest: PlacedDeployment | undefined,
  containers: readonly Container[] | undefined,
): Health {
  if (latest?.status === "Failed") {
    return "bad";
  }

  const own = containers?.filter((c) => c.stackName === stack.name);
  if (own?.some(hasCrashed)) {
    return "bad";
  }
  if (stack.heldCommit) {
    return "warn";
  }
  if (stack.deployedCommit === null) {
    return "idle";
  }
  if (own === undefined) {
    return "unknown";
  }

  const expected = expectedStackContainers(own);
  if (expected.length === 0) {
    return own.length === 0 ? "idle" : "ok";
  }

  const running = expected.filter((c) => c.state === "Running").length;
  if (running === 0) {
    return "bad";
  }
  return running < expected.length || expected.some(isUnhealthy) ? "warn" : "ok";
}

/** Something the user should look at, worst first. */
export type AttentionItem =
  | { kind: "agentOffline"; health: "bad"; environment: Environment }
  | { kind: "agentBehind"; health: "warn"; environment: Environment; version: string }
  | { kind: "deploymentFailed"; health: "bad"; environment: Environment; deployment: PlacedDeployment }
  | { kind: "containerCrashed" | "containerUnhealthy"; health: Health; environment: Environment; container: Container }
  | { kind: "held"; health: "warn"; environment: Environment; stack: Stack }
  | { kind: "neverDeployed"; health: "idle"; environment: Environment; stack: Stack }
  | { kind: "diskFull"; health: "warn"; environment: Environment; ratio: number };

const healthOrder: Record<Health, number> = { bad: 0, warn: 1, unknown: 2, idle: 3, ok: 4 };

/** @param aggregatorVersion Agents older than it are behind; without it, those older than the newest agent are. */
export function attentionOf(
  data: readonly EnvironmentData[],
  latest: readonly PlacedDeployment[] | undefined,
  aggregatorVersion?: string,
): AttentionItem[] {
  const items: AttentionItem[] = [];
  const target = agentTargetVersion(
    data.map((d) => d.environment),
    aggregatorVersion,
  );
  for (const { environment, stacks, containers } of data) {
    // An agent that never connected is a setup step (the environment page says so), not an outage.
    if (!environment.isOnline && environment.isEnrolled && environment.lastSeenAt !== null) {
      items.push({ kind: "agentOffline", health: "bad", environment });
    } else if (target !== undefined && isAgentBehind(environment, target)) {
      items.push({ kind: "agentBehind", health: "warn", environment, version: target });
    }

    for (const deployment of latest ?? []) {
      if (deployment.environmentId === environment.id && deployment.status === "Failed") {
        items.push({ kind: "deploymentFailed", health: "bad", environment, deployment });
      }
    }

    for (const container of containers ?? []) {
      if (hasCrashed(container)) {
        items.push({ kind: "containerCrashed", health: "bad", environment, container });
      } else if (isUnhealthy(container)) {
        items.push({ kind: "containerUnhealthy", health: "warn", environment, container });
      }
    }

    for (const stack of stacks ?? []) {
      if (stack.heldCommit) {
        items.push({ kind: "held", health: "warn", environment, stack });
      }
    }
  }

  return items.sort((a, b) => healthOrder[a.health] - healthOrder[b.health]);
}

/**
 * One environment's list on its own page: the home page's items, plus stacks never deployed and a filesystem
 * fuller than `DISK_FULL_RATIO`.
 */
export function environmentAttentionOf(
  data: EnvironmentData,
  latest: readonly PlacedDeployment[] | undefined,
  disk: number | null | undefined,
  aggregatorVersion?: string,
): AttentionItem[] {
  const items = attentionOf([data], latest, aggregatorVersion);
  const { environment } = data;
  if (disk != null && disk >= DISK_FULL_RATIO) {
    items.push({ kind: "diskFull", health: "warn", environment, ratio: disk });
  }
  for (const stack of data.stacks ?? []) {
    if (stack.deployedCommit === null && !latest?.some((d) => d.stackId === stack.id)) {
      items.push({ kind: "neverDeployed", health: "idle", environment, stack });
    }
  }
  return items.sort((a, b) => healthOrder[a.health] - healthOrder[b.health]);
}

/** The line under an environment's card: what is wrong there, or that all is well. */
export type EnvironmentSummary =
  | { kind: "offline" }
  | { kind: "notEnrolled" }
  | { kind: "loading" }
  | { kind: "empty" }
  | { kind: "fine" }
  | { kind: "problems"; failing: number; warnings: number };

export function environmentSummary(healths: readonly Health[] | undefined, environment: Environment): EnvironmentSummary {
  if (!environment.isEnrolled) {
    return { kind: "notEnrolled" };
  }
  if (!environment.isOnline) {
    return { kind: "offline" };
  }
  if (healths === undefined) {
    return { kind: "loading" };
  }
  if (healths.length === 0) {
    return { kind: "empty" };
  }

  const failing = healths.filter((h) => h === "bad").length;
  const warnings = healths.filter((h) => h === "warn").length;
  return failing + warnings === 0 ? { kind: "fine" } : { kind: "problems", failing, warnings };
}

/** The managed stacks of one environment with their health, worst first, then by name. */
export function stackHealths(
  data: EnvironmentData,
  latest: readonly PlacedDeployment[] | undefined,
): { stack: Stack; health: Health }[] | undefined {
  if (data.stacks === undefined) {
    return undefined;
  }

  const latestByStack = new Map((latest ?? []).map((d) => [d.stackId, d]));
  return data.stacks
    .map((stack) => ({ stack, health: stackHealth(stack, latestByStack.get(stack.id), data.containers) }))
    .sort((a, b) => healthOrder[a.health] - healthOrder[b.health] || a.stack.name.localeCompare(b.stack.name));
}

export function worstHealth(healths: readonly Health[]): Health {
  return healths.reduce<Health>((worst, h) => (healthOrder[h] < healthOrder[worst] ? h : worst), "ok");
}

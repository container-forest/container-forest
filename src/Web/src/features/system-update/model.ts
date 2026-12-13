import type { PillTone } from "@/components/layout/state-pill";
import type { components } from "@/api/schema.gen";
import type { MessageKey } from "@/i18n";

type UpdateRun = components["schemas"]["UpdateRunResponse"];
type UpdateRunItem = components["schemas"]["UpdateRunItemResponse"];
type SystemHost = components["schemas"]["SystemHostResponse"];
type SystemComponentInfo = components["schemas"]["SystemComponentResponse"];
export type SystemComponent = components["schemas"]["SystemComponent"];
export type UpdateChannel = components["schemas"]["UpdateChannel"];
export type UpdateStep = components["schemas"]["UpdateStep"];
type UpdateItemState = components["schemas"]["UpdateItemState"];

export const components_: readonly SystemComponent[] = ["Aggregator", "Web", "Agent", "DiscordBot"];

/** The run's steps in order (ADR-0027); the wizard shows two planning steps before them. */
export const runSteps: readonly UpdateStep[] = ["Pull", "Backup", "Aggregator", "Agents", "DiscordBot", "Finish"];

const commitPattern = /^[0-9a-f]{40}$/;
const versionPattern = /^\d+\.\d+\.\d+$/;

/** A target the aggregator accepts: a full commit hash of main, or a release version. */
export function isTarget(channel: UpdateChannel, tag: string): boolean {
  return channel === "Main" ? commitPattern.test(tag) : versionPattern.test(tag.replace(/^v/, ""));
}

export function normalizeTarget(channel: UpdateChannel, tag: string): string {
  const trimmed = tag.trim();
  return channel === "Release" ? trimmed.replace(/^v/, "") : trimmed.toLowerCase();
}

/** Main when anything follows `:main`, otherwise releases: the channel the wizard opens on. */
export function defaultChannel(hosts: readonly SystemHost[]): UpdateChannel {
  return hosts.some((host) => host.components.some((c) => c.track === "Main")) ? "Main" : "Release";
}

/** Why a container cannot take the target, as the aggregator decides it too (`SystemImageTag.Refuses`); null when it can. */
export function refusal(component: SystemComponentInfo, channel: UpdateChannel, target: string): MessageKey | null {
  switch (component.track) {
    case "Main":
      return channel === "Main" ? null : "systemUpdate.refusal.followsMain";
    case "Latest":
      return channel === "Release" ? null : "systemUpdate.refusal.followsReleases";
    case "Minor": {
      if (channel !== "Release") {
        return "systemUpdate.refusal.followsReleases";
      }

      const minor = component.image.slice(component.image.lastIndexOf(":") + 1);
      return target === "" || target.startsWith(`${minor}.`) ? null : "systemUpdate.refusal.otherMinor";
    }
    default:
      return "systemUpdate.refusal.pinned";
  }
}

/** Which step of the run the component belongs to. */
export function stepOf(component: SystemComponent): UpdateStep {
  switch (component) {
    case "Aggregator":
    case "Web":
      return "Aggregator";
    case "Agent":
      return "Agents";
    default:
      return "DiscordBot";
  }
}

/** The items of the run's current step (all of them while pulling). */
export function itemsOfStep(run: UpdateRun, step: UpdateStep = run.step): UpdateRunItem[] {
  if (step === "Pull") {
    return run.items;
  }

  return step === "Backup" || step === "Finish" ? [] : run.items.filter((item) => stepOf(item.component) === step);
}

/** A step is passed over when it has nothing but skipped items (the backup and the end are always there). */
export function isStepPassed(run: UpdateRun, step: UpdateStep): boolean {
  if (step === "Pull" || step === "Backup" || step === "Finish") {
    return false;
  }

  return itemsOfStep(run, step).every((item) => item.state === "Skipped");
}

export type StepProgress = "done" | "current" | "failed" | "running" | "upcoming" | "passed";

export function stepProgress(run: UpdateRun, step: UpdateStep): StepProgress {
  const current = runSteps.indexOf(run.step);
  const index = runSteps.indexOf(step);
  if (index < current) {
    return isStepPassed(run, step) ? "passed" : "done";
  }

  if (index > current) {
    return run.status === "Active" ? "upcoming" : "passed";
  }

  switch (run.stepState) {
    case "Running":
      return "running";
    case "Failed":
      return "failed";
    case "Done":
      return run.status === "Completed" || step === "Finish" ? "done" : "current";
    default:
      return "current";
  }
}

/** What the administrator can do with the run now; the aggregator checks the same. */
export function runActions(run: UpdateRun) {
  const active = run.status === "Active";
  const running = run.stepState === "Running";
  return {
    start: active && run.step !== "Finish" && run.stepState === "Ready",
    retry: active && run.step !== "Finish" && run.stepState === "Failed",
    advance: active && run.step !== "Finish" && !running && run.stepState !== "Ready",
    /** Going on without starting the step: only the backup may be left out. */
    skipStep: active && run.step === "Backup" && run.stepState === "Ready",
    cancel: active && !running,
    complete: active && run.step === "Finish",
  };
}

export function canSkipItem(run: UpdateRun, item: UpdateRunItem): boolean {
  if (run.status !== "Active" || !itemsOfStep(run).includes(item)) {
    return false;
  }

  return !["Pulling", "Updating", "Updated", "Skipped"].includes(item.state);
}

export function itemTone(state: UpdateItemState): PillTone {
  switch (state) {
    case "Pulled":
    case "Updated":
      return "ok";
    case "Pulling":
    case "Updating":
      return "primary";
    case "RolledBack":
      return "warn";
    case "Failed":
      return "bad";
    default:
      return "idle";
  }
}

/** While the aggregator's own step runs, the API may vanish for a while: the panel waits and reloads. */
export function aggregatorRestarting(run: UpdateRun | null | undefined): boolean {
  return run?.status === "Active" && run.step === "Aggregator" && run.stepState === "Running";
}

/** The panel reloads once the aggregator answers with another build than the one it was loaded with. */
export function shouldReload(loadedRevision: string | null | undefined, answeringRevision: string | null | undefined): boolean {
  return !!loadedRevision && !!answeringRevision && loadedRevision !== answeringRevision;
}

export function shortCommit(commit: string): string {
  return commit.slice(0, 7);
}

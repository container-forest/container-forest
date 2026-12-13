import { z } from "zod";
import { ApiError } from "@/api/client";
import type { components } from "@/api/schema.gen";
import { type GitConnection, coversUrl, parseGitUrl } from "@/features/git-connections/model";
import type { MessageKey } from "@/i18n";

// What the stack and deployment screens show and allow, without React: forms, states, error texts.

export type Stack = components["schemas"]["StackResponse"];
export type Repository = components["schemas"]["RepositoryResponse"];
export type Deployment = components["schemas"]["DeploymentResponse"];
export type DeploymentDetails = components["schemas"]["DeploymentDetailsResponse"];
export type DeploymentStatus = components["schemas"]["DeploymentStatus"];
export type DeploymentLogLine = components["schemas"]["DeploymentLogLineResponse"];
export type StackCommandResult = components["schemas"]["StackCommandResponse"];

export type StackAction = "restart" | "down";

/** While a deployment is unfinished its screen asks again this often; there is no live channel yet. */
export const DEPLOYMENT_POLL_MS = 2_000;

/** Which stacks the list shows: those deployed from git (managed), those run by hand on the host (ADR-0016), or both. */
/**
 * The chips over the stacks list: everything, the ones that need attention (red or amber, as on the home page), held
 * at an older commit, never deployed, or only the unmanaged ones.
 */
export const stackListFilters = ["all", "attention", "held", "notDeployed", "unmanaged"] as const;
export type StackListFilter = (typeof stackListFilters)[number];

/** The stacks screen's filters in its URL, so a link shows the same view; the environment is in the path. */
export const stacksSearchSchema = z.object({
  show: z.enum(stackListFilters).optional().catch(undefined),
  q: z.string().optional().catch(undefined),
});

export type StacksSearch = z.infer<typeof stacksSearchSchema>;

/**
 * The old `/stacks?environment=<id>` URL, which redirects to the environment's path. Its `kind=unmanaged` becomes the
 * *Unmanaged* chip; its running state has no chip and is dropped.
 */
export const legacyStacksSearchSchema = stacksSearchSchema.extend({
  environment: z.string().optional().catch(undefined),
  kind: z.string().optional().catch(undefined),
  state: z.string().optional().catch(undefined),
});

export function stacksSearchOfLegacy({ kind, q }: z.infer<typeof legacyStacksSearchSchema>): StacksSearch {
  return { show: kind === "unmanaged" ? "unmanaged" : undefined, q };
}

/** Whether any of the list's filters narrows it; the environment does not count. */
export function isStacksFiltered(search: StacksSearch): boolean {
  return (search.show ?? "all") !== "all" || !!search.q?.trim();
}

/** The unmanaged group shows with everything and on its own chip; the other chips are about managed stacks. */
export function showsUnmanaged(search: StacksSearch): boolean {
  return (search.show ?? "all") === "all" || search.show === "unmanaged";
}

function matchesText(search: StacksSearch, ...fields: (string | null | undefined)[]): boolean {
  const text = search.q?.trim().toLowerCase() ?? "";
  return text === "" || fields.some((field) => field?.toLowerCase().includes(text));
}

/** Whether a managed stack belongs under a chip, given its health (`stackHealth` of the home page's rules). */
export function matchesStackFilter(
  filter: StackListFilter,
  stack: Pick<Stack, "deployedCommit" | "heldCommit">,
  health: "ok" | "warn" | "bad" | "idle" | "unknown",
): boolean {
  switch (filter) {
    case "all":
      return true;
    case "attention":
      return health === "bad" || health === "warn";
    case "held":
      return stack.heldCommit !== null && stack.heldCommit !== undefined;
    case "notDeployed":
      return stack.deployedCommit === null;
    case "unmanaged":
      return false;
  }
}

/** Managed stacks by name, repository, branch or compose file. */
export function filterStacksByText(stacks: readonly Stack[], search: StacksSearch): Stack[] {
  return stacks.filter((s) => matchesText(search, s.name, s.repositoryName, s.branch, s.composePath));
}

/** Unmanaged stacks by name, directory or compose file. */
export function filterUnmanagedStacks<T extends { name: string; directory: string; configFiles: readonly string[] }>(
  stacks: readonly T[],
  search: StacksSearch,
): T[] {
  return stacks.filter((s) => matchesText(search, s.name, s.directory, ...s.configFiles));
}

// The aggregator's rules (StackName, StackFilePath) catch typos before sending; it checks everything again and
// has the last word. Branch names have too many git rules to copy: here only "one word", the rest is its 400.
export const stackNamePattern = /^[a-z0-9][a-z0-9_-]{0,62}$/;
const branchPattern = /^\S{1,255}$/;

/** A relative path inside the repository, without "." or ".." segments. */
export function isComposePath(value: string): boolean {
  if (value === "" || value.length > 255 || /[\\:]/.test(value)) {
    return false;
  }

  return value.split("/").every((segment) => segment !== "" && segment !== "." && segment !== "..");
}

const sourceFields = {
  repositoryId: z.string().min(1, "stacks.form.repositoryRequired" satisfies MessageKey),
  branch: z.string().trim().regex(branchPattern, "stacks.form.branchInvalid" satisfies MessageKey),
  composePath: z.string().trim().refine(isComposePath, "stacks.form.composePathInvalid" satisfies MessageKey),
};

export const stackSourceSchema = z.object(sourceFields);

export type StackSourceForm = z.infer<typeof stackSourceSchema>;

export const createStackSchema = z.object({
  name: z.string().trim().regex(stackNamePattern, "stacks.form.nameInvalid" satisfies MessageKey),
  ...sourceFields,
});

export type CreateStackForm = z.infer<typeof createStackSchema>;

/** GitRepository.MaxNameLength in the aggregator. */
export const MAX_REPOSITORY_NAME = 64;

/** The connection field's value for a public repository; Radix Select has no empty value. */
export const PUBLIC_REPOSITORY = "public";

/**
 * "Add repository" and "Edit repository": the address must lie under the chosen connection's prefix, which the
 * form checks with coversUrl from the connections it has loaded.
 */
export const repositorySchema = z.object({
  name: z
    .string()
    .trim()
    .min(1, "repositories.form.nameInvalid" satisfies MessageKey)
    .max(MAX_REPOSITORY_NAME, "repositories.form.nameInvalid" satisfies MessageKey),
  // Only https: the aggregator fetches over HTTPS (LibGit2Sharp has no SSH).
  url: z
    .string()
    .trim()
    .refine((value) => parseGitUrl(value) !== null, "repositories.form.urlInvalid" satisfies MessageKey),
  connectionId: z.string(),
});

export type RepositoryForm = z.infer<typeof repositorySchema>;

export function toRepositoryRequest(form: RepositoryForm) {
  return {
    name: form.name,
    url: form.url,
    connectionId: form.connectionId === PUBLIC_REPOSITORY ? null : form.connectionId,
  };
}

export function repositoryFormOf(repository: Repository): RepositoryForm {
  return { name: repository.name, url: repository.url, connectionId: repository.connectionId ?? PUBLIC_REPOSITORY };
}

/** The prefix the address must lie under, or null when it does (or no connection is chosen). */
export function prefixMissedBy(
  form: Pick<RepositoryForm, "url" | "connectionId">,
  connections: readonly Pick<GitConnection, "id" | "urlPrefix">[],
): string | null {
  const connection = connections.find((c) => c.id === form.connectionId);
  if (connection === undefined || parseGitUrl(form.url) === null) {
    return null;
  }

  return coversUrl(connection.urlPrefix, form.url) ? null : connection.urlPrefix;
}

/**
 * Where the git server sends pushes of a repository. The panel's own origin: Caddy is the only entrance and proxies
 * /api to the aggregator (ADR-0005).
 */
export function webhookUrl(origin: string, repositoryId: string): string {
  return `${origin.replace(/\/+$/, "")}/api/webhooks/${repositoryId}`;
}

/** Where CI calls the stack's deploy hook; the panel's own origin, as for webhooks. */
export function deployHookUrl(origin: string, stackId: string): string {
  return `${origin.replace(/\/+$/, "")}/api/deploy-hooks/${stackId}`;
}

/** The call CI makes after pushing an image; the token is read from a CI secret, never written into the command. */
export function deployHookCommand(url: string, tokenVariable = "FOREST_DEPLOY_HOOK"): string {
  return `curl -fsS -X POST -H "Authorization: Bearer $${tokenVariable}" ${url}`;
}

/** Pushes reach the aggregator through the repository's own webhook or its connection's organization-wide one. */
export function receivesPushes(repository: Pick<Repository, "hasWebhook" | "connectionHasWebhook">): boolean {
  return repository.hasWebhook || repository.connectionHasWebhook;
}

export function isFinished(status: DeploymentStatus): boolean {
  return status === "Succeeded" || status === "Failed" || status === "Cancelled";
}

/** The badge colour for a status. */
export function statusVariant(status: DeploymentStatus): "default" | "secondary" | "destructive" | "outline" {
  switch (status) {
    case "Succeeded":
      return "default";
    case "Failed":
      return "destructive";
    case "Cancelled":
      return "outline";
    default:
      return "secondary";
  }
}

/** The first 7 characters, as git shows a commit. */
export function shortCommit(sha: string | null | undefined): string | null {
  return sha ? sha.slice(0, 7) : null;
}

/**
 * Who is behind a deployment, for the "Who" column: the user who started it (by hand, a rollback, a secret edit), the
 * aggregator for what it does on its own, or else whoever signed the pushed commit. Null when nobody is known.
 */
export type DeploymentStarter = { kind: "user" | "signer"; name: string } | { kind: "aggregator" };

export function deploymentStarter(
  trigger: Deployment["trigger"],
  requestedBy: string | null | undefined,
  signedBy: string | null | undefined,
): DeploymentStarter | null {
  if (requestedBy) {
    return { kind: "user", name: requestedBy };
  }

  if (trigger === "ImageUpdate" || trigger === "Rehydrate") {
    return { kind: "aggregator" };
  }

  return signedBy ? { kind: "signer", name: signedBy } : null;
}

/** Whole seconds from start to finish (or to now while running); null before it started. */
export function durationSeconds(deployment: Pick<Deployment, "startedAt" | "finishedAt">, now: Date): number | null {
  if (!deployment.startedAt) {
    return null;
  }

  const end = deployment.finishedAt ? new Date(deployment.finishedAt) : now;
  return Math.max(0, Math.round((end.getTime() - new Date(deployment.startedAt).getTime()) / 1000));
}

/** "1:05" or "12 s" style is left to the screen; this splits seconds for the translation. */
export function splitDuration(seconds: number): { minutes: number; seconds: number } {
  return { minutes: Math.floor(seconds / 60), seconds: seconds % 60 };
}

/** A deployment can start only when none is running: the aggregator answers 409 otherwise. */
export function hasUnfinished(deployments: readonly Deployment[]): boolean {
  return deployments.some((d) => !isFinished(d.status));
}

/**
 * A translated explanation for a failed request. The aggregator's messages are English, so known cases get the
 * panel's text by status; for a conflict, a validation error and an agent error its detail is shown too.
 */
export function describeError(error: unknown): { key: MessageKey; detail?: string } {
  if (!(error instanceof ApiError)) {
    return { key: "stacks.errors.network" };
  }

  switch (error.status) {
    case 400:
      return { key: "stacks.errors.invalid", detail: error.problem?.detail };
    case 403:
      return { key: "stacks.errors.forbidden" };
    case 404:
      return { key: "stacks.errors.notFound" };
    case 409:
      return { key: "stacks.errors.conflict", detail: error.problem?.detail };
    case 502:
      return { key: "stacks.errors.agentFailed", detail: error.problem?.detail };
    case 503:
      return { key: "stacks.errors.agentOffline" };
    case 504:
      return { key: "stacks.errors.agentTimeout" };
    default:
      return { key: "stacks.errors.unexpected", detail: error.problem?.detail };
  }
}

/**
 * Whether the user may roll the stack back to the deployment's commit: one the stack deployed successfully, other than
 * the one it runs now. The aggregator checks the same and the role.
 */
export function canRollbackTo(
  deployment: Pick<DeploymentDetails, "status" | "commit">,
  stack: Pick<Stack, "canDeploy" | "isSystem" | "deployedCommit">,
): boolean {
  return (
    deployment.status === "Succeeded" &&
    deployment.commit != null &&
    deployment.commit !== stack.deployedCommit &&
    stack.canDeploy &&
    !stack.isSystem
  );
}

/**
 * Whether the deployment stopped because its commit was not endorsed (ADR-0011) and the user may approve that commit:
 * a new manual deployment then deploys it unsigned, if it is still the branch head; a rollback is retried approved.
 */
export function canApproveCommit(
  deployment: Pick<DeploymentDetails, "status" | "commit" | "endorsement">,
  stack: Pick<Stack, "canDeploy" | "isSystem" | "requireSignedCommits">,
): boolean {
  return (
    deployment.status === "Failed" &&
    deployment.endorsement.status === "Rejected" &&
    deployment.commit != null &&
    stack.canDeploy &&
    !stack.isSystem &&
    stack.requireSignedCommits
  );
}

/** The containers counted in a stack’s running-service totals. */
export function expectedStackContainers<T extends { completed?: boolean }>(containers: readonly T[]): T[] {
  return containers.filter((container) => !container.completed);
}

/**
 * The state the stack page's header shows. An unfinished deployment wins, then a rollback hold; a deployed stack is
 * running when all its expected services run. Containers are unknown while their list loads or the agent is offline.
 */
export type StackStatus =
  | { kind: "deploying" }
  | { kind: "held" }
  | { kind: "notDeployed" }
  | { kind: "unknown" }
  | { kind: "completed" }
  | { kind: "running" | "partial" | "stopped"; running: number; total: number };

export function stackStatusOf(
  stack: Pick<Stack, "name" | "deployedCommit" | "heldCommit">,
  deployments: readonly Deployment[] | undefined,
  containers: readonly { stackName: string | null; state: string; completed?: boolean }[] | undefined,
): StackStatus {
  if (deployments !== undefined && hasUnfinished(deployments)) {
    return { kind: "deploying" };
  }
  if (stack.heldCommit) {
    return { kind: "held" };
  }
  if (stack.deployedCommit === null) {
    return { kind: "notDeployed" };
  }
  if (containers === undefined) {
    return { kind: "unknown" };
  }

  const own = containers.filter((c) => c.stackName === stack.name);
  const expected = expectedStackContainers(own);
  if (own.length > 0 && expected.length === 0) {
    return { kind: "completed" };
  }

  const running = expected.filter((c) => c.state === "Running").length;
  const kind = running === 0 ? "stopped" : running === expected.length ? "running" : "partial";
  return { kind, running, total: expected.length };
}

/** The tabs of a managed stack's page; a system stack has only Overview, Deployments and Settings, as before. */
export const stackTabs = ["overview", "deployments", "compose", "secrets", "automation", "policy", "settings"] as const;
export type StackTab = (typeof stackTabs)[number];

export function visibleStackTabs(
  stack: Pick<Stack, "isSystem" | "canDeploy" | "canAdministerEnvironment" | "policyAllowances" | "policyUnrestricted">,
): StackTab[] {
  if (stack.isSystem) {
    return ["overview", "deployments", "settings"];
  }

  const policy = stack.canDeploy || stack.canAdministerEnvironment || stack.policyAllowances.length > 0 || stack.policyUnrestricted;
  return stackTabs.filter((tab) => tab !== "policy" || policy);
}

/** Where a repository lives, short: host and owner ("gitea.example.com/deployments"), without the scheme and ".git". */
export function repositorySource(url: string): string {
  const parsed = parseGitUrl(url);
  if (!parsed) {
    return url;
  }

  const owner = parsed.pathname.split("/").filter((segment) => segment !== "").slice(0, -1);
  return [parsed.host, ...owner].join("/");
}

export interface RepositoryOption {
  repository: Repository;
  /** The repository's address, short (repositorySource). */
  source: string;
  /** Where the query occurs in the name, to underline it. */
  match: [number, number] | undefined;
}

export interface RepositoryGroup {
  /** "unused": no stack deploys it yet; "used": some do; "all": stack counts unknown. */
  kind: "unused" | "used" | "all";
  options: RepositoryOption[];
}

/**
 * The repository picker's list: repositories with no stacks first (a new stack usually comes from a new repository),
 * by name; the query (any case) filters by name or address.
 */
export function repositoryGroups(repositories: readonly Repository[], query: string): RepositoryGroup[] {
  const needle = query.trim().toLowerCase();
  const options = repositories
    .map((repository): RepositoryOption | undefined => {
      const at = needle === "" ? -1 : repository.name.toLowerCase().indexOf(needle);
      if (needle !== "" && at < 0 && !repository.url.toLowerCase().includes(needle)) {
        return undefined;
      }
      return { repository, source: repositorySource(repository.url), match: at < 0 ? undefined : [at, at + needle.length] };
    })
    .filter((option) => option !== undefined)
    .sort((a, b) => a.repository.name.localeCompare(b.repository.name) || a.source.localeCompare(b.source));

  if (repositories.every((repository) => repositoryStackCount(repository) === undefined)) {
    return [{ kind: "all", options }];
  }

  return [
    { kind: "unused" as const, options: options.filter((option) => !repositoryStackCount(option.repository)) },
    { kind: "used" as const, options: options.filter((option) => (repositoryStackCount(option.repository) ?? 0) > 0) },
  ].filter((group) => group.options.length > 0);
}

/** How many stacks deploy the repository; undefined when the aggregator doesn't say. */
export function repositoryStackCount(repository: Repository): number | undefined {
  const count = Number(repository.stackCount ?? Number.NaN);
  return Number.isFinite(count) ? count : undefined;
}

/** A stack name from a repository's name, or undefined when it can't be one ("My App" → "my-app"). */
export function stackNameFrom(repositoryName: string): string | undefined {
  const name = repositoryName.trim().toLowerCase().replace(/[^a-z0-9_-]+/g, "-").replace(/^[-_]+|-+$/g, "");
  return stackNamePattern.test(name) ? name : undefined;
}

/**
 * The compose file a new stack in this environment probably uses: the path more of its stacks have than any other
 * (deployment repositories with a directory per environment: "l1/compose.yaml"); undefined on a tie or with no stacks.
 */
export function usualComposePath(stacks: readonly Pick<Stack, "composePath">[]): string | undefined {
  const counts = new Map<string, number>();
  for (const { composePath } of stacks) {
    counts.set(composePath, (counts.get(composePath) ?? 0) + 1);
  }

  const [first, second] = [...counts].sort((a, b) => b[1] - a[1]);
  return first && (!second || first[1] > second[1]) ? first[0] : undefined;
}

import type { components } from "@/api/schema.gen";

export type AgeKey = components["schemas"]["AgeKeyResponse"];
export type RecoveryKey = components["schemas"]["RecoveryKeyResponse"];
export type ReencryptionResult = components["schemas"]["ReencryptionResponse"];
export type ReencryptionBranch = components["schemas"]["ReencryptionBranchResponse"];

/** The recovery keys that read an environment's secrets: those of every environment and its own; in use first. */
export function recoveryKeysFor(keys: readonly RecoveryKey[], environmentId: string): RecoveryKey[] {
  return keys
    .filter((key) => key.environmentId == null || key.environmentId === environmentId)
    .sort((a, b) => Number(a.removedAt != null) - Number(b.removedAt != null) || a.name.localeCompare(b.name));
}

/** "+recovery key backup, -R2 (old)": what a branch's rules and files gain and lose, by key name. */
export function reencryptionChanges(branch: ReencryptionBranch): string[] {
  const changes = [
    ...branch.rules.flatMap((rule) => [...rule.added.map((a) => `+${a}`), ...rule.removed.map((r) => `-${r}`)]),
    ...branch.files.flatMap((file) => [...file.added.map((a) => `+${a}`), ...file.removed.map((r) => `-${r}`)]),
  ];
  return [...new Set(changes)];
}

/** The heads the dry run saw, for the run: a branch that moved since is marked in the result. */
export function expectedHeads(result: ReencryptionResult): Record<string, string> {
  return Object.fromEntries(result.branches.filter((b) => b.head != null).map((b) => [b.key, b.head as string]));
}

/** A recovery key's name: lowercase letters, digits, '.', '_' and '-'. */
export const recoveryKeyNamePattern = /^[a-z0-9][a-z0-9._-]{0,63}$/;

/** An age public key, never the secret one. */
export const ageRecipientPattern = /^age1[02-9ac-hj-np-z]{58}$/;

/** The aggregator lists keys newest first; files are encrypted for the newest, older ones still decrypt. */
export function currentKey(keys: readonly AgeKey[], stackId: string | null = null): AgeKey | undefined {
  return keys.find((key) => (key.stackId ?? null) === stackId);
}

/** Whether a key is the newest of its scope: the environment's own, or one stack's (ADR-0012). */
export function isCurrent(keys: readonly AgeKey[], key: AgeKey): boolean {
  return currentKey(keys, key.stackId ?? null)?.id === key.id;
}

/**
 * A `.sops.yaml` rule for the stacks of one environment. Another key of a person or a backup belongs in the register
 * of recovery keys (ADR-0024): a key nobody registered is a warning at deployment, and refused under Enforce.
 */
export function sopsConfig(environmentName: string, recipient: string): string {
  return [
    "creation_rules:",
    `  # Stacks of environment "${environmentName}": point path_regex at their directory.`,
    `  - path_regex: ^${regexEscape(slug(environmentName))}/`,
    `    age: ${recipient}`,
    "",
  ].join("\n");
}

/** The commands for the panel's how-to; the file names are examples. */
export const sopsCommands = {
  encrypt: "sops encrypt --in-place secrets.env",
  edit: "sops edit secrets.env",
  updateKeys: "sops updatekeys secrets.env",
} as const;

function slug(name: string): string {
  return name.trim().toLowerCase().replace(/[^a-z0-9._-]+/g, "-") || "environment";
}

function regexEscape(text: string): string {
  return text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&");
}

export type StackSecretList = components["schemas"]["StackSecretListResponse"];

/** What is encrypted for a key at the heads of the stacks' branches: how many stacks and files, if every list loaded. */
export interface KeyUsage {
  stacks: number;
  files: number;
  /** Some stacks' lists are still loading or failed, so the numbers may be low. */
  partial: boolean;
}

/**
 * The stacks and sops files whose metadata names `recipient`, from each stack's secret list (`undefined` while it
 * loads or after it failed). A previous key with no files left is safe to delete.
 */
export function keyUsage(recipient: string, lists: readonly (StackSecretList | undefined)[]): KeyUsage {
  let stacks = 0;
  let files = 0;
  for (const list of lists) {
    const count = list?.files.filter((f) => f.recipients.some((r) => r.recipient === recipient)).length ?? 0;
    files += count;
    stacks += count > 0 ? 1 : 0;
  }

  return { stacks, files, partial: lists.some((l) => l === undefined) };
}

import type { components } from "@/api/schema.gen";
import type { StackFile } from "@/features/compose/model";

export type EditStackFilesRequest = components["schemas"]["EditStackFilesRequest"];
export type StackFilesEdit = components["schemas"]["StackFilesEditResponse"];

/** An edited file: its text when editing began (null for a new file) and now (null when it is to be deleted). */
export interface DraftFile {
  path: string;
  original: string | null;
  content: string | null;
}

/**
 * The edits of the Compose tab not committed yet (ADR-0028): every file changed, created or deleted, on top of the
 * commit they were opened at. They live in the tab's state; leaving the tab asks first.
 */
export interface Draft {
  base: string;
  files: Record<string, DraftFile>;
}

export type DraftState = "modified" | "added" | "deleted";

/** The files the commit would change: those whose text differs from when editing began. */
export function draftChanges(draft: Draft | undefined): DraftFile[] {
  if (!draft) return [];
  return Object.values(draft.files)
    .filter((f) => f.content !== f.original)
    .sort((a, b) => a.path.localeCompare(b.path));
}

/** How a file differs in the draft; undefined when it doesn't. */
export function draftState(draft: Draft | undefined, path: string): DraftState | undefined {
  const file = draft?.files[path];
  if (!file || file.content === file.original) return undefined;
  if (file.content === null) return "deleted";
  return file.original === null ? "added" : "modified";
}

/** The draft with a file's new text, or with it deleted (`content` null); a file back as it was leaves the draft. */
export function withContent(draft: Draft | undefined, base: string, path: string, original: string | null, content: string | null): Draft {
  const current = draft ?? { base, files: {} };
  const known = current.files[path];
  const was = known ? known.original : original;
  const files = { ...current.files };
  if (content === was) delete files[path];
  else files[path] = { path, original: was, content };
  return { ...current, files };
}

/** The draft without the file's edits. */
export function withoutFile(draft: Draft, path: string): Draft | undefined {
  const files = { ...draft.files };
  delete files[path];
  return Object.keys(files).length === 0 ? undefined : { ...draft, files };
}

/** The files the tree shows: git's, with the draft's new files as text files. */
export function filesWithDraft(files: readonly StackFile[], directory: string, draft: Draft | undefined): StackFile[] {
  const added = Object.values(draft?.files ?? {})
    .filter((f) => f.original === null && f.content !== null && !files.some((g) => g.path === f.path))
    .map(
      (f): StackFile => ({
        path: f.path,
        repositoryPath: directory ? `${directory}/${f.path}` : f.path,
        size: new TextEncoder().encode(f.content ?? "").length,
        kind: "Text",
        isExecutable: false,
      }),
    );
  return [...files, ...added];
}

/** Names the aggregator refuses to edit: they decide what is encrypted. */
const protectedNames = new Set([".gitattributes", ".sops.yaml"]);

export type NewPathProblem = "empty" | "invalid" | "exists" | "directory" | "underFile" | "protected";

/**
 * Why a new file can't be created at `path`, or undefined when it can: the path must be relative, inside the stack
 * directory, not an existing file or directory, and not under a file. The aggregator checks this again.
 */
export function newPathProblem(path: string, files: readonly StackFile[]): NewPathProblem | undefined {
  if (path.trim() === "") return "empty";
  const parts = path.split("/");
  if (path.startsWith("/") || path.includes("\\") || parts.some((p) => p === "" || p === "." || p === "..") || /[\u0000-\u001f]/.test(path)) {
    return "invalid";
  }
  if (protectedNames.has(parts[parts.length - 1] ?? "")) return "protected";
  if (files.some((f) => f.path === path)) return "exists";
  if (files.some((f) => f.path.startsWith(`${path}/`))) return "directory";
  for (let depth = 1; depth < parts.length; depth++) {
    const prefix = parts.slice(0, depth).join("/");
    if (files.some((f) => f.path === prefix)) return "underFile";
  }
  return undefined;
}

/** The request for the draft's changes. */
export function editRequest(draft: Draft, options: { dryRun: boolean; message?: string; confirmation?: string }): EditStackFilesRequest {
  return {
    baseCommit: draft.base,
    files: draftChanges(draft).map((f) => ({ path: f.path, content: f.content })),
    message: options.message?.trim() || null,
    dryRun: options.dryRun,
    confirmation: options.confirmation ?? null,
  };
}

/** The commit message the aggregator writes when none is given. */
export function defaultMessage(changes: readonly DraftFile[]): string {
  return changes.length === 1 ? `files: edit ${changes[0]?.path ?? ""}` : `files: edit ${changes.length} files`;
}

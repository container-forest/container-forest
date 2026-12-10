import type { components } from "@/api/schema.gen";
import { lineDiff } from "@/features/secrets/model";

export type StackFileTree = components["schemas"]["StackFileTreeResponse"];
export type StackFile = components["schemas"]["StackFileResponse"];
export type StackFileKind = components["schemas"]["StackFileKind"];
export type StackFileContent = components["schemas"]["StackFileContentResponse"];
export type StackComposeModel = components["schemas"]["StackComposeResponse"];
export type StackService = components["schemas"]["StackServiceResponse"];
export type StackMount = components["schemas"]["StackMountResponse"];
export type StackMountKind = components["schemas"]["StackMountKind"];
export type StackChanges = components["schemas"]["StackChangesResponse"];
export type StackFileChange = components["schemas"]["StackFileChangeResponse"];
export type StackChangeEffect = components["schemas"]["StackChangeEffectResponse"];
export type StackDrift = components["schemas"]["StackDriftResponse"];

/** The views of the Compose tab, each its own route. */
export const composeViews = ["files", "changes", "services"] as const;
export type ComposeView = (typeof composeViews)[number];

/** A directory of the file tree, with its subdirectories first, both sorted by name. */
export interface TreeDirectory {
  name: string;
  path: string;
  directories: TreeDirectory[];
  files: StackFile[];
}

/** The flat file list as a tree of directories, as the stack directory looks on the host. */
export function fileTree(files: readonly StackFile[]): TreeDirectory {
  const root: TreeDirectory = { name: "", path: "", directories: [], files: [] };
  for (const file of files) {
    const parts = file.path.split("/");
    let directory = root;
    for (const part of parts.slice(0, -1)) {
      const path = directory.path === "" ? part : `${directory.path}/${part}`;
      let next = directory.directories.find((d) => d.name === part);
      if (!next) {
        next = { name: part, path, directories: [], files: [] };
        directory.directories.push(next);
      }
      directory = next;
    }
    directory.files.push(file);
  }

  const sort = (directory: TreeDirectory) => {
    directory.directories.sort((a, b) => a.name.localeCompare(b.name));
    directory.files.sort((a, b) => a.path.localeCompare(b.path));
    directory.directories.forEach(sort);
  };
  sort(root);
  return root;
}

/** The last part of a path. */
export function baseName(path: string): string {
  return path.slice(path.lastIndexOf("/") + 1);
}

/** The file to open when none is chosen: the compose file, or the first one. */
export function defaultFile(tree: Pick<StackFileTree, "composeFile" | "files">): string | undefined {
  return tree.files.find((f) => f.path === tree.composeFile)?.path ?? tree.files[0]?.path;
}

/** How a mount's source is shown: from the repository, a secret, data a container writes, or something on the host. */
export function mountTone(kind: StackMountKind): "primary" | "warn" | "ok" | "idle" {
  switch (kind) {
    case "Repository":
      return "primary";
    case "Secret":
      return "warn";
    case "HostPath":
    case "Interpolated":
      return "idle";
    default:
      return "ok";
  }
}

/** A note on a line of the compose file: what the line mounts or serves. */
export interface LineNote {
  kind: "mount" | "host";
  label: string;
  mountKind?: StackMountKind;
  /** The repository file or directory the note links to. */
  path?: string;
}

/** The notes for each line of the compose file, by 1-based line number. */
export function composeLineNotes(compose: StackComposeModel | null | undefined): Map<number, LineNote[]> {
  const notes = new Map<number, LineNote[]>();
  const add = (line: number, note: LineNote) => {
    if (line <= 0) return;
    const list = notes.get(line) ?? [];
    if (!list.some((n) => n.kind === note.kind && n.label === note.label)) list.push(note);
    notes.set(line, list);
  };

  for (const mount of compose?.mounts ?? []) {
    add(Number(mount.line), {
      kind: "mount",
      label: mount.kind,
      mountKind: mount.kind,
      ...(mount.repositoryPath && (mount.kind === "Repository" || mount.kind === "Secret") ? { path: mount.source ?? undefined } : {}),
    });
  }

  for (const service of compose?.services ?? []) {
    for (const host of service.hosts) add(Number(host.line), { kind: "host", label: host.host });
  }

  return notes;
}

/** A repository path as a stack-relative one: mount sources are written as `./config` or `config/`. */
export function stackRelative(source: string): string {
  let path = source.replace(/\\/g, "/");
  while (path.startsWith("./")) path = path.slice(2);
  return path.replace(/\/+$/, "");
}

/** The files a mount source points at: the file itself, or everything under the directory. */
export function filesUnder(files: readonly StackFile[], source: string): StackFile[] {
  const path = stackRelative(source);
  if (path === "" || path === ".") return [...files];
  return files.filter((f) => f.path === path || f.path.startsWith(`${path}/`));
}

/** A token of a highlighted YAML or JSON line. */
export interface Token {
  kind: "key" | "comment" | "string" | "value" | "punct" | "plain";
  text: string;
}

/**
 * A small YAML highlighter for one line: comments, keys, quoted strings and scalars. It doesn't parse YAML; a line it
 * misreads only gets the wrong colour.
 */
export function highlightYaml(line: string): Token[] {
  const tokens: Token[] = [];
  const comment = commentStart(line);
  const code = comment === -1 ? line : line.slice(0, comment);
  const match = /^(\s*(?:-\s+)*)([^\s#'"][^:#]*?|"[^"]*"|'[^']*')(:)(\s|$)(.*)$/.exec(code);
  if (match) {
    const [, indent = "", key = "", colon = "", space = "", value = ""] = match;
    if (indent) tokens.push({ kind: "punct", text: indent });
    tokens.push({ kind: "key", text: key }, { kind: "punct", text: colon + space });
    tokens.push(...scalar(value));
  } else {
    const item = /^(\s*-\s+)(.*)$/.exec(code);
    if (item) {
      tokens.push({ kind: "punct", text: item[1] ?? "" }, ...scalar(item[2] ?? ""));
    } else {
      tokens.push(...scalar(code));
    }
  }

  if (comment !== -1) tokens.push({ kind: "comment", text: line.slice(comment) });
  return tokens.filter((t) => t.text !== "");
}

function scalar(text: string): Token[] {
  if (text.trim() === "") return [{ kind: "plain", text }];
  const trimmed = text.trimStart();
  const lead = text.slice(0, text.length - trimmed.length);
  const kind = /^["']/.test(trimmed) ? "string" : /^[|>[{]/.test(trimmed) ? "punct" : "value";
  return [
    { kind: "plain", text: lead },
    { kind, text: trimmed },
  ];
}

/** Where a `#` comment starts: at the line's start or after a space, outside quotes. */
function commentStart(line: string): number {
  let quote: string | undefined;
  for (let i = 0; i < line.length; i++) {
    const c = line[i];
    if (quote) {
      if (c === quote) quote = undefined;
    } else if (c === '"' || c === "'") {
      quote = c;
    } else if (c === "#" && (i === 0 || /\s/.test(line[i - 1] ?? ""))) {
      return i;
    }
  }

  return -1;
}

/**
 * A small JSON highlighter for one line: object keys, strings, numbers and literals, and punctuation. JSON strings
 * can't span lines, so a line is enough; text that isn't JSON stays plain.
 */
export function highlightJson(line: string): Token[] {
  const tokens: Token[] = [];
  const pattern = /("(?:[^"\\]|\\.)*"?)(\s*:)?|(-?\d[\d.eE+-]*|true|false|null)\b|([{}[\],:]+)|(\s+|[^\s"{}[\],:]+)/gy;
  for (let match = pattern.exec(line); match && match[0] !== ""; match = pattern.exec(line)) {
    const [, string, colon, literal, punct] = match;
    if (string !== undefined) {
      tokens.push({ kind: colon ? "key" : "string", text: string });
      if (colon) tokens.push({ kind: "punct", text: colon });
    } else if (literal !== undefined) {
      tokens.push({ kind: "value", text: literal });
    } else if (punct !== undefined) {
      tokens.push({ kind: "punct", text: punct });
    } else {
      tokens.push({ kind: "plain", text: match[0] });
    }
  }

  return tokens;
}

/** The languages a file can be coloured as. */
export type CodeLanguage = "yaml" | "json";

/** Which colours a file is shown with, by its extension; undefined for plain text. */
export function codeLanguage(path: string): CodeLanguage | undefined {
  if (/\.ya?ml$/i.test(path)) return "yaml";
  if (/\.json$/i.test(path)) return "json";
  return undefined;
}

/** The tokens of one line in a language. */
export function highlightLine(line: string, language: CodeLanguage): Token[] {
  return language === "json" ? highlightJson(line) : highlightYaml(line);
}

/** A line of a diff hunk, with its numbers on both sides. */
export interface HunkLine {
  kind: "same" | "added" | "removed";
  text: string;
  before?: number;
  after?: number;
}

/** Changed lines with a few lines of context around them; unchanged runs between hunks are left out. */
export interface Hunk {
  lines: HunkLine[];
}

/** The diff of two texts as hunks with `context` unchanged lines around each change. */
export function diffHunks(before: string, after: string, context = 3): Hunk[] {
  const lines: HunkLine[] = [];
  let b = 1;
  let a = 1;
  for (const line of lineDiff({ text: before, ranges: [] }, { text: after, ranges: [] })) {
    if (line.kind === "same") lines.push({ kind: "same", text: line.text, before: b++, after: a++ });
    else if (line.kind === "removed") lines.push({ kind: "removed", text: line.text, before: b++ });
    else lines.push({ kind: "added", text: line.text, after: a++ });
  }

  const keep = new Uint8Array(lines.length);
  lines.forEach((line, index) => {
    if (line.kind === "same") return;
    for (let i = Math.max(0, index - context); i <= Math.min(lines.length - 1, index + context); i++) keep[i] = 1;
  });

  const hunks: Hunk[] = [];
  let current: HunkLine[] | undefined;
  lines.forEach((line, index) => {
    if (keep[index]) {
      current ??= [];
      current.push(line);
    } else if (current) {
      hunks.push({ lines: current });
      current = undefined;
    }
  });
  if (current) hunks.push({ lines: current });
  return hunks;
}

/** How many lines a diff adds and removes. */
export function diffStat(hunks: readonly Hunk[]): { added: number; removed: number } {
  let added = 0;
  let removed = 0;
  for (const hunk of hunks)
    for (const line of hunk.lines) {
      if (line.kind === "added") added++;
      else if (line.kind === "removed") removed++;
    }
  return { added, removed };
}

/** The running state of a service's containers, from the environment's container list. */
export interface ServiceRuntime {
  total: number;
  running: number;
  image?: string;
  status?: string;
}

/** Joins the services with their containers by compose service name. */
export function serviceRuntime(
  containers: readonly { serviceName?: string | null; image: string; state: string; statusText?: string | null }[],
  service: string,
): ServiceRuntime {
  const own = containers.filter((c) => c.serviceName === service);
  return {
    total: own.length,
    running: own.filter((c) => c.state === "Running").length,
    image: own[0]?.image,
    status: own[0]?.statusText ?? undefined,
  };
}

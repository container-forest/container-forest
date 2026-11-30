import type { components } from "@/api/schema.gen";

export type StackSecretList = components["schemas"]["StackSecretListResponse"];
export type StackSecretFile = components["schemas"]["StackSecretFileResponse"];
export type RevealedSecret = components["schemas"]["RevealedSecretResponse"];
export type SecretEditResult = components["schemas"]["SecretEditResponse"];
export type SecretValueRange =
  components["schemas"]["SecretValueRangeResponse"];

/** How long revealed plain text stays on screen without input before the panel hides it again (ADR-0020). */
export const REVEAL_IDLE_MS = 5 * 60_000;

/** A confirmation is valid for 5 minutes on the aggregator; the panel asks again a little before that. */
export const CONFIRMATION_REUSE_MS = 4 * 60_000;

/**
 * Whether the panel can edit the file: the text formats, and a "binary" one (sops' format for any other extension,
 * e.g. a .conf) when it decoded as text. A file with invalid UTF-8 or NUL bytes is download only: editing it as
 * text would corrupt it.
 */
export function isEditable(format: string, text: string): boolean {
  return format === "binary"
    ? !text.includes("\uFFFD") && !text.includes("\0")
    : ["yaml", "json", "dotenv", "ini"].includes(format);
}

export function decodeContent(base64: string): string {
  const bytes = Uint8Array.from(atob(base64), (c) => c.charCodeAt(0));
  return new TextDecoder().decode(bytes);
}

export function encodeContent(text: string): string {
  const bytes = new TextEncoder().encode(text);
  let binary = "";
  for (const byte of bytes) {
    binary += String.fromCharCode(byte);
  }

  return btoa(binary);
}

export interface Segment {
  text: string;
  /** A value that is encrypted in git: masked until the user shows it. */
  secret: boolean;
}

/** The text cut into plain parts and the values encrypted in git, in order; overlapping ranges are skipped. */
export function segments(
  text: string,
  ranges: readonly SecretValueRange[],
): Segment[] {
  // The OpenAPI document allows integers as strings too; the aggregator sends numbers.
  const sorted = ranges
    .map((r) => ({
      start: Number(r.start),
      end: Number(r.start) + Number(r.length),
    }))
    .sort((a, b) => a.start - b.start);
  const parts: Segment[] = [];
  let at = 0;
  for (const { start, end } of sorted) {
    if (start < at || end > text.length) {
      continue;
    }

    if (start > at) {
      parts.push({ text: text.slice(at, start), secret: false });
    }

    parts.push({ text: text.slice(start, end), secret: true });
    at = end;
  }

  if (at < text.length) {
    parts.push({ text: text.slice(at), secret: false });
  }

  return parts;
}

/**
 * A masked stand-in of the same length up to 12 characters, so the layout does not jump when shown. Line by line:
 * a value over several lines (a whole binary file, a YAML block) keeps its shape.
 */
export function mask(value: string): string {
  return value
    .split("\n")
    .map((line) =>
      line === "" ? "" : "•".repeat(Math.min(Math.max(line.length, 4), 12)),
    )
    .join("\n");
}

export interface DiffLine {
  kind: "same" | "added" | "removed";
  text: string;
  /** The line cut by the values encrypted in git, as {@link segments} does for the whole file. */
  parts: Segment[];
}

/** A text side of a diff: the plain text and where its encrypted values are. */
export interface DiffSide {
  text: string;
  ranges: readonly SecretValueRange[];
}

/** Larger files are shown as all removed and all added: the quadratic diff would stall the page. */
const MAX_DIFF_CELLS = 4_000_000;

/**
 * A line diff of the plain text before and after an edit (longest common subsequence). Lines are compared by text;
 * each keeps the encrypted values of its own side, so an unchanged line is masked as before the edit.
 */
export function lineDiff(before: DiffSide, after: DiffSide): DiffLine[] {
  const aLines = splitLines(before.text, before.ranges);
  const bLines = splitLines(after.text, after.ranges);
  if (aLines.length * bLines.length > MAX_DIFF_CELLS) {
    return [
      ...aLines.map((line) => ({ kind: "removed" as const, ...line })),
      ...bLines.map((line) => ({ kind: "added" as const, ...line })),
    ];
  }

  const a = aLines.map((line) => line.text);
  const b = bLines.map((line) => line.text);

  const width = b.length + 1;
  const lengths = new Uint32Array((a.length + 1) * width);
  const at = (i: number, j: number) => lengths[i * width + j] ?? 0;
  for (let i = a.length - 1; i >= 0; i--) {
    for (let j = b.length - 1; j >= 0; j--) {
      lengths[i * width + j] =
        a[i] === b[j]
          ? at(i + 1, j + 1) + 1
          : Math.max(at(i + 1, j), at(i, j + 1));
    }
  }

  const lines: DiffLine[] = [];
  let i = 0;
  let j = 0;
  while (i < a.length && j < b.length) {
    const removed = aLines[i];
    const added = bLines[j];
    if (removed && added && removed.text === added.text) {
      lines.push({ kind: "same", ...removed });
      i++;
      j++;
    } else if (removed && at(i + 1, j) >= at(i, j + 1)) {
      lines.push({ kind: "removed", ...removed });
      i++;
    } else if (added) {
      lines.push({ kind: "added", ...added });
      j++;
    }
  }

  for (; i < aLines.length; i++)
    lines.push({ kind: "removed", ...(aLines[i] ?? { text: "", parts: [] }) });
  for (; j < bLines.length; j++)
    lines.push({ kind: "added", ...(bLines[j] ?? { text: "", parts: [] }) });
  return lines;
}

/** The lines without their CR and LF, each with the parts of the ranges that fall on it (a block scalar spans lines). */
function splitLines(
  text: string,
  ranges: readonly SecretValueRange[],
): { text: string; parts: Segment[] }[] {
  const spans = ranges.map((r) => ({
    start: Number(r.start),
    end: Number(r.start) + Number(r.length),
  }));
  const lines: { text: string; parts: Segment[] }[] = [];
  let start = 0;
  while (start < text.length) {
    const newline = text.indexOf("\n", start);
    const next = newline < 0 ? text.length : newline + 1;
    const end =
      newline < 0
        ? text.length
        : newline > start && text[newline - 1] === "\r"
          ? newline - 1
          : newline;
    const line = text.slice(start, end);
    const onLine = spans
      .filter((s) => s.start < end && s.end > start)
      .map((s) => ({
        path: "",
        start: Math.max(s.start, start) - start,
        length: Math.min(s.end, end) - Math.max(s.start, start),
      }));
    lines.push({ text: line, parts: segments(line, onLine) });
    start = next;
  }

  return lines;
}

/** The file name of a path, for downloads. */
export function fileName(path: string): string {
  return path.slice(path.lastIndexOf("/") + 1) || "secret";
}

/** "age1abcd…wxyz": enough to tell keys apart without the whole recipient. */
export function shortRecipient(recipient: string): string {
  return recipient.length > 16
    ? `${recipient.slice(0, 8)}…${recipient.slice(-4)}`
    : recipient;
}

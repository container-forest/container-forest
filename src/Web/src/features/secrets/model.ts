import type { components } from "@/api/schema.gen";

export type StackSecretList = components["schemas"]["StackSecretListResponse"];
export type StackSecretFile = components["schemas"]["StackSecretFileResponse"];
export type RevealedSecret = components["schemas"]["RevealedSecretResponse"];
export type SecretEditResult = components["schemas"]["SecretEditResponse"];
export type SecretValueRange = components["schemas"]["SecretValueRangeResponse"];

/** How long revealed plain text stays on screen without input before the panel hides it again (ADR-0020). */
export const REVEAL_IDLE_MS = 5 * 60_000;

/** A confirmation is valid for 5 minutes on the aggregator; the panel asks again a little before that. */
export const CONFIRMATION_REUSE_MS = 4 * 60_000;

/** Formats the panel can edit; a binary sops file is download only. */
export function isEditable(format: string): boolean {
  return format === "yaml" || format === "json" || format === "dotenv" || format === "ini";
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
export function segments(text: string, ranges: readonly SecretValueRange[]): Segment[] {
  // The OpenAPI document allows integers as strings too; the aggregator sends numbers.
  const sorted = ranges.map((r) => ({ start: Number(r.start), end: Number(r.start) + Number(r.length) })).sort((a, b) => a.start - b.start);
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

/** A masked stand-in of the same length up to 12 characters, so the layout does not jump when shown. */
export function mask(value: string): string {
  return "•".repeat(Math.min(Math.max(value.length, 4), 12));
}

/** For dotenv and INI, the line with its value masked; other formats and lines without a value as they are. */
export function maskLine(format: string, line: string): string {
  if (format !== "dotenv" && format !== "ini") {
    return line;
  }

  const trimmed = line.trimStart();
  const equals = line.indexOf("=");
  if (trimmed === "" || trimmed.startsWith("#") || trimmed.startsWith(";") || equals <= 0) {
    return line;
  }

  return `${line.slice(0, equals + 1)}${mask(line.slice(equals + 1).trim())}`;
}

export interface DiffLine {
  kind: "same" | "added" | "removed";
  text: string;
}

/** Larger files are shown as all removed and all added: the quadratic diff would stall the page. */
const MAX_DIFF_CELLS = 4_000_000;

/** A line diff of the plain text before and after an edit (longest common subsequence). */
export function lineDiff(before: string, after: string): DiffLine[] {
  const a = splitLines(before);
  const b = splitLines(after);
  if (a.length * b.length > MAX_DIFF_CELLS) {
    return [...a.map((text) => ({ kind: "removed" as const, text })), ...b.map((text) => ({ kind: "added" as const, text }))];
  }

  const width = b.length + 1;
  const lengths = new Uint32Array((a.length + 1) * width);
  const at = (i: number, j: number) => lengths[i * width + j] ?? 0;
  for (let i = a.length - 1; i >= 0; i--) {
    for (let j = b.length - 1; j >= 0; j--) {
      lengths[i * width + j] = a[i] === b[j] ? at(i + 1, j + 1) + 1 : Math.max(at(i + 1, j), at(i, j + 1));
    }
  }

  const lines: DiffLine[] = [];
  let i = 0;
  let j = 0;
  while (i < a.length && j < b.length) {
    if (a[i] === b[j]) {
      lines.push({ kind: "same", text: a[i] ?? "" });
      i++;
      j++;
    } else if (at(i + 1, j) >= at(i, j + 1)) {
      lines.push({ kind: "removed", text: a[i++] ?? "" });
    } else {
      lines.push({ kind: "added", text: b[j++] ?? "" });
    }
  }

  for (; i < a.length; i++) lines.push({ kind: "removed", text: a[i] ?? "" });
  for (; j < b.length; j++) lines.push({ kind: "added", text: b[j] ?? "" });
  return lines;
}

function splitLines(text: string): string[] {
  const lines = text.replace(/\r\n/g, "\n").split("\n");
  return lines.length > 0 && lines[lines.length - 1] === "" ? lines.slice(0, -1) : lines;
}

/** The file name of a path, for downloads. */
export function fileName(path: string): string {
  return path.slice(path.lastIndexOf("/") + 1) || "secret";
}

/** "age1abcd…wxyz": enough to tell keys apart without the whole recipient. */
export function shortRecipient(recipient: string): string {
  return recipient.length > 16 ? `${recipient.slice(0, 8)}…${recipient.slice(-4)}` : recipient;
}

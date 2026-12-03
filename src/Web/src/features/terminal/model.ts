import type { Container } from "@/features/containers/model";
import type { MessageKey } from "@/i18n";

// A terminal in a container (ADR-0022) without React: the WebSocket's address, its frames and what a close means.
// The protocol is described in the aggregator's TerminalEndpoints.

/** Asked for so that the aggregator reports a refusal on the socket: a browser cannot read the status of a refused upgrade. */
export const TERMINAL_SUBPROTOCOL = "cf-terminal";

/** A refusal closes the socket with 4000 + the HTTP status. */
const REFUSAL_CLOSE_BASE = 4000;

/** TerminalService.MaxSize: larger sizes are not sent. */
const MAX_SIZE = 1000;

/** The shell started when the user does not type a command: bash where there is one, sh otherwise. */
export const DEFAULT_COMMAND = ["/bin/sh", "-c", "command -v bash >/dev/null && exec bash -l || exec sh -l"];

export const ClientFrame = { input: 0, resize: 1, endOfInput: 2 } as const;
export const ServerFrame = { stdout: 0, stderr: 1, exit: 3, error: 4, started: 5 } as const;

export function execUrl(
  location: Pick<Location, "protocol" | "host">,
  environmentId: string,
  containerId: string,
  options: { command: readonly string[]; user?: string; cols: number; rows: number },
): string {
  const query = new URLSearchParams();
  for (const argument of options.command) {
    query.append("command", argument);
  }

  query.set("tty", "true");
  query.set("stdin", "true");
  if (options.user) {
    query.set("user", options.user);
  }

  query.set("cols", String(clampSize(options.cols)));
  query.set("rows", String(clampSize(options.rows)));
  const scheme = location.protocol === "https:" ? "wss:" : "ws:";
  const path = `/api/environments/${encodeURIComponent(environmentId)}/containers/${encodeURIComponent(containerId)}/exec`;
  return `${scheme}//${location.host}${path}?${query.toString()}`;
}

function clampSize(value: number): number {
  return Math.max(1, Math.min(MAX_SIZE, Math.floor(value)));
}

/** Attach joins the main process; without input it only shows what the process prints. */
export function attachUrl(
  location: Pick<Location, "protocol" | "host">,
  environmentId: string,
  containerId: string,
  options: { input: boolean; cols: number; rows: number },
): string {
  const query = new URLSearchParams({
    input: String(options.input),
    cols: String(clampSize(options.cols)),
    rows: String(clampSize(options.rows)),
  });
  const scheme = location.protocol === "https:" ? "wss:" : "ws:";
  const path = `/api/environments/${encodeURIComponent(environmentId)}/containers/${encodeURIComponent(containerId)}/attach`;
  return `${scheme}//${location.host}${path}?${query.toString()}`;
}

export type TerminalMode = "exec" | "attach";

/** The modes the user may open: exec needs canExec, watching the console canAttach. */
export function availableModes(container: { canExec: boolean; canAttach: boolean }): TerminalMode[] {
  return [...(container.canExec ? (["exec"] as const) : []), ...(container.canExec || container.canAttach ? (["attach"] as const) : [])];
}

const encoder = new TextEncoder();

export function inputFrame(data: string | Uint8Array): Uint8Array<ArrayBuffer> {
  const bytes = typeof data === "string" ? encoder.encode(data) : data;
  const frame = new Uint8Array(bytes.length + 1);
  frame[0] = ClientFrame.input;
  frame.set(bytes, 1);
  return frame;
}

export function resizeFrame(cols: number, rows: number): Uint8Array<ArrayBuffer> {
  const frame = new Uint8Array(5);
  const view = new DataView(frame.buffer);
  frame[0] = ClientFrame.resize;
  view.setUint16(1, clampSize(cols));
  view.setUint16(3, clampSize(rows));
  return frame;
}

export type ServerMessage =
  | { kind: "output"; data: Uint8Array }
  | { kind: "exit"; exitCode: number | null }
  | { kind: "error"; message: string }
  | { kind: "started"; tty: boolean }
  | { kind: "unknown" };

export function parseServerFrame(frame: ArrayBuffer): ServerMessage {
  const bytes = new Uint8Array(frame);
  if (bytes.length === 0) {
    return { kind: "unknown" };
  }

  const payload = bytes.subarray(1);
  switch (bytes[0]) {
    case ServerFrame.stdout:
    case ServerFrame.stderr:
      return { kind: "output", data: payload };
    case ServerFrame.exit:
      return {
        kind: "exit",
        exitCode: payload.length === 4 ? new DataView(frame, 1, 4).getInt32(0) : null,
      };
    case ServerFrame.error:
      return { kind: "error", message: new TextDecoder().decode(payload) };
    case ServerFrame.started:
      return { kind: "started", tty: payload[0] === 1 };
    default:
      return { kind: "unknown" };
  }
}

/** The HTTP status of a refusal, from the close code; null for any other close. */
export function refusalStatus(closeCode: number): number | null {
  const status = closeCode - REFUSAL_CLOSE_BASE;
  return status >= 400 && status <= 599 ? status : null;
}

/** The panel's own text for a refused terminal; the aggregator's English detail is shown under it. */
export function refusalMessageKey(status: number): MessageKey {
  switch (status) {
    case 403:
      return "terminal.refused.forbidden";
    case 404:
      return "terminal.refused.notFound";
    case 409:
      return "terminal.refused.conflict";
    case 501:
      return "terminal.refused.disabled";
    case 503:
    case 504:
      return "terminal.refused.agent";
    default:
      return "terminal.refused.other";
  }
}

/**
 * Keys for a touch screen, which has no Esc, Tab, Ctrl or arrows: what each sends to the terminal. Ctrl is a toggle
 * that turns the next typed letter into its control character.
 */
export const touchKeys = [
  { id: "esc", label: "Esc", data: "\x1b" },
  { id: "tab", label: "Tab", data: "\t" },
  { id: "up", label: "↑", data: "\x1b[A" },
  { id: "down", label: "↓", data: "\x1b[B" },
  { id: "left", label: "←", data: "\x1b[D" },
  { id: "right", label: "→", data: "\x1b[C" },
  { id: "ctrlC", label: "^C", data: "\x03" },
  { id: "ctrlD", label: "^D", data: "\x04" },
] as const;

/** The control character of a letter typed while Ctrl is held on the touch bar: "c" → ETX (^C); other input unchanged. */
export function withControl(data: string): string {
  if (data.length !== 1) {
    return data;
  }

  const code = data.toUpperCase().charCodeAt(0);
  // @ A–Z [ \ ] ^ _ map to 0x00–0x1F.
  return code >= 0x40 && code <= 0x5f ? String.fromCharCode(code - 0x40) : data;
}

/** Splits a command typed on one line into arguments: spaces separate, quotes group, no shell expansion. */
export function parseCommand(text: string): string[] {
  const args: string[] = [];
  let current = "";
  let quote: '"' | "'" | null = null;
  let started = false;
  for (const char of text) {
    if (quote !== null) {
      if (char === quote) {
        quote = null;
      } else {
        current += char;
      }
    } else if (char === '"' || char === "'") {
      quote = char;
      started = true;
    } else if (/\s/.test(char)) {
      if (started) {
        args.push(current);
        current = "";
        started = false;
      }
    } else {
      current += char;
      started = true;
    }
  }

  if (started) {
    args.push(current);
  }

  return args;
}

/** The container a page's address names: by name, as the panel links it, or by id. */
export function findContainer(containers: readonly Container[], nameOrId: string): Container | undefined {
  return containers.find((c) => c.name === nameOrId) ?? containers.find((c) => c.id === nameOrId);
}

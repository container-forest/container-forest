import { ApiError, type ProblemDetails } from "@/api/client";
import type { components } from "@/api/schema.gen";

/** One event of `GET …/logs/follow` (ADR-0022). */
export type LogEvent = components["schemas"]["ContainerLogEventResponse"];

export interface ServerSentEvent {
  type: string;
  data: string;
  id?: string;
}

/**
 * An incremental parser of `text/event-stream` (the WHATWG rules the panel needs: `event`, `data`, `id`; `retry`
 * and comments are ignored). Feed it decoded text as it arrives; it returns the events completed so far.
 */
export class SseParser {
  private buffer = "";
  private type = "";
  private data: string[] = [];
  private id: string | undefined;

  push(text: string): ServerSentEvent[] {
    this.buffer += text;
    const events: ServerSentEvent[] = [];
    let end: number;
    while ((end = this.buffer.search(/\r\n|\r|\n/)) >= 0) {
      const line = this.buffer.slice(0, end);
      // A lone \r at the end of a chunk may be the first half of \r\n: wait for the next chunk.
      if (this.buffer[end] === "\r" && end === this.buffer.length - 1) {
        break;
      }

      this.buffer = this.buffer.slice(end + (this.buffer.startsWith("\r\n", end) ? 2 : 1));
      if (line === "") {
        if (this.data.length > 0) {
          events.push({ type: this.type || "message", data: this.data.join("\n"), id: this.id });
        }

        this.type = "";
        this.data = [];
        continue;
      }

      const colon = line.indexOf(":");
      if (colon === 0) {
        continue;
      }

      const field = colon < 0 ? line : line.slice(0, colon);
      const value = colon < 0 ? "" : line.slice(colon + 1).replace(/^ /, "");
      if (field === "event") {
        this.type = value;
      } else if (field === "data") {
        this.data.push(value);
      } else if (field === "id" && !value.includes("\u0000")) {
        this.id = value;
      }
    }

    return events;
  }
}

/** How a follow ended: the container stopped, or the aggregator closed it (every few minutes) and it can resume. */
export type FollowEnd = "stopped" | "closed";

/**
 * Follows a container's log until the container stops, the aggregator ends the stream, or `signal` aborts it.
 * `fetch` rather than `EventSource`: a refused follow comes back with its status and problem details (501 from an
 * old agent, 404, 503), which EventSource hides.
 *
 * @throws ApiError when the aggregator refuses the follow.
 */
export async function followLogs(options: {
  environmentId: string;
  container: string;
  tail: number;
  since: string | null;
  signal: AbortSignal;
  onEvent: (event: LogEvent) => void;
}): Promise<FollowEnd> {
  const query = new URLSearchParams({ tail: String(options.tail) });
  if (options.since !== null) {
    query.set("since", options.since);
  }

  const path = `/api/environments/${encodeURIComponent(options.environmentId)}/containers/${encodeURIComponent(options.container)}/logs/follow`;
  const response = await fetch(`${path}?${query}`, {
    credentials: "same-origin",
    headers: { Accept: "text/event-stream" },
    signal: options.signal,
  });
  if (!response.ok || response.body === null) {
    let problem: ProblemDetails | undefined;
    try {
      problem = (await response.json()) as ProblemDetails;
    } catch {
      // No problem details: the status says enough.
    }

    throw new ApiError(response.status, problem);
  }

  const parser = new SseParser();
  const reader = response.body.pipeThrough(new TextDecoderStream()).getReader();
  try {
    while (true) {
      const { done, value } = await reader.read();
      if (done) {
        return "closed";
      }

      for (const event of parser.push(value)) {
        if (event.type !== "lines" && event.type !== "end") {
          continue;
        }

        options.onEvent(JSON.parse(event.data) as LogEvent);
        if (event.type === "end") {
          return "stopped";
        }
      }
    }
  } finally {
    reader.releaseLock();
  }
}

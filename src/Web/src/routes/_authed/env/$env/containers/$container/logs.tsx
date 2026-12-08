import { type QueryClient, useQuery, useQueryClient, useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { cn } from "cn";
import { type CSSProperties, useEffect, useLayoutEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { hasStatus } from "@/api/client";
import { containerLogsQuery, environmentsQuery } from "@/api/queries";
import { CopyIcon, DownloadIcon, FilterXIcon, Loader2Icon, RefreshCwIcon, SearchIcon } from "@/components/icons";
import { ContainerTabs } from "@/components/metrics/container-tabs";
import { BackLink, useBack } from "@/components/navigation/back-link";
import { containersLink } from "@/features/navigation/paths";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { listSearchFor } from "@/features/navigation/back";
import type { MessageKey } from "@/i18n";
import { type AnsiStyle, parseAnsi, stripAnsi } from "@/features/container-logs/ansi";
import { followLogs } from "@/features/container-logs/live";
import {
  MAX_LINES,
  appendLines,
  type ContainerLogsSearch,
  type LogLine,
  type StreamFilter,
  containerLogsSearchSchema,
  describeLogsError,
  filterLines,
  formatForCopy,
  logFileName,
  nextSince,
  streamFilters,
  tailOptions,
  timeOf,
  viewOf,
} from "@/features/container-logs/model";
import type { Environment } from "@/features/containers/model";
import { downloadText } from "@/lib/download";

/** How often the live view asks for newer lines when the agent is too old to follow a log (ADR-0022). */
const AUTO_REFRESH_MS = 5_000;

/** How soon a live log reconnects after the container stopped or the stream failed. */
const LIVE_RETRY_MS = 5_000;

/** How long a follow after a stop must stay open to count as the container running again. */
const LIVE_SETTLE_MS = 2_000;

type LiveState = "off" | "connecting" | "live" | "stopped" | "unsupported" | "failed";

/** How close to the bottom (px) still counts as "at the end", so new lines keep the view scrolled down. */
const STICK_THRESHOLD_PX = 24;

export const Route = createFileRoute("/_authed/env/$env/containers/$container/logs")({
  validateSearch: containerLogsSearchSchema,
  loader: ({ context }) => context.queryClient.ensureQueryData(environmentsQuery),
  component: ContainerLogsScreen,
  errorComponent: ContainerLogsLoadError,
});

/** The end of one container's log: how many lines, which stream, search, auto-refresh, wrapping, colours, copying and saving. */
function ContainerLogsScreen() {
  const { t } = useTranslation();
  const { env, container: containerId } = Route.useParams();
  const { environmentId } = Route.useRouteContext();
  const search = Route.useSearch();
  const navigate = Route.useNavigate();
  const { data: environments } = useSuspenseQuery(environmentsQuery);
  const environment = environments.find((e) => e.id === environmentId);
  const back = useBack(search.from, { env }, {
    link: { ...containersLink(env), search: listSearchFor("containers", environmentId) },
    label: t("containerLogs.back"),
  });

  const setSearch = (patch: Partial<ContainerLogsSearch>) => {
    // Navigating to the same search would only re-run the loader.
    if (Object.entries(patch).every(([key, value]) => search[key as keyof ContainerLogsSearch] === value)) {
      return;
    }

    void navigate({ search: (previous) => ({ ...previous, ...patch }), replace: true });
  };

  return (
    <div className="grid gap-6">
      <div>
        <BackLink {...back} variant="button" />
        <h1 className="font-heading mt-2 text-2xl font-semibold break-all">{t("containerLogs.title", { name: containerId })}</h1>
        {environment && <p className="text-muted-foreground mt-1">{t("containerLogs.description", { environment: environment.name })}</p>}
      </div>
      <ContainerTabs environmentId={environmentId} containerId={containerId} active="logs" from={search.from} />

      {environment === undefined ? (
        <p role="alert" className="text-destructive">
          {t("containerLogs.errors.environmentNotFound")}
        </p>
      ) : !environment.isOnline ? (
        <p role="status" className="text-muted-foreground">
          {t("containerLogs.agentOffline", { name: environment.name })}
        </p>
      ) : (
        <ContainerLog environment={environment} container={containerId} search={search} setSearch={setSearch} />
      )}
    </div>
  );
}

/** The result of the last copy. Kept as a key, not text, so it follows a language switch. */
interface Notice {
  kind: "success" | "error";
  key: MessageKey;
  count?: number;
}

function ContainerLog({
  environment,
  container,
  search,
  setSearch,
}: {
  environment: Environment;
  container: string;
  search: ContainerLogsSearch;
  setSearch: (patch: Partial<ContainerLogsSearch>) => void;
}) {
  const { t, i18n } = useTranslation();
  const view = viewOf(search);
  const query = containerLogsQuery(environment.id, container, view.tail);
  const queryClient = useQueryClient();
  const [live, setLive] = useState<LiveState>("off");
  const [dropped, setDropped] = useState(0);
  const logs = useQuery({
    ...query,
    // Polling only stands in for a live log the agent can't follow.
    refetchInterval: view.auto && live === "unsupported" ? AUTO_REFRESH_MS : false,
  });
  const [notice, setNotice] = useState<Notice>();

  const loaded = logs.isSuccess;
  useEffect(() => {
    if (!view.auto || !loaded) {
      setLive("off");
      return;
    }

    setDropped(0);
    const controller = new AbortController();
    void runLive({
      queryClient,
      queryKey: query.queryKey,
      environmentId: environment.id,
      container,
      tail: view.tail,
      signal: controller.signal,
      onState: setLive,
      onDropped: (lines) => setDropped((total) => total + lines),
    });
    return () => controller.abort();
    // query.queryKey is derived from environment.id, container and view.tail.
  }, [view.auto, loaded, environment.id, container, view.tail, queryClient]);

  const lines = logs.data ?? [];
  const shown = filterLines(lines, view.stream, view.q);
  const filtered = view.stream !== "all" || view.q !== "";

  // New lines keep the view at the end only when the user has not scrolled up to read something.
  const scroller = useRef<HTMLDivElement>(null);
  const stickToEnd = useRef(true);
  useLayoutEffect(() => {
    const element = scroller.current;
    if (element && stickToEnd.current) {
      element.scrollTop = element.scrollHeight;
    }
  }, [shown.length, logs.dataUpdatedAt]);

  const errorText = (error: unknown) => {
    const { key, detail } = describeLogsError(error);
    return detail ? `${t(key)} ${detail}` : t(key);
  };

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(formatForCopy(shown, view.time));
      setNotice({ kind: "success", key: "containerLogs.copied", count: shown.length });
    } catch {
      // No clipboard access: an insecure origin or a denied permission.
      setNotice({ kind: "error", key: "containerLogs.copyFailed" });
    }
  };

  const download = () => {
    downloadText(formatForCopy(shown, view.time), logFileName(container, new Date()));
    setNotice({ kind: "success", key: "containerLogs.downloaded", count: shown.length });
  };

  const timeFormat = new Intl.DateTimeFormat(i18n.resolvedLanguage, {
    month: "2-digit",
    day: "2-digit",
    hour: "2-digit",
    minute: "2-digit",
    second: "2-digit",
    fractionalSecondDigits: 3,
  });

  return (
    <div className="grid gap-4">
      <div className="flex flex-wrap items-end gap-3">
        <div className="grid gap-1.5">
          <Label htmlFor="log-tail">{t("containerLogs.tail")}</Label>
          <Select
            value={String(view.tail)}
            // Radix Select also reports its current value, or "" while it matches no item; neither is a choice.
            onValueChange={(value) => value !== "" && setSearch({ tail: Number(value) })}
          >
            <SelectTrigger id="log-tail" className="min-w-28">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {tailOptions.map((tail) => (
                <SelectItem key={tail} value={String(tail)}>
                  {t("containerLogs.tailOption", { lines: tail })}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>

        <div className="grid gap-1.5">
          <Label htmlFor="log-stream">{t("containerLogs.stream")}</Label>
          <Select
            value={view.stream}
            onValueChange={(value) =>
              value !== "" && setSearch({ stream: value === "all" ? undefined : (value as StreamFilter) })
            }
          >
            <SelectTrigger id="log-stream" className="min-w-32">
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {streamFilters.map((stream) => (
                <SelectItem key={stream} value={stream}>
                  {t(`containerLogs.streams.${stream}`)}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        </div>

        <div className="grid min-w-56 flex-1 gap-1.5">
          <Label htmlFor="log-search">{t("containerLogs.search")}</Label>
          <div className="relative">
            <SearchIcon className="text-muted-foreground pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2" />
            <Input
              id="log-search"
              type="search"
              className="pl-8"
              value={view.q}
              onChange={(event) => setSearch({ q: event.target.value === "" ? undefined : event.target.value })}
            />
          </div>
        </div>

        <Button variant="ghost" disabled={!filtered} onClick={() => setSearch({ stream: undefined, q: undefined })}>
          <FilterXIcon data-icon="inline-start" />
          {t("containerLogs.reset")}
        </Button>

        <Button variant="outline" disabled={logs.isFetching} onClick={() => void logs.refetch()}>
          {logs.isFetching ? <Loader2Icon data-icon="inline-start" className="animate-spin" /> : <RefreshCwIcon data-icon="inline-start" />}
          {t("containerLogs.refresh")}
        </Button>

        <Button variant="outline" disabled={shown.length === 0} onClick={() => void copy()}>
          <CopyIcon data-icon="inline-start" />
          {t("containerLogs.copy")}
        </Button>

        <Button variant="outline" disabled={shown.length === 0} onClick={download}>
          <DownloadIcon data-icon="inline-start" />
          {t("containerLogs.download")}
        </Button>
      </div>

      <div className="flex flex-wrap gap-x-6 gap-y-2">
        <Option
          id="log-auto"
          label={t("containerLogs.live")}
          checked={view.auto}
          onChange={(checked) => setSearch({ auto: checked ? true : undefined })}
        />
        <Option
          id="log-wrap"
          label={t("containerLogs.wrap")}
          checked={view.wrap}
          onChange={(checked) => setSearch({ wrap: checked ? undefined : false })}
        />
        <Option
          id="log-time"
          label={t("containerLogs.showTime")}
          checked={view.time}
          onChange={(checked) => setSearch({ time: checked ? undefined : false })}
        />
        <Option
          id="log-color"
          label={t("containerLogs.showColors")}
          checked={view.color}
          onChange={(checked) => setSearch({ color: checked ? undefined : false })}
        />
      </div>

      <div aria-live="polite">
        {live !== "off" && (
          <p role="status" className={live === "failed" ? "text-destructive text-sm" : "text-muted-foreground text-sm"}>
            {t(`containerLogs.liveStatus.${live}`, { seconds: AUTO_REFRESH_MS / 1000 })}
          </p>
        )}
        {dropped > 0 && (
          <p role="status" className="text-muted-foreground text-sm">
            {t("containerLogs.dropped", { lines: dropped })}
          </p>
        )}
        {notice && (
          <p role={notice.kind === "error" ? "alert" : "status"} className={notice.kind === "error" ? "text-destructive text-sm" : "text-sm"}>
            {t(notice.key, { lines: notice.count })}
          </p>
        )}
        {logs.isError && lines.length > 0 && (
          <p role="alert" className="text-destructive text-sm">
            {t("containerLogs.errors.refreshFailed")} {errorText(logs.error)}
          </p>
        )}
      </div>

      {logs.isPending ? (
        <p className="text-muted-foreground flex items-center gap-2">
          <Loader2Icon className="animate-spin" />
          {t("containerLogs.loading")}
        </p>
      ) : logs.isError && lines.length === 0 ? (
        <p role="alert" className="text-destructive">
          {t("containerLogs.errors.loadFailed")} {errorText(logs.error)}
        </p>
      ) : lines.length === 0 ? (
        <p className="text-muted-foreground">{t("containerLogs.empty")}</p>
      ) : (
        <>
          <div
            ref={scroller}
            role="log"
            aria-label={t("containerLogs.logLabel")}
            tabIndex={0}
            // Relative: the sr-only stderr labels are absolutely positioned and would otherwise stretch the page below the log.
            className="bg-muted/40 relative max-h-[65vh] overflow-auto rounded-lg border py-2 font-mono text-xs"
            onScroll={(event) => {
              const element = event.currentTarget;
              stickToEnd.current = element.scrollHeight - element.scrollTop - element.clientHeight < STICK_THRESHOLD_PX;
            }}
          >
            {shown.length === 0 ? (
              <p className="text-muted-foreground px-3 font-sans text-sm">{t("containerLogs.noMatches")}</p>
            ) : (
              shown.map((line, index) => (
                // Lines have no id; the list only grows at the end, so the position is stable.
                <LogRow key={index} line={line} wrap={view.wrap} color={view.color} time={view.time ? formatTime(line, timeFormat) : undefined} />
              ))
            )}
          </div>
          <p className="text-muted-foreground text-sm">
            {t("containerLogs.count", { shown: shown.length, total: lines.length })}
            {logs.dataUpdatedAt > 0 && (
              <>
                {" · "}
                {t("containerLogs.updatedAt", {
                  time: new Intl.DateTimeFormat(i18n.resolvedLanguage, { timeStyle: "medium" }).format(logs.dataUpdatedAt),
                })}
              </>
            )}
          </p>
        </>
      )}
    </div>
  );
}

/**
 * Follows the log into the query's data until `signal` aborts: the follow resumes from the newest loaded line, so
 * the tail is never loaded twice, and reconnects when the aggregator ends the stream (every few minutes, to check
 * the session again), when the container stops (until it runs again) and after a failure. An agent too old to follow
 * ends it: the screen polls instead.
 */
async function runLive(options: {
  queryClient: QueryClient;
  queryKey: readonly unknown[];
  environmentId: string;
  container: string;
  tail: number;
  signal: AbortSignal;
  onState: (state: LiveState) => void;
  onDropped: (lines: number) => void;
}) {
  const { queryClient, queryKey, signal } = options;
  let wait = 0;
  let stopped = false;
  while (!signal.aborted) {
    if (wait > 0 && !(await sleep(wait, signal))) {
      return;
    }

    const since = nextSince(queryClient.getQueryData<LogLine[]>(queryKey) ?? []);
    // A follow of a stopped container opens and ends at once: keep saying "stopped" unless it stays open a while,
    // rather than flashing "connecting" and "live" on every retry.
    const running = stopped ? setTimeout(() => options.onState("live"), LIVE_SETTLE_MS) : undefined;
    if (!stopped) {
      options.onState("connecting");
    }

    try {
      const end = await followLogs({
        environmentId: options.environmentId,
        container: options.container,
        tail: since === null ? options.tail : MAX_LINES,
        since,
        signal,
        onEvent: (event) => {
          if (!stopped) {
            options.onState("live");
          }

          // int64 in the OpenAPI document; a count of lines always fits a number.
          const droppedLines = Number(event.droppedLines);
          if (droppedLines > 0) {
            options.onDropped(droppedLines);
          }

          if (event.lines.length > 0) {
            queryClient.setQueryData<LogLine[]>(queryKey, (current) => appendLines(current ?? [], event.lines, since));
          }
        },
      });
      clearTimeout(running);
      stopped = end === "stopped";
      if (stopped) {
        options.onState("stopped");
      }

      wait = stopped ? LIVE_RETRY_MS : 0;
    } catch (error) {
      clearTimeout(running);
      stopped = false;
      if (signal.aborted) {
        return;
      }

      if (hasStatus(error, 501)) {
        options.onState("unsupported");
        return;
      }

      options.onState("failed");
      wait = LIVE_RETRY_MS;
    }
  }
}

/** Waits, unless aborted first; false when aborted. */
function sleep(ms: number, signal: AbortSignal): Promise<boolean> {
  return new Promise((resolve) => {
    const timer = setTimeout(() => resolve(true), ms);
    signal.addEventListener(
      "abort",
      () => {
        clearTimeout(timer);
        resolve(false);
      },
      { once: true },
    );
  });
}

function formatTime(line: LogLine, format: Intl.DateTimeFormat): string {
  const ms = timeOf(line);
  return ms === null ? "—" : format.format(ms);
}

function LogRow({ line, wrap, color, time }: { line: LogLine; wrap: boolean; color: boolean; time: string | undefined }) {
  const { t } = useTranslation();
  const stderr = line.stream === "Stderr";

  return (
    <div
      className={cn(
        "flex gap-3 border-l-2 px-3 py-px",
        stderr ? "border-destructive bg-destructive/5" : "border-transparent",
        !wrap && "w-max min-w-full",
      )}
    >
      {time !== undefined && <span className="text-muted-foreground shrink-0 select-none">{time}</span>}
      {stderr && <span className="sr-only">{t("containerLogs.streams.stderr")}: </span>}
      <span className={wrap ? "break-all whitespace-pre-wrap" : "whitespace-pre"}>
        {color
          ? parseAnsi(line.text).map((segment, index) =>
              Object.keys(segment.style).length === 0 ? (
                segment.text
              ) : (
                // Segments of a line never move, so the position is a stable key.
                <span key={index} style={cssOf(segment.style)}>
                  {segment.text}
                </span>
              ),
            )
          : stripAnsi(line.text)}
      </span>
    </div>
  );
}

/**
 * Inline style for a run of coloured text. React applies it through the CSSOM, which the panel's CSP allows.
 * Inverse swaps the colours, falling back to the log's own text and background colours.
 */
function cssOf(style: AnsiStyle): CSSProperties {
  const color = style.inverse ? (style.background ?? "var(--background)") : style.color;
  const background = style.inverse ? (style.color ?? "var(--foreground)") : style.background;
  const decorations = [style.underline && "underline", style.strike && "line-through"].filter(Boolean);

  return {
    color,
    backgroundColor: background,
    fontWeight: style.bold ? 700 : undefined,
    opacity: style.dim ? 0.7 : undefined,
    fontStyle: style.italic ? "italic" : undefined,
    textDecorationLine: decorations.length > 0 ? decorations.join(" ") : undefined,
  };
}

function Option({
  id,
  label,
  checked,
  onChange,
}: {
  id: string;
  label: string;
  checked: boolean;
  onChange: (checked: boolean) => void;
}) {
  return (
    <div className="flex items-center gap-2">
      <Checkbox id={id} checked={checked} onCheckedChange={(state) => onChange(state === true)} />
      <Label htmlFor={id} className="font-normal">
        {label}
      </Label>
    </div>
  );
}

function ContainerLogsLoadError() {
  const { t } = useTranslation();

  return (
    <p role="alert" className="text-destructive">
      {t("containers.errors.loadEnvironmentsFailed")}
    </p>
  );
}

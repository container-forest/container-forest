import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { Link, createFileRoute } from "@tanstack/react-router";
import { useMemo } from "react";
import { useTranslation } from "react-i18next";
import { containersQuery, currentMetricsQuery, environmentsQuery, stacksQuery, unmanagedStacksQuery } from "@/api/queries";
import { FilterXIcon, Loader2Icon, RefreshCwIcon, SearchIcon, XIcon } from "@/components/icons";
import { FilterChips } from "@/components/layout/filter-chips";
import { Badge } from "@/components/ui/badge";
import { stackLink, unmanagedStackLink } from "@/features/navigation/paths";
import { useRememberListSearch } from "@/components/navigation/use-remember-list-search";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { type ContainerUsage, ContainerTable } from "@/components/containers/container-table";
import {
  ALL_STACKS,
  type ContainerGroup,
  type ContainersSearch,
  type Environment,
  NO_STACK,
  type StateFilter,
  containersSearchSchema,
  describeError,
  filterContainers,
  matchesStateFilter,
  stateFilters,
} from "@/features/containers/model";
import { useLiveStatus } from "@/components/live/hub-provider";
import { pollingInterval } from "@/features/live/model";

/**
 * Without live updates the list is reloaded this often, so the states do not go stale while the screen is open.
 * With them the agent reports container events; the slow reload covers agents too old to send them.
 */
const REFRESH_INTERVAL_MS = 15_000;
const REFRESH_WHILE_LIVE_MS = 60_000;

export const Route = createFileRoute("/_authed/env/$env/containers/")({
  validateSearch: containersSearchSchema,
  component: ContainersScreen,
  errorComponent: ContainersLoadError,
});

/** The containers of one environment: filters in the URL, start/stop/restart with confirmation and stop timeout. */
function ContainersScreen() {
  const { t } = useTranslation();
  const search = Route.useSearch();
  const { environmentId } = Route.useRouteContext();
  useRememberListSearch("containers", useMemo(() => ({ environmentId, search }), [environmentId, search]));
  const navigate = Route.useNavigate();
  const { data: environments } = useSuspenseQuery(environmentsQuery);
  const environment = environments.find((e) => e.id === environmentId);

  const setSearch = (patch: Partial<ContainersSearch>) => {
    // Navigating to the same search would only re-run the loader.
    if (Object.entries(patch).every(([key, value]) => search[key as keyof ContainersSearch] === value)) {
      return;
    }

    void navigate({ search: (previous) => ({ ...previous, ...patch }), replace: true });
  };

  return (
    <div className="grid gap-6">
      <div className="flex flex-wrap items-end justify-between gap-4">
        <div>
          <h1 className="font-heading flex flex-wrap items-baseline gap-x-3 text-2xl font-semibold">
            {t("containers.title")}
            {environment && <span className="text-muted-foreground text-lg font-medium">{environment.name}</span>}
          </h1>
          <p className="text-muted-foreground mt-1">{t("containers.description")}</p>
        </div>
      </div>

      {environment === undefined ? (
        <p className="text-muted-foreground">{t("containers.noEnvironments")}</p>
      ) : (
        // A new key per environment drops the previous one's dialog and messages.
        <EnvironmentContainers key={environment.id} environment={environment} search={search} setSearch={setSearch} />
      )}
    </div>
  );
}

function EnvironmentContainers({
  environment,
  search,
  setSearch,
}: {
  environment: Environment;
  search: ContainersSearch;
  setSearch: (patch: Partial<ContainersSearch>) => void;
}) {
  const { t, i18n } = useTranslation();
  const live = useLiveStatus();
  const containers = useQuery({
    ...containersQuery(environment.id),
    // An offline agent answers 503 every time; there is nothing to load until it reconnects.
    enabled: environment.isOnline,
    refetchInterval: pollingInterval(live, REFRESH_INTERVAL_MS, REFRESH_WHILE_LIVE_MS),
  });
  // Group headers link to their stack's page: managed or unmanaged, as the aggregator and the agent know them.
  const managed = useQuery(stacksQuery(environment.id));
  const unmanaged = useQuery({ ...unmanagedStacksQuery(environment.id), enabled: environment.isOnline });
  // CPU and memory per container: answered from the aggregator's latest sample, not from the agent.
  const current = useQuery({ ...currentMetricsQuery(environment.id), enabled: environment.isOnline });
  const errorText = (error: unknown) => {
    const { key, detail } = describeError(error);
    return detail ? `${t(key)} ${detail}` : t(key);
  };

  if (!environment.isOnline) {
    return (
      <p role="status" className="text-muted-foreground">
        {t("containers.agentOffline", { name: environment.name })}
      </p>
    );
  }

  const all = containers.data ?? [];
  const shown = filterContainers(all, search);
  // The chips count within the stack and text filters, so each says what choosing it would show.
  const narrowed = filterContainers(all, { ...search, state: undefined });
  const state = search.state ?? "all";
  const filtered = (search.stack ?? ALL_STACKS) !== ALL_STACKS || state !== "all" || !!search.q;
  const stackCount = new Set(all.filter((c) => c.stackName !== null).map((c) => c.stackName)).size;
  const metrics = current.data;
  const usage: ContainerUsage | undefined =
    metrics && metrics.at !== null
      ? {
          byName: new Map(metrics.containers.map((c) => [c.name, c])),
          cpuCount: Number(metrics.host?.cpuCount ?? 0),
          memoryBytes: Number(metrics.host?.memoryTotalBytes ?? 0),
        }
      : undefined;

  const groupTitle = (group: ContainerGroup) => {
    if (group.stackName === null) {
      return t("containers.outsideStacks");
    }
    if (managed.data?.some((stack) => stack.name === group.stackName)) {
      return (
        <Link {...stackLink(environment.slug, group.stackName)} className="hover:underline">
          {group.stackName}
        </Link>
      );
    }
    if (unmanaged.data?.some((stack) => stack.name === group.stackName)) {
      return (
        <span className="flex items-center gap-2">
          <Link {...unmanagedStackLink(environment.slug, group.stackName)} className="hover:underline">
            {group.stackName}
          </Link>
          <Badge variant="outline">{t("containers.unmanaged")}</Badge>
        </span>
      );
    }
    return group.stackName;
  };

  return (
    // One column that may shrink: a wide table scrolls inside its card instead of widening the page.
    <div className="grid grid-cols-1 gap-4">
      {all.length > 0 && (
        <p className="text-muted-foreground -mt-4 text-sm">{t("containers.summary", { containers: all.length, stacks: stackCount })}</p>
      )}
      <div className="flex flex-wrap items-center gap-3">
        <div className="relative w-full sm:w-72">
          <SearchIcon className="text-muted-foreground pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2" />
          <Input
            type="search"
            className="pl-8"
            aria-label={t("containers.filters.search")}
            placeholder={t("containers.filters.search")}
            value={search.q ?? ""}
            onChange={(event) => setSearch({ q: event.target.value === "" ? undefined : event.target.value })}
          />
        </div>
        <FilterChips
          label={t("containers.filters.state")}
          chips={stateFilters
            .filter((f) => f === "all" || f === state || narrowed.some((c) => matchesStateFilter(c, f)))
            .map((f) => ({
              key: f,
              label: t(`containers.filters.states.${f}`),
              count: narrowed.filter((c) => matchesStateFilter(c, f)).length,
              tone: f === "problems" ? ("bad" as const) : undefined,
            }))}
          value={state}
          onChange={(f) => setSearch({ state: f === "all" ? undefined : (f as StateFilter) })}
        />
        {search.stack !== undefined && search.stack !== ALL_STACKS && (
          <Button variant="secondary" size="sm" className="rounded-full" onClick={() => setSearch({ stack: undefined })} title={t("containers.filters.clearStack")}>
            {search.stack === NO_STACK ? t("containers.filters.outsideChip") : t("containers.filters.stackChip", { name: search.stack })}
            <XIcon data-icon="inline-end" />
          </Button>
        )}
        {filtered && (
          <Button variant="ghost" size="sm" onClick={() => setSearch({ stack: undefined, state: undefined, q: undefined })}>
            <FilterXIcon data-icon="inline-start" />
            {t("containers.filters.reset")}
          </Button>
        )}
        <Button variant="outline" className="sm:ml-auto" disabled={containers.isFetching} onClick={() => void containers.refetch()}>
          {containers.isFetching ? (
            <Loader2Icon data-icon="inline-start" className="animate-spin" />
          ) : (
            <RefreshCwIcon data-icon="inline-start" />
          )}
          {t("containers.refresh")}
        </Button>
      </div>

      {containers.isPending ? (
        <p className="text-muted-foreground flex items-center gap-2">
          <Loader2Icon className="animate-spin" />
          {t("containers.loading")}
        </p>
      ) : containers.isError && all.length === 0 ? (
        <p role="alert" className="text-destructive">
          {t("containers.errors.loadFailed")} {errorText(containers.error)}
        </p>
      ) : all.length === 0 ? (
        <p className="text-muted-foreground">{t("containers.empty")}</p>
      ) : (
        <>
          {shown.length > 0 && (
            <div className="bg-card rounded-xl border px-2 py-1">
              <ContainerTable
                environmentId={environment.id}
                containers={shown}
                groupTitle={groupTitle}
                openAll={!!search.q?.trim() || state !== "all" || search.stack !== undefined}
                usage={usage}
              />
            </div>
          )}
          <p className="text-muted-foreground text-sm">
            {shown.length === 0
              ? t("containers.noMatches")
              : t("containers.count", { shown: shown.length, total: all.length })}
            {containers.dataUpdatedAt > 0 && (
              <>
                {" · "}
                {t("containers.updatedAt", {
                  time: new Intl.DateTimeFormat(i18n.resolvedLanguage, { timeStyle: "medium" }).format(containers.dataUpdatedAt),
                })}
              </>
            )}
          </p>
        </>
      )}
    </div>
  );
}

function ContainersLoadError() {
  const { t } = useTranslation();

  return (
    <p role="alert" className="text-destructive">
      {t("containers.errors.loadEnvironmentsFailed")}
    </p>
  );
}

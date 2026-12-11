import { useQueries, useQuery } from "@tanstack/react-query";
import { Link, createFileRoute } from "@tanstack/react-router";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { aggregatorInfoQuery, currentMetricsQuery, environmentsQuery } from "@/api/queries";
import { CreateEnvironmentDialog, EditEnvironmentDialog } from "@/components/environments/environment-dialogs";
import { ErrorText } from "@/components/form-messages";
import { HealthDot, StackSquares, SummaryText } from "@/components/home/home-cards";
import { useHomeData } from "@/components/home/use-home-data";
import { LockIcon, Loader2Icon, MoreHorizontalIcon, PencilIcon, SearchIcon, ServerIcon, UsersIcon } from "@/components/icons";
import { DocumentTitle } from "@/components/layout/document-title";
import { Button } from "@/components/ui/button";
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu";
import { FilterChips } from "@/components/layout/filter-chips";
import { Meter } from "@/components/layout/meter";
import { useRememberListSearch } from "@/components/navigation/use-remember-list-search";
import { Badge } from "@/components/ui/badge";
import { Input } from "@/components/ui/input";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import {
  DISK_FULL_RATIO,
  type Environment,
  type EnvironmentsSearch,
  type FleetFilter,
  type HostUsage,
  STATUS_REFRESH_MS,
  agentStatusOf,
  describeError,
  environmentsSearchOf,
  filterEnvironmentsByText,
  fleetFilters,
  hostUsageOf,
  agentTargetVersion,
  isAgentBehind,
  matchesFleetFilter,
  tokenStateOf,
} from "@/features/environments/model";
import { type EnvironmentData, environmentSummary, stackHealths } from "@/features/home/model";
import { formatDateTime } from "@/lib/format";
import { rowActionsClass, rowClass, rowLinkClass } from "@/lib/row-link";
import { cn } from "@/lib/utils";
import { useLiveStatus } from "@/components/live/hub-provider";
import { pollingInterval } from "@/features/live/model";
import { environmentLink } from "@/features/navigation/paths";

export const Route = createFileRoute("/_authed/environments/")({
  validateSearch: (raw: Record<string, unknown>) => environmentsSearchOf(raw),
  loader: ({ context }) => context.queryClient.ensureQueryData(environmentsQuery),
  component: EnvironmentsScreen,
});

/** Every environment the user may see with its agent's status; administrators also create and edit them. */
function EnvironmentsScreen() {
  const { t, i18n } = useTranslation();
  const { me } = Route.useRouteContext();
  const search = Route.useSearch();
  useRememberListSearch("environments", search);
  const navigate = Route.useNavigate();
  const live = useLiveStatus();
  const environments = useQuery({ ...environmentsQuery, refetchInterval: pollingInterval(live, STATUS_REFRESH_MS) });

  const setSearch = (patch: Partial<EnvironmentsSearch>) => {
    // Navigating to the same search would only re-run the loader.
    if (Object.entries(patch).every(([key, value]) => search[key as keyof EnvironmentsSearch] === value)) {
      return;
    }

    void navigate({ search: (previous) => ({ ...previous, ...patch }), replace: true });
  };

  const all = environments.data ?? [];
  // Host usage from the aggregator's latest sample; stack health as on Home.
  const metrics = useQueries({
    queries: all.map((e) => ({ ...currentMetricsQuery(e.id), enabled: e.isOnline })),
  });
  const usageById = new Map(all.map((e, i) => [e.id, e.isOnline ? hostUsageOf(metrics[i]?.data) : undefined]));
  const { data, latest } = useHomeData({ fetchAgents: true });
  const dataById = new Map(data.map((d) => [d.environment.id, d]));
  const { data: info } = useQuery(aggregatorInfoQuery);
  const newest = agentTargetVersion(all, info?.version);

  const byText = filterEnvironmentsByText(all, search.q);
  const show = search.show ?? "all";
  const shown = byText.filter((e) => matchesFleetFilter(e, show, newest, usageById.get(e.id)));
  const count = (filter: FleetFilter) => byText.filter((e) => matchesFleetFilter(e, filter, newest, usageById.get(e.id))).length;
  const error = environments.error ? describeError(environments.error) : undefined;
  const online = all.filter((e) => agentStatusOf(e) === "online").length;
  const stackCount = data.reduce((sum, d) => sum + (d.stacks?.length ?? 0), 0);

  return (
    <div className="grid grid-cols-1 gap-6">
      <DocumentTitle parts={[t("layout.nav.environments")]} />
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div>
          <h1 className="font-heading text-[26px] font-bold tracking-tight">{t("environments.title")}</h1>
          <p className="text-muted-foreground mt-1 flex flex-wrap gap-x-3.5 gap-y-1 text-[13px]">
            <span>{t("environments.summary.online", { online, total: all.length })}</span>
            <span>{t("home.counts.stacks", { count: stackCount })}</span>
            {info ? (
              <span>{t("environments.summary.aggregator", { version: info.version })}</span>
            ) : (
              newest && <span>{t("environments.summary.newest", { version: newest })}</span>
            )}
          </p>
        </div>
        {/* Only a convenience: the aggregator refuses non-administrators anyway. */}
        {me.isAdmin && <CreateEnvironmentDialog />}
      </div>

      <div className="flex flex-wrap items-center justify-between gap-3">
        <FilterChips
          label={t("environments.filters.label")}
          value={show}
          onChange={(key) => setSearch({ show: key === "all" ? undefined : (key as FleetFilter) })}
          chips={fleetFilters.map((filter) => ({
            key: filter,
            label: t(`environments.filters.${filter}`),
            count: count(filter),
            tone: filter === "offline" ? "bad" : filter === "all" ? undefined : "warn",
          }))}
        />
        <div className="relative w-full sm:w-64">
          <SearchIcon className="text-muted-foreground pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2" />
          <Input
            type="search"
            aria-label={t("environments.filters.search")}
            placeholder={t("environments.filters.search")}
            className="pl-8"
            value={search.q ?? ""}
            onChange={(event) => setSearch({ q: event.target.value === "" ? undefined : event.target.value })}
          />
        </div>
      </div>

      {error && all.length > 0 && (
        <ErrorText>
          {t("environments.errors.refreshFailed")} {t(error.key)} {error.detail}
        </ErrorText>
      )}

      {environments.isPending ? (
        <p className="text-muted-foreground flex items-center gap-2">
          <Loader2Icon className="animate-spin" />
          {t("environments.loading")}
        </p>
      ) : error && all.length === 0 ? (
        <ErrorText>
          {t("environments.errors.loadFailed")} {t(error.key)} {error.detail}
        </ErrorText>
      ) : all.length === 0 ? (
        <p className="text-muted-foreground">{me.isAdmin ? t("environments.emptyAdmin") : t("environments.empty")}</p>
      ) : (
        <>
          <div className="bg-card rounded-[14px] border px-2 py-1">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>{t("environments.columns.name")}</TableHead>
                  <TableHead className="hidden @2xl:table-cell">{t("environments.columns.cpu")}</TableHead>
                  <TableHead className="hidden @2xl:table-cell">{t("environments.columns.memory")}</TableHead>
                  <TableHead className="hidden @lg:table-cell">{t("environments.columns.disk")}</TableHead>
                  <TableHead className="hidden @4xl:table-cell">{t("environments.columns.stacks")}</TableHead>
                  <TableHead>{t("environments.columns.status")}</TableHead>
                  {me.isAdmin && <TableHead className="w-0" />}
                </TableRow>
              </TableHeader>
              <TableBody>
                {shown.map((environment) => (
                  <EnvironmentRow
                    key={environment.id}
                    environment={environment}
                    usage={usageById.get(environment.id)}
                    data={dataById.get(environment.id)}
                    latest={latest}
                    behind={isAgentBehind(environment, newest)}
                    isAdmin={me.isAdmin}
                    language={i18n.resolvedLanguage}
                  />
                ))}
              </TableBody>
            </Table>
          </div>
          {shown.length < all.length && (
            <p className="text-muted-foreground text-sm">
              {shown.length === 0 ? t("environments.noMatches") : t("environments.count", { shown: shown.length, total: all.length })}
            </p>
          )}
        </>
      )}
    </div>
  );
}

const percent = (ratio: number) => `${Math.round(ratio * 100)}%`;

/** Editing, the agent and access, in a ⋯ menu of the row. */
function EnvironmentMenu({ environment }: { environment: Environment }) {
  const { t } = useTranslation();
  const [editing, setEditing] = useState(false);
  return (
    <>
      <DropdownMenu>
        <DropdownMenuTrigger asChild>
          <Button variant="outline" size="icon-sm" aria-label={`${t("environments.columns.actions")}: ${environment.name}`}>
            <MoreHorizontalIcon />
          </Button>
        </DropdownMenuTrigger>
        <DropdownMenuContent align="end">
          <DropdownMenuItem onSelect={() => setEditing(true)}>
            <PencilIcon />
            {t("environments.edit.title")}
          </DropdownMenuItem>
          <DropdownMenuItem asChild>
            <Link to="/env/$env/access" params={{ env: environment.slug }}>
              <UsersIcon />
              {t("environment.tabs.access")}
            </Link>
          </DropdownMenuItem>
          <DropdownMenuItem asChild>
            <Link to="/env/$env/agent" params={{ env: environment.slug }}>
              <ServerIcon />
              {t("environment.tabs.agent")}
            </Link>
          </DropdownMenuItem>
        </DropdownMenuContent>
      </DropdownMenu>
      <EditEnvironmentDialog environment={environment} open={editing} onOpenChange={setEditing} />
    </>
  );
}

function UsageCell({ ratio, warnAt, className }: { ratio: number | null | undefined; warnAt?: number; className?: string }) {
  return (
    <TableCell className={className}>
      {ratio === null || ratio === undefined ? (
        <span className="text-muted-foreground">—</span>
      ) : (
        <Meter text={percent(ratio)} ratio={ratio} warnAt={warnAt} className="w-28 [&>span:first-child]:text-[13px] [&>span:first-child]:font-bold" />
      )}
    </TableCell>
  );
}

function EnvironmentRow({
  environment,
  usage,
  data,
  latest,
  behind,
  isAdmin,
  language,
}: {
  environment: Environment;
  usage: HostUsage | undefined;
  data: EnvironmentData | undefined;
  latest: Parameters<typeof stackHealths>[1];
  behind: boolean;
  isAdmin: boolean;
  language: string | undefined;
}) {
  const { t } = useTranslation();
  const status = agentStatusOf(environment);
  const token = tokenStateOf(environment, new Date());
  const stacks = data ? stackHealths(data, latest) : undefined;
  const summary = environmentSummary(stacks?.map((s) => s.health), environment);

  return (
    <TableRow className={rowClass}>
      <TableCell className="whitespace-normal">
        <span className="flex items-center gap-2">
          <HealthDot health={status === "online" ? "ok" : status === "offline" ? "bad" : "idle"} />
          <Link {...environmentLink(environment.slug)} className={cn("font-semibold", rowLinkClass)}>
            {environment.name}
          </Link>
          {environment.isPrivate && (
            <span className="text-muted-foreground inline-flex items-center gap-1 text-xs" title={t("environments.private")}>
              <LockIcon className="size-3.5" />
              <span className="sr-only">{t("environments.private")}</span>
            </span>
          )}
        </span>
        <span className="text-muted-foreground block pl-4 text-xs break-all">{environment.agentHostname ?? "—"}</span>
      </TableCell>
      <UsageCell ratio={usage?.cpu} className="hidden @2xl:table-cell" />
      <UsageCell ratio={usage?.memory} className="hidden @2xl:table-cell" />
      <UsageCell ratio={usage?.disk} warnAt={DISK_FULL_RATIO} className="hidden @lg:table-cell" />
      <TableCell className="hidden @4xl:table-cell">
        <div className="grid max-w-56 gap-1">
          <StackSquares stacks={stacks} />
          <SummaryText summary={summary} />
        </div>
      </TableCell>
      <TableCell className="whitespace-normal">
        <span className={cn("flex flex-wrap items-center gap-1.5 text-sm font-bold", behind && "text-warn")}>
          {environment.agentVersion ?? "—"}
          {behind && <Badge variant="outline" className="border-warn/50 text-warn">{t("environments.behind")}</Badge>}
        </span>
        <span className={cn("block text-xs", status === "offline" ? "text-bad" : "text-muted-foreground")}>
          {status === "online"
            ? usage
              ? t("environments.uptime", { count: Math.floor(usage.uptimeSeconds / 86_400), hours: Math.floor((usage.uptimeSeconds % 86_400) / 3600) })
              : t("environments.status.online")
            : status === "offline"
              ? environment.lastSeenAt
                ? t("environments.lastSeen", { time: formatDateTime(environment.lastSeenAt, language) })
                : t("environments.status.offline")
              : token !== "none"
                ? t(`environments.token.${token}`)
                : t("environments.status.notEnrolled")}
        </span>
      </TableCell>
      {isAdmin && (
        <TableCell className={cn("text-right", rowActionsClass)}>
          <EnvironmentMenu environment={environment} />
        </TableCell>
      )}
    </TableRow>
  );
}

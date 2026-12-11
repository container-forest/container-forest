import { type UseQueryResult, useIsFetching, useQuery, useQueryClient, useSuspenseQuery } from "@tanstack/react-query";
import { Link, createFileRoute } from "@tanstack/react-router";
import { Fragment, useMemo, useState } from "react";
import { useTranslation } from "react-i18next";
import {
  containersQuery,
  deploymentOverviewQuery,
  environmentsQuery,
  stacksQuery,
  unmanagedStacksQuery,
} from "@/api/queries";
import { isEditorRole } from "@/api/users";
import { ErrorText } from "@/components/form-messages";
import { HealthDot } from "@/components/home/home-cards";
import {
  BoltIcon,
  BoxIcon,
  FilterXIcon,
  LinkIcon,
  Loader2Icon,
  RefreshCwIcon,
  RotateCwIcon,
  SearchIcon,
  UndoIcon,
} from "@/components/icons";
import { DocumentTitle } from "@/components/layout/document-title";
import { StatePill } from "@/components/layout/state-pill";
import { FilterChips } from "@/components/layout/filter-chips";
import { useLiveStatus } from "@/components/live/hub-provider";
import { useRememberListSearch } from "@/components/navigation/use-remember-list-search";
import { CreateStackDialog } from "@/components/stacks/create-stack-dialog";
import { type ContainerColumn, ContainerBars, ExpandButton, StackContainerRows } from "@/components/stacks/stack-list-parts";
import { type StackQuickResult, StackQuickActions } from "@/components/stacks/stack-quick-actions";
import { UnmanagedStacksSection } from "@/components/stacks/unmanaged-stacks-section";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import type { Container, Environment } from "@/features/containers/model";
import { type Health, type PlacedDeployment, stackHealth } from "@/features/home/model";
import { pollingInterval } from "@/features/live/model";
import { originParam } from "@/features/navigation/back";
import { deploymentLink, stackLink } from "@/features/navigation/paths";
import {
  type Stack,
  type StackListFilter,
  type StacksSearch,
  describeError,
  filterStacksByText,
  filterUnmanagedStacks,
  isStacksFiltered,
  matchesStackFilter,
  shortCommit,
  showsUnmanaged,
  stackListFilters,
  stacksSearchSchema,
} from "@/features/stacks/model";
import { formatAgo, formatDateTime } from "@/lib/format";
import { rowActionsClass, rowClass, rowLinkClass } from "@/lib/row-link";
import { cn } from "@/lib/utils";

export const Route = createFileRoute("/_authed/env/$env/stacks/")({
  validateSearch: stacksSearchSchema,
  component: StacksScreen,
  errorComponent: StacksLoadError,
});

/**
 * The stacks of one environment, problems first: health, containers, source, the deployed commit and how it got
 * there, automation, quick actions; a row folds open to its containers. Chips with counts and a text filter narrow
 * the list (both in the URL); unmanaged stacks are a group underneath, open by default.
 */
function StacksScreen() {
  const { t, i18n } = useTranslation();
  const search = Route.useSearch();
  const { me, environmentId } = Route.useRouteContext();
  useRememberListSearch("stacks", useMemo(() => ({ environmentId, search }), [environmentId, search]));
  const navigate = Route.useNavigate();
  const live = useLiveStatus();
  const { data: environments } = useSuspenseQuery(environmentsQuery);
  const environment = environments.find((e) => e.id === environmentId);
  const online = environment?.isOnline === true;
  const stacks = useQuery(stacksQuery(environmentId));
  const containers = useQuery({ ...containersQuery(environmentId), enabled: online, refetchInterval: pollingInterval(live, 15_000, 60_000) });
  const unmanaged = useQuery({ ...unmanagedStacksQuery(environmentId), enabled: online });
  const latest = useQuery(deploymentOverviewQuery).data?.latest;
  const [result, setResult] = useState<StackQuickResult>();

  const setSearch = (patch: Partial<StacksSearch>) => {
    // Navigating to the same search would only re-run the loader.
    if (Object.entries(patch).every(([key, value]) => search[key as keyof StacksSearch] === value)) {
      return;
    }

    void navigate({ search: (previous) => ({ ...previous, ...patch }), replace: true });
  };

  if (environment === undefined) {
    return <p className="text-muted-foreground">{t("stacks.noEnvironments")}</p>;
  }

  const rows = withHealth(filterStacksByText(stacks.data ?? [], search), latest, online ? containers.data : undefined);
  const unmanagedShown = filterUnmanagedStacks(unmanaged.data ?? [], search);
  const counts = Object.fromEntries(
    stackListFilters.map((f) => [f, f === "unmanaged" ? unmanagedShown.length : rows.filter((r) => matchesStackFilter(f, r.stack, r.health)).length]),
  ) as Record<StackListFilter, number>;
  const show = search.show ?? "all";
  const lastDeployment = latest?.find((d) => d.environmentId === environmentId);

  return (
    // One column that may shrink: a wide table scrolls inside its card instead of widening the page.
    <div className="grid grid-cols-1 gap-4">
      <DocumentTitle parts={[t("layout.nav.stacks")]} />
      <div className="flex flex-wrap items-start justify-between gap-4">
        <div className="grid gap-1">
          <h1 className="font-heading flex flex-wrap items-center gap-x-3 text-[26px] font-bold tracking-tight">
            {t("stacks.title")}
            <span className="bg-muted text-muted-foreground rounded-md px-2 py-0.5 text-[13px] font-semibold tracking-normal">{environment.name}</span>
          </h1>
          <p className="text-muted-foreground flex flex-wrap gap-x-3.5 text-[13px]">
            {stacks.data && <span>{t("stacks.summary.stacks", { count: stacks.data.length })}</span>}
            {containers.data && online && <span>{t("stacks.summary.containers", { count: containers.data.length })}</span>}
            {lastDeployment && (
              <span>{t("stacks.summary.lastDeployment", { when: formatAgo(lastDeployment.queuedAt, new Date(), i18n.resolvedLanguage) })}</span>
            )}
          </p>
        </div>
        <div className="flex flex-wrap gap-2">
          <RefreshButton environmentId={environmentId} />
          {/* Adding a stack takes Editor on the environment; hiding is cosmetic, the aggregator answers 403 otherwise. */}
          {(me.isAdmin || isEditorRole(environment.role)) && <CreateStackDialog environmentId={environment.id} />}
        </div>
      </div>

      <div className="mt-2 flex flex-wrap items-center gap-3">
        <div className="relative w-full sm:w-72">
          <SearchIcon className="text-muted-foreground pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2" />
          <kbd className="text-muted-foreground pointer-events-none absolute top-1/2 right-2.5 -translate-y-1/2 rounded border px-1.5 font-mono text-[11px]">
            /
          </kbd>
          <Input
            type="search"
            className="pr-8 pl-8"
            aria-label={t("stacks.filters.search")}
            placeholder={t("stacks.filters.searchPlaceholder")}
            value={search.q ?? ""}
            onChange={(event) => setSearch({ q: event.target.value === "" ? undefined : event.target.value })}
          />
        </div>
        <FilterChips
          label={t("stacks.filters.label")}
          chips={stackListFilters
            .filter((f) => f === "all" || counts[f] > 0 || f === show)
            .map((f) => ({ key: f, label: t(`stacks.filters.chips.${f}`), count: counts[f], tone: f === "attention" ? "bad" : f === "held" ? "warn" : undefined }))}
          value={show}
          onChange={(f) => setSearch({ show: f === "all" ? undefined : (f as StackListFilter) })}
        />
        {isStacksFiltered(search) && (
          <Button variant="ghost" size="sm" onClick={() => setSearch({ show: undefined, q: undefined })}>
            <FilterXIcon data-icon="inline-start" />
            {t("stacks.filters.reset")}
          </Button>
        )}
      </div>

      <QuickResult env={environment.slug} result={result} />
      {show !== "unmanaged" && (
        <ManagedStacks
          environment={environment}
          stacks={stacks}
          rows={rows.filter((r) => matchesStackFilter(show, r.stack, r.health))}
          containers={online ? containers.data : undefined}
          onResult={setResult}
        />
      )}
      {showsUnmanaged(search) && (
        <UnmanagedStacksSection environment={environment} search={search} containers={online ? containers.data : undefined} />
      )}
    </div>
  );
}

const healthRank: Record<Health, number> = { bad: 0, warn: 1, unknown: 2, ok: 3, idle: 4 };

/** Each stack with its health, problems first, then by name. */
function withHealth(stacks: readonly Stack[], latest: readonly PlacedDeployment[] | undefined, containers: readonly Container[] | undefined) {
  const latestByStack = new Map((latest ?? []).map((d) => [d.stackId, d]));
  return stacks
    .map((stack) => ({ stack, latest: latestByStack.get(stack.id), health: stackHealth(stack, latestByStack.get(stack.id), containers) }))
    .sort((a, b) => healthRank[a.health] - healthRank[b.health] || a.stack.name.localeCompare(b.stack.name));
}

/** Reloads the managed and the unmanaged lists and the containers. */
function RefreshButton({ environmentId }: { environmentId: string }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const keys = [stacksQuery(environmentId).queryKey, unmanagedStacksQuery(environmentId).queryKey, containersQuery(environmentId).queryKey];
  const fetching = useIsFetching({ predicate: (q) => keys.some((k) => JSON.stringify(k) === JSON.stringify(q.queryKey)) }) > 0;

  return (
    <Button
      variant="outline"
      disabled={fetching}
      onClick={() => void Promise.all(keys.map((queryKey) => queryClient.refetchQueries({ queryKey, exact: true })))}
    >
      {fetching ? <Loader2Icon data-icon="inline-start" className="animate-spin" /> : <RefreshCwIcon data-icon="inline-start" />}
      {t("stacks.refresh")}
    </Button>
  );
}

function ManagedStacks({
  environment,
  stacks,
  rows,
  containers,
  onResult,
}: {
  environment: Environment;
  stacks: UseQueryResult<Stack[]>;
  rows: ReturnType<typeof withHealth>;
  containers: readonly Container[] | undefined;
  onResult: (result: StackQuickResult | undefined) => void;
}) {
  const { t, i18n } = useTranslation();
  const [open, setOpen] = useState<ReadonlySet<string>>(new Set());
  const now = new Date();

  if (stacks.isPending) {
    return (
      <p className="text-muted-foreground flex items-center gap-2">
        <Loader2Icon className="animate-spin" />
        {t("stacks.loading")}
      </p>
    );
  }

  if (stacks.isError) {
    const { key, detail } = describeError(stacks.error);
    return (
      <ErrorText>
        {t("stacks.loadFailed")} {t(key)} {detail}
      </ErrorText>
    );
  }

  if (stacks.data.length === 0) {
    return <p className="text-muted-foreground">{t("stacks.empty", { name: environment.name })}</p>;
  }

  if (rows.length === 0) {
    return <p className="text-muted-foreground">{t("stacks.filters.noMatch")}</p>;
  }

  const toggle = (name: string) =>
    setOpen((previous) => {
      const next = new Set(previous);
      if (!next.delete(name)) {
        next.add(name);
      }
      return next;
    });

  return (
    <div className="bg-card rounded-[14px] border px-2 py-1">
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>{t("stacks.columns.stack")}</TableHead>
            <TableHead>{t("stacks.columns.containers")}</TableHead>
            <TableHead className="hidden @2xl:table-cell">{t("stacks.columns.source")}</TableHead>
            <TableHead className="hidden @lg:table-cell">{t("stacks.columns.deployed")}</TableHead>
            <TableHead className="hidden @4xl:table-cell">{t("stacks.columns.automation")}</TableHead>
            <TableHead className="text-right">
              <span className="sr-only">{t("stacks.columns.actions")}</span>
            </TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {rows.map(({ stack, latest: last, health }) => {
            const own = containers?.filter((c) => c.stackName === stack.name);
            const expanded = open.has(stack.name);
            const trigger = last && last.status === "Succeeded" && last.commit === stack.deployedCommit ? last.trigger : undefined;
            return (
              <Fragment key={stack.id}>
                <TableRow className={rowClass}>
                  <TableCell className="whitespace-normal">
                    <span className="flex items-center gap-2">
                      <ExpandButton open={expanded} name={stack.name} onToggle={() => toggle(stack.name)} />
                      <HealthDot health={health} />
                      <Link {...stackLink(environment.slug, stack.name)} className={cn("font-semibold", rowLinkClass)}>
                        {stack.name}
                      </Link>
                      {stack.heldCommit && (
                        <StatePill tone="warn" className="hidden sm:inline-flex">
                          {t("stack.status.held").toLowerCase()}
                        </StatePill>
                      )}
                      {stack.isSystem && <StatePill tone="idle">{t("stacks.system")}</StatePill>}
                    </span>
                  </TableCell>
                  <TableCell>
                    <ContainerBars containers={own} />
                  </TableCell>
                  <TableCell className="text-muted-foreground hidden font-mono text-xs @2xl:table-cell">
                    {stack.repositoryName ?? t("stacks.repositoryGone")} · {stack.branch} · {stack.composePath}
                  </TableCell>
                  <TableCell className="hidden text-sm @lg:table-cell">
                    {stack.deployedCommit && stack.deployedAt ? (
                      <span title={formatDateTime(stack.deployedAt, i18n.resolvedLanguage)}>
                        <span className="font-mono whitespace-nowrap">{shortCommit(stack.deployedCommit)}</span>
                        <span className="text-muted-foreground">
                          {trigger && ` · ${t(`deployments.trigger.${trigger}`)}`} · {formatAgo(stack.deployedAt, now, i18n.resolvedLanguage)}
                        </span>
                      </span>
                    ) : (
                      <span className="text-muted-foreground">{t("stacks.notDeployed")}</span>
                    )}
                  </TableCell>
                  <TableCell className="hidden @4xl:table-cell">
                    <Automation stack={stack} />
                  </TableCell>
                  <TableCell className={cn("text-right", rowActionsClass)}>
                    <StackQuickActions stack={stack} onResult={onResult} />
                  </TableCell>
                </TableRow>
                {expanded && (
                  <StackContainerRows
                    env={environment.slug}
                    containers={own}
                    columns={managedContainerColumns}
                    from={originParam({ kind: "stack", stackName: stack.name })}
                  />
                )}
              </Fragment>
            );
          })}
        </TableBody>
      </Table>
    </div>
  );
}

/** Under Containers, Source, Deployed and Automation, with their classes. */
const managedContainerColumns: ContainerColumn[] = [
  { show: "state" },
  { show: "image", className: "hidden @2xl:table-cell" },
  { show: "status", className: "hidden @lg:table-cell" },
  { show: null, className: "hidden @4xl:table-cell" },
];

/** Icons for what runs on its own: deploy on push, the CI deploy hook, the image hook, restart on file change. */
function Automation({ stack }: { stack: Stack }) {
  const { t } = useTranslation();
  const items = [
    !!stack.heldCommit && ({ key: "held", Icon: UndoIcon } as const),
    stack.deployOnPush && ({ key: "deployOnPush", Icon: BoltIcon } as const),
    stack.hasDeployHook && ({ key: "deployHook", Icon: LinkIcon } as const),
    stack.hasImageHook && ({ key: "imageHook", Icon: BoxIcon } as const),
    stack.restartOnFileChange && ({ key: "restartOnFileChange", Icon: RotateCwIcon } as const),
  ].filter((item) => item !== false);

  return (
    <span className="text-primary flex gap-1.5">
      {items.map(({ key, Icon }) => (
        <Icon key={key} className="size-4" role="img" aria-label={t(`stacks.automation.${key}`)}>
          <title>{t(`stacks.automation.${key}`)}</title>
        </Icon>
      ))}
    </span>
  );
}

/** The outcome of the last quick action, above the list; a deployment links to its log. */
function QuickResult({ env, result }: { env: string; result: StackQuickResult | undefined }) {
  const { t } = useTranslation();

  return (
    <div aria-live="polite" className="empty:absolute">
      {result?.kind === "deployed" && (
        <p role="status" className="text-sm">
          {t("stacks.quick.deployQueued", { name: result.stack })}{" "}
          <Link {...deploymentLink(env, result.stack, result.deploymentNumber)} className="font-medium underline">
            {t("stacks.quick.openDeployment")}
          </Link>
        </p>
      )}
      {result?.kind === "done" && (
        <p role="status" className="text-sm">
          {t(`stacks.quick.done.${result.action}`, { name: result.stack })}
        </p>
      )}
      {result?.kind === "composeFailed" && (
        <ErrorText>
          {t("stacks.quick.composeFailed", { name: result.stack })} {result.error}
        </ErrorText>
      )}
      {result?.kind === "error" && (
        <ErrorText>
          {result.stack}: {t(result.key)} {result.detail}
        </ErrorText>
      )}
    </div>
  );
}

function StacksLoadError() {
  const { t } = useTranslation();

  return <ErrorText>{t("stacks.loadEnvironmentsFailed")}</ErrorText>;
}

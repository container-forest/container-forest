import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { type ErrorComponentProps, createFileRoute } from "@tanstack/react-router";
import { type ComponentType, type FormEvent, type ReactNode, type SVGProps, useState } from "react";
import { useTranslation } from "react-i18next";
import { auditQuery, environmentsQuery, usersQuery } from "@/api/queries";
import { AuditTarget } from "@/components/audit/audit-target";
import { CopyButton } from "@/components/copy-button";
import { ErrorText } from "@/components/form-messages";
import {
  BoxIcon,
  ChevronLeftIcon,
  ChevronRightIcon,
  FilterXIcon,
  KeyIcon,
  LayersIcon,
  Loader2Icon,
  LockIcon,
  PlayIcon,
  RefreshCwIcon,
  SearchIcon,
  ServerIcon,
  SettingsIcon,
  TerminalIcon,
  TokenIcon,
  UsersIcon,
  WarningIcon,
} from "@/components/icons";
import { FilterChips } from "@/components/layout/filter-chips";
import { type PillTone, StatePill } from "@/components/layout/state-pill";
import { useRememberListSearch } from "@/components/navigation/use-remember-list-search";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Sheet, SheetContent, SheetDescription, SheetTitle } from "@/components/ui/sheet";
import {
  AUDIT_PAGE_SIZE,
  type AuditCategory,
  type AuditEntry,
  type AuditSearch,
  activeChip,
  auditCategories,
  auditChips,
  auditPeriods,
  auditQueryOf,
  auditSearchSchema,
  chipFilters,
  dayOf,
  entryTone,
  entryWhen,
  isFiltered,
  isKnownAction,
  isKnownChannel,
  pageRange,
  periodFilters,
  periodOf,
} from "@/features/audit/model";
import { describeError } from "@/features/stacks/model";
import { formatTimestamp } from "@/lib/format";
import { cn } from "@/lib/utils";

/** Radix Select cannot hold an empty value; "all" stands for "no filter", which the URL leaves out. */
const ALL = "all";

export const Route = createFileRoute("/_authed/audit/")({
  validateSearch: auditSearchSchema,
  // The open entry is not part of the query: opening one does not reload the page of the log.
  loaderDeps: ({ search: { entry: _entry, ...search } }) => auditQueryOf(search),
  loader: ({ context, deps }) => context.queryClient.ensureQueryData(auditQuery(deps)),
  component: AuditScreen,
  errorComponent: AuditLoadError,
});

/**
 * The audit log for administrators: who did what, newest first, narrowed by shortcuts (failed, sign-in, …), who,
 * environment, period and name. An entry opens in a side panel with everything recorded about it.
 */
function AuditScreen() {
  const { t } = useTranslation();
  const search = Route.useSearch();
  useRememberListSearch("audit", search);
  const navigate = Route.useNavigate();
  // The previous page stays on screen while the next one loads, so the list does not jump.
  const log = useQuery({
    ...auditQuery(auditQueryOf(search)),
    placeholderData: keepPreviousData,
  });
  const selected = search.entry ? log.data?.entries.find((e) => e.id === search.entry) : undefined;

  // Any filter change starts again from the first page and closes the open entry; replace keeps filter changes out
  // of the history.
  const setFilters = (next: Partial<AuditSearch>) =>
    navigate({
      search: (previous) => ({
        ...previous,
        ...next,
        page: undefined,
        entry: undefined,
      }),
      replace: true,
    });
  const setPage = (page: number) =>
    navigate({
      search: (previous) => ({
        ...previous,
        page: page > 1 ? page : undefined,
        entry: undefined,
      }),
    });
  const open = (entry: string | undefined) =>
    navigate({
      search: (previous) => ({ ...previous, entry }),
      replace: true,
      resetScroll: false,
    });

  return (
    <div className={cn("grid gap-4", selected && "xl:pr-[25rem]")}>
      <FilterChips
        label={t("audit.chips.label")}
        chips={auditChips.map((chip) => ({
          key: chip.key,
          label: t(`audit.chips.${chip.key}`),
          tone: chip.key === "failed" || chip.key === "denied" ? "bad" : undefined,
        }))}
        value={activeChip(search) ?? ""}
        onChange={(key) => setFilters(chipFilters(key))}
      />

      <AuditFilters search={search} setFilters={setFilters} refreshing={log.isFetching} onRefresh={() => void log.refetch()} />

      {log.isError && !log.data ? (
        <ErrorText>
          {t("audit.loadFailed")} {t(describeError(log.error).key)}
        </ErrorText>
      ) : !log.data ? (
        <p className="text-muted-foreground flex items-center gap-2">
          <Loader2Icon className="animate-spin" />
        </p>
      ) : log.data.entries.length === 0 ? (
        <p className="text-muted-foreground">{isFiltered(search) ? t("audit.emptyFiltered") : t("audit.empty")}</p>
      ) : (
        <>
          <ul className="bg-card grid max-w-4xl gap-0.5 rounded-[14px] border p-2">
            {log.data.entries.map((entry) => (
              <EntryRow key={entry.id} entry={entry} selected={entry.id === selected?.id} onOpen={() => open(entry.id)} />
            ))}
          </ul>
          <Pager page={Number(log.data.page)} total={Number(log.data.total)} onPage={setPage} />
        </>
      )}

      <Sheet open={selected !== undefined} onOpenChange={(isOpen) => !isOpen && open(undefined)} modal={false}>
        <SheetContent
          className="w-full gap-0 overflow-y-auto p-5 sm:max-w-[25rem] data-[side=right]:sm:max-w-[25rem]"
          // The list stays usable beside the panel: a click there opens another entry instead of closing this one.
          onInteractOutside={(event) => event.preventDefault()}
        >
          {selected && (
            <EntryDetails
              entry={selected}
              onSameDay={() =>
                selected.actorId &&
                setFilters({
                  user: selected.actorId,
                  from: dayOf(selected.occurredAt),
                  to: dayOf(selected.occurredAt),
                  category: undefined,
                  outcome: undefined,
                  environment: undefined,
                  q: undefined,
                })
              }
            />
          )}
        </SheetContent>
      </Sheet>
    </div>
  );
}

const categoryIcons: Record<AuditCategory, ComponentType<SVGProps<SVGSVGElement>>> = {
  Account: LockIcon,
  Users: UsersIcon,
  Tokens: TokenIcon,
  Environments: ServerIcon,
  Stacks: LayersIcon,
  Deployments: PlayIcon,
  Containers: BoxIcon,
  Secrets: KeyIcon,
  System: SettingsIcon,
};

const toneClass = {
  bad: "bg-bad/15 text-bad",
  ok: "bg-ok/15 text-ok",
  primary: "bg-primary/15 text-primary",
  idle: "bg-muted text-muted-foreground",
} as const;

function EntryIcon({ entry }: { entry: AuditEntry }) {
  const Icon =
    entry.outcome !== "Succeeded"
      ? WarningIcon
      : entry.action.startsWith("ContainerExec") || entry.action.startsWith("ContainerAttach") || entry.action === "ContainerTerminalClosed"
        ? TerminalIcon
        : (categoryIcons[entry.category] ?? SettingsIcon);
  return (
    <span
      aria-hidden
      className={cn("grid size-[34px] shrink-0 place-items-center rounded-[9px] [&>svg]:size-[18px]", toneClass[entryTone(entry)])}
    >
      <Icon />
    </span>
  );
}

function EntryRow({ entry, selected, onOpen }: { entry: AuditEntry; selected: boolean; onOpen: () => void }) {
  const { t, i18n } = useTranslation();
  const { data: environments } = useQuery(environmentsQuery);
  const action = isKnownAction(entry.action) ? t(`audit.actions.${entry.action}`) : entry.action;
  const channel = isKnownChannel(entry.channel) ? t(`audit.channels.${entry.channel}`) : entry.channel;
  const environment = environments?.find((e) => e.id === entry.environmentId)?.name;
  const when = entryWhen(entry.occurredAt, new Date(), i18n.resolvedLanguage);
  const target = entry.targetName ?? entry.targetId;
  const meta = [entry.actorName ?? t("audit.unknownActor"), environment, channel, entry.address, entry.details].filter(Boolean);

  return (
    <li>
      <button
        type="button"
        aria-pressed={selected}
        onClick={onOpen}
        className={cn(
          "focus-visible:ring-ring/50 flex w-full items-center gap-3 rounded-[10px] px-3 py-2.5 text-left outline-none focus-visible:ring-3",
          selected ? "bg-primary/[0.12] shadow-[inset_3px_0_0_var(--color-primary)]" : "hover:bg-muted/60",
        )}
      >
        <EntryIcon entry={entry} />
        <span className="grid min-w-0 flex-1 gap-0.5">
          <span className="truncate text-[15px] font-semibold">
            {action}
            {target && <span className={cn("font-bold", entry.targetKind === "File" && "font-mono text-sm")}> {target}</span>}
          </span>
          {/* Written partly by the aggregator in English (details); not translated. */}
          <span className="text-muted-foreground truncate text-[12.5px]">{meta.join(" · ")}</span>
        </span>
        <time
          dateTime={entry.occurredAt}
          title={formatTimestamp(entry.occurredAt, i18n.resolvedLanguage)}
          className="text-muted-foreground shrink-0 text-[13px] tabular-nums"
        >
          {when.kind === "yesterday" ? t("audit.yesterday") : when.text}
        </time>
      </button>
    </li>
  );
}

const outcomeTone: Record<AuditEntry["outcome"], PillTone> = {
  Succeeded: "ok",
  Denied: "bad",
  Failed: "warn",
};

function EntryDetails({ entry, onSameDay }: { entry: AuditEntry; onSameDay: () => void }) {
  const { t, i18n } = useTranslation();
  const { data: environments } = useQuery(environmentsQuery);
  const action = isKnownAction(entry.action) ? t(`audit.actions.${entry.action}`) : entry.action;
  const channel = isKnownChannel(entry.channel) ? t(`audit.channels.${entry.channel}`) : entry.channel;
  const environment = environments?.find((e) => e.id === entry.environmentId)?.name;

  return (
    <div className="grid gap-4">
      <div className="grid gap-2.5 pr-8">
        <StatePill tone="idle" className="text-foreground">
          {t(`audit.categories.${entry.category}`)}
        </StatePill>
        <SheetTitle className="font-heading text-lg leading-snug font-bold">
          {action}
          {(entry.targetName ?? entry.targetId) && (
            <>
              {" "}
              <span className="font-extrabold">
                <AuditTarget entry={entry} />
              </span>
            </>
          )}
        </SheetTitle>
        <SheetDescription className="sr-only">{t("audit.detail.description")}</SheetDescription>
      </div>

      <dl className="grid grid-cols-[5.5rem_1fr] gap-x-4 gap-y-2.5 text-[13px]">
        <Fact label={t("audit.detail.when")}>{formatTimestamp(entry.occurredAt, i18n.resolvedLanguage)}</Fact>
        <Fact label={t("audit.detail.who")}>{entry.actorName ?? t("audit.unknownActor")}</Fact>
        <Fact label={t("audit.detail.via")}>{channel}</Fact>
        {entry.address && (
          <Fact label={t("audit.detail.from")}>
            <span className="font-mono">{entry.address}</span>
          </Fact>
        )}
        {environment && <Fact label={t("audit.detail.environment")}>{environment}</Fact>}
        <Fact label={t("audit.detail.outcome")}>
          <StatePill tone={outcomeTone[entry.outcome]}>{t(`audit.outcomes.${entry.outcome}`)}</StatePill>
        </Fact>
      </dl>

      {entry.details && (
        // Written by the aggregator in English (what changed, why it was refused); not translated.
        <pre
          lang="en"
          className="bg-background/60 rounded-[10px] border px-3.5 py-3 font-mono text-[12.5px] leading-relaxed break-words whitespace-pre-wrap"
        >
          {entry.details}
        </pre>
      )}

      <div className="flex flex-wrap gap-2">
        {entry.actorId && (
          <Button variant="outline" size="sm" onClick={onSameDay}>
            {t("audit.detail.sameDay", {
              name: entry.actorName ?? entry.actorId,
            })}
          </Button>
        )}
        <CopyButton text={window.location.href} label={t("audit.detail.copyLink")} />
      </div>
    </div>
  );
}

function Fact({ label, children }: { label: string; children: ReactNode }) {
  return (
    <>
      <dt className="text-muted-foreground">{label}</dt>
      <dd className="min-w-0 font-medium break-words">{children}</dd>
    </>
  );
}

/** A compact menu whose trigger reads "Who: anyone". */
function CompactSelect({
  label,
  value,
  onChange,
  children,
}: {
  label: string;
  value: string;
  onChange: (value: string) => void;
  children: ReactNode;
}) {
  return (
    // Radix reports "" while the value matches no item (the list is loading); that is not a choice.
    <Select value={value} onValueChange={(next) => next !== "" && next !== value && onChange(next)}>
      <SelectTrigger size="sm" aria-label={label} className="h-[30px] rounded-[9px] text-[13px]">
        <span className="text-muted-foreground">{label}:</span>
        <SelectValue />
      </SelectTrigger>
      <SelectContent>{children}</SelectContent>
    </Select>
  );
}

function AuditFilters({
  search,
  setFilters,
  refreshing,
  onRefresh,
}: {
  search: AuditSearch;
  setFilters: (next: Partial<AuditSearch>) => void;
  refreshing: boolean;
  onRefresh: () => void;
}) {
  const { t } = useTranslation();
  // Names for the filters only: the log shows without them.
  const users = useQuery(usersQuery);
  const environments = useQuery(environmentsQuery);
  const [text, setText] = useState(search.q ?? "");
  const now = new Date();
  const period = periodOf(search, now);

  // Searching asks the aggregator, so it runs on Enter, not on every key.
  const onSearch = (event: FormEvent) => {
    event.preventDefault();
    setFilters({ q: text.trim() || undefined });
  };

  return (
    <div className="flex flex-wrap items-center gap-2">
      <CompactSelect
        label={t("audit.filters.user")}
        value={search.user ?? ALL}
        onChange={(value) => setFilters({ user: value === ALL ? undefined : value })}
      >
        <SelectItem value={ALL}>{t("audit.filters.anyone")}</SelectItem>
        {(users.data ?? []).map((user) => (
          <SelectItem key={user.id} value={user.id}>
            {user.userName}
          </SelectItem>
        ))}
      </CompactSelect>

      <CompactSelect
        label={t("audit.filters.environment")}
        value={search.environment ?? ALL}
        onChange={(value) => setFilters({ environment: value === ALL ? undefined : value })}
      >
        <SelectItem value={ALL}>{t("audit.filters.all")}</SelectItem>
        {(environments.data ?? []).map((environment) => (
          <SelectItem key={environment.id} value={environment.id}>
            {environment.name}
          </SelectItem>
        ))}
      </CompactSelect>

      <CompactSelect
        label={t("audit.filters.category")}
        value={search.category ?? ALL}
        onChange={(value) => setFilters({ category: auditCategories.find((c) => c === value) })}
      >
        <SelectItem value={ALL}>{t("audit.filters.all")}</SelectItem>
        {auditCategories.map((category) => (
          <SelectItem key={category} value={category}>
            {t(`audit.categories.${category}`)}
          </SelectItem>
        ))}
      </CompactSelect>

      <CompactSelect
        label={t("audit.filters.period")}
        value={period}
        onChange={(value) => {
          const next = auditPeriods.find((p) => p === value);
          if (next) {
            setFilters(periodFilters(next, now));
          }
        }}
      >
        {auditPeriods.map((p) => (
          <SelectItem key={p} value={p}>
            {t(`audit.periods.${p}`)}
          </SelectItem>
        ))}
      </CompactSelect>

      {period === "custom" && (
        <span className="flex items-center gap-1.5">
          <Input
            aria-label={t("audit.filters.from")}
            type="date"
            className="h-[30px] w-36 text-[13px]"
            value={search.from ?? ""}
            max={search.to}
            onChange={(event) => setFilters({ from: event.target.value || undefined })}
          />
          <span className="text-muted-foreground">–</span>
          <Input
            aria-label={t("audit.filters.to")}
            type="date"
            className="h-[30px] w-36 text-[13px]"
            value={search.to ?? ""}
            min={search.from}
            onChange={(event) => setFilters({ to: event.target.value || undefined })}
          />
        </span>
      )}

      <form className="relative min-w-52 flex-1 sm:max-w-72" onSubmit={onSearch} role="search">
        <SearchIcon className="text-muted-foreground pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2" />
        <Input
          type="search"
          aria-label={t("audit.filters.search")}
          className="h-[30px] pl-8 text-[13px]"
          maxLength={100}
          placeholder={t("audit.filters.searchPlaceholder")}
          value={text}
          onChange={(event) => setText(event.target.value)}
        />
      </form>

      {isFiltered(search) && (
        <Button
          variant="ghost"
          size="sm"
          onClick={() => {
            setText("");
            setFilters({
              category: undefined,
              outcome: undefined,
              user: undefined,
              environment: undefined,
              q: undefined,
              from: undefined,
              to: undefined,
            });
          }}
        >
          <FilterXIcon data-icon="inline-start" />
          {t("audit.filters.clear")}
        </Button>
      )}

      <Button
        variant="ghost"
        size="icon-sm"
        className="ml-auto"
        disabled={refreshing}
        onClick={onRefresh}
        aria-label={t("audit.refresh")}
        title={t("audit.refresh")}
      >
        {refreshing ? <Loader2Icon className="animate-spin" /> : <RefreshCwIcon />}
      </Button>
    </div>
  );
}

function Pager({ page, total, onPage }: { page: number; total: number; onPage: (page: number) => void }) {
  const { t } = useTranslation();
  const range = pageRange(page, AUDIT_PAGE_SIZE, total);

  return (
    <div className="flex max-w-4xl flex-wrap items-center justify-between gap-3">
      <p className="text-muted-foreground text-[13px]">{t("audit.range", { ...range, total })}</p>
      <div className="flex gap-2">
        <Button variant="outline" size="sm" disabled={!range.hasPrevious} onClick={() => onPage(page - 1)}>
          <ChevronLeftIcon data-icon="inline-start" />
          {t("audit.previous")}
        </Button>
        <Button variant="outline" size="sm" disabled={!range.hasNext} onClick={() => onPage(page + 1)}>
          {t("audit.next")}
          <ChevronRightIcon data-icon="inline-end" />
        </Button>
      </div>
    </div>
  );
}

function AuditLoadError({ error }: ErrorComponentProps) {
  const { t } = useTranslation();
  const { key, detail } = describeError(error);

  return (
    <ErrorText>
      {t("audit.loadFailed")} {t(key)} {detail}
    </ErrorText>
  );
}

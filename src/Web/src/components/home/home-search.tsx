import { type LinkProps, useNavigate, useRouter } from "@tanstack/react-router";
import { type KeyboardEvent, type MouseEvent, type ReactNode, useEffect, useId, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { HealthDot } from "@/components/home/home-cards";
import { BoxIcon, FileSearchIcon, HistoryIcon, LayersIcon, PlayIcon, SearchIcon, ServerIcon } from "@/components/icons";
import type { EnvironmentData, PlacedDeployment } from "@/features/home/model";
import {
  containerLogsLink,
  containerMetricsLink,
  containerTerminalLink,
  containersLink,
  stackDeploymentsLink,
  stackLink,
  stacksLink,
  unmanagedStackLink,
} from "@/features/navigation/paths";
import { useStoredState } from "@/features/navigation/sidebar";
import {
  type ActionResult,
  type Match,
  type SearchResult,
  actionsOf,
  matchOf,
  recentPicksState,
  rememberPick,
  searchPages,
  search,
} from "@/features/search/model";
import { cn } from "@/lib/utils";

function actionLink(result: ActionResult): LinkProps {
  const env = result.environment.slug;
  if (result.target === "stack") {
    const params = { env, stack: result.stack.name };
    switch (result.action) {
      case "deployments":
        return stackDeploymentsLink(env, result.stack.name);
      case "secrets":
        return { to: "/env/$env/stacks/$stack/secrets", params };
      case "automation":
        return { to: "/env/$env/stacks/$stack/automation", params };
      case "settings":
        return { to: "/env/$env/stacks/$stack/settings", params };
    }
  }

  const name = result.container.name;
  switch (result.action) {
    case "logs":
      return containerLogsLink(env, name);
    case "metrics":
      return containerMetricsLink(env, name);
    case "terminal":
      return containerTerminalLink(env, name);
    // A change is never made from here: the container's page opens with its confirmation.
    case "restart":
    case "stop":
    case "start":
      return { ...containerLogsLink(env, name), search: { do: result.action } };
  }
}

/** Where a result leads: a stack's page, a container's log, an environment's stacks, the page itself, or an action. */
export function resultLink(result: SearchResult): LinkProps {
  switch (result.kind) {
    case "stack":
      return stackLink(result.environment.slug, result.stack.name);
    case "unmanaged":
      return unmanagedStackLink(result.environment.slug, result.name);
    case "container":
      return containerLogsLink(result.environment.slug, result.container.name);
    case "image":
      return { ...containersLink(result.environment.slug), search: { q: result.image } };
    case "environment":
      return stacksLink(result.environment.slug);
    case "page":
      return { to: result.page.to };
    case "action":
      return actionLink(result);
  }
}

/** True for a key press that types a character into a field, as opposed to a shortcut or a movement. */
function typesCharacter(event: globalThis.KeyboardEvent): boolean {
  return event.key.length === 1 && !event.ctrlKey && !event.metaKey && !event.altKey;
}

function isEditable(target: EventTarget | null): boolean {
  return (
    target instanceof HTMLElement &&
    (target.isContentEditable || target.tagName === "INPUT" || target.tagName === "TEXTAREA" || target.tagName === "SELECT")
  );
}

/** One line of the list, whatever it came from: a result, an action, or a remembered pick. */
interface Row {
  key: string;
  name: string;
  match: Match | undefined;
  details?: string;
  icon: ReactNode;
  /** The environment's name, on results that belong to one. */
  chip?: string;
  href: string;
  /** Tab shows its actions. */
  result?: SearchResult;
}

interface RowGroup {
  key: string;
  title: string;
  rows: Row[];
}

/**
 * The search on the home page and in the Ctrl K dialog: typing anywhere on the home page starts it (nothing else there
 * takes letters), results come as you type, grouped, and the arrows and Enter pick one; Ctrl+Enter opens it in a new
 * tab, and Tab on a stack or container lists what can be done with it. Before anything is typed, the dialog offers
 * recent picks. A combobox in ARIA terms: focus stays in the field.
 */
export function HomeSearch({
  data,
  latest,
  isAdmin,
  inline = false,
  onPick,
}: {
  data: readonly EnvironmentData[];
  latest: readonly PlacedDeployment[] | undefined;
  isAdmin: boolean;
  /** In the Ctrl K dialog: focused at once, results under the field instead of over the page, no page-wide typing. */
  inline?: boolean;
  /** Called after a result is chosen, to close the dialog. */
  onPick?: () => void;
}) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const router = useRouter();
  const input = useRef<HTMLInputElement>(null);
  const listId = useId();
  const [query, setQuery] = useState("");
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(0);
  // Tab on a stack or container: the list shows its actions until Shift+Tab or Esc.
  const [scope, setScope] = useState<SearchResult>();
  const [recent, setRecent] = useStoredState(recentPicksState);

  const actionLabel = (action: ActionResult["action"]) => t(`home.search.action.${action}`);
  const hrefOf = (link: LinkProps) => router.buildLocation(link as Parameters<typeof router.buildLocation>[0]).href;
  const toRow = (result: SearchResult): Row => {
    const href = hrefOf(resultLink(result));
    const chip = result.kind === "page" ? undefined : result.environment.name;
    switch (result.kind) {
      case "stack":
        return { key: result.key, name: result.stack.name, match: result.match, details: `${result.stack.branch} · ${result.stack.composePath}`, icon: <HealthDot health={result.health} />, chip, href, result };
      case "unmanaged":
        return { key: result.key, name: result.name, match: result.match, details: t("home.search.unmanaged"), icon: <LayersIcon className="text-muted-foreground size-4" />, chip, href };
      case "container":
        return {
          key: result.key,
          name: result.container.name,
          match: result.match,
          details: [result.container.stackName, result.container.statusText, result.match ? undefined : t("home.search.image", { image: result.container.image })]
            .filter(Boolean)
            .join(" · "),
          icon: <HealthDot health={result.health} />,
          chip,
          href,
          result,
        };
      case "image":
        return { key: result.key, name: result.image, match: result.match, details: t("home.search.imageContainers", { count: result.containers }), icon: <BoxIcon className="text-muted-foreground size-4" />, chip, href };
      case "environment":
        return { key: result.key, name: result.environment.name, match: result.match, details: `/env/${result.environment.slug}`, icon: <ServerIcon className="text-muted-foreground size-4" />, href };
      case "page":
        return { key: result.key, name: result.label, match: result.match, icon: <FileSearchIcon className="text-muted-foreground size-4" />, href };
      case "action": {
        const target = result.target === "stack" ? result.stack.name : result.container.name;
        const label = actionLabel(result.action);
        // The match is in the target's name, after "<action> · ".
        const offset = label.length + 3;
        return {
          key: result.key,
          name: `${label} · ${target}`,
          match: result.match && [result.match[0] + offset, result.match[1] + offset],
          icon: <PlayIcon className="text-muted-foreground size-4" />,
          chip,
          href,
        };
      }
    }
  };

  const trimmed = query.trim();
  const groups: RowGroup[] = (() => {
    if (scope) {
      const rows = actionsOf(scope)
        .map(toRow)
        .map((row) => ({ ...row, match: trimmed === "" ? undefined : matchOf(row.name, trimmed.toLowerCase()) }))
        .filter((row) => trimmed === "" || row.match);
      const name = scope.kind === "stack" ? scope.stack.name : scope.kind === "container" ? scope.container.name : "";
      return [{ key: "scope", title: t("home.search.actionsOf", { name }), rows }];
    }

    if (trimmed === "") {
      if (inline && recent.length === 0) {
        const rows = searchPages.filter((page) => isAdmin || !page.admin).slice(0, 3).map((page) => ({
          key: `p:${page.key}`, name: t(`layout.nav.${page.key}`), href: page.to, match: undefined,
          icon: <FileSearchIcon className="text-muted-foreground size-4" />,
        }));
        return [{ key: "suggested", title: t("home.search.groups.suggested"), rows }];
      }
      return inline && recent.length > 0
        ? [{ key: "recent", title: t("home.search.groups.recent"), rows: recent.map((r) => ({ ...r, match: undefined, icon: <HistoryIcon className="text-muted-foreground size-4" /> })) }]
        : [];
    }

    return search(query, data, latest, (page) => t(`layout.nav.${page.key}`), isAdmin, actionLabel).map((group) => ({
      key: group.kind,
      title: t(`home.search.groups.${group.kind}`),
      rows: group.results.map(toRow),
    }));
  })();
  const rows = groups.flatMap((g) => g.rows);
  const current = rows[Math.min(active, rows.length - 1)];
  const listing = scope !== undefined || trimmed !== "" || (inline && rows.length > 0);
  const showResults = (inline || open) && listing;

  useEffect(() => {
    if (inline) {
      input.current?.focus();
      return;
    }
    const onKeyDown = (event: globalThis.KeyboardEvent) => {
      // A dialog or menu open over the page keeps its keys.
      if (event.defaultPrevented || isEditable(event.target) || document.querySelector("[role=dialog], [role=menu]")) {
        return;
      }
      if (event.key === "/") {
        event.preventDefault();
        input.current?.focus();
      } else if (typesCharacter(event)) {
        // Focused during keydown, the field receives the character itself.
        input.current?.focus();
      }
    };
    document.addEventListener("keydown", onKeyDown);
    return () => document.removeEventListener("keydown", onKeyDown);
  }, [inline]);

  const go = (row: Row, newTab: boolean) => {
    setRecent(rememberPick(recent, { key: row.key, name: row.name, details: row.details ?? row.chip, href: row.href }));
    if (newTab) {
      window.open(row.href, "_blank", "noopener");
      return;
    }

    void navigate({ href: row.href });
    onPick?.();
  };

  const leaveScope = () => {
    setScope(undefined);
    setQuery("");
    setActive(0);
  };

  const onKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      if (rows.length > 0) {
        const step = event.key === "ArrowDown" ? 1 : -1;
        setActive((i) => (Math.min(i, rows.length - 1) + step + rows.length) % rows.length);
      }
      setOpen(true);
    } else if (event.key === "Enter" && current && showResults) {
      event.preventDefault();
      go(current, event.ctrlKey || event.metaKey);
    } else if (event.key === "Tab" && !event.shiftKey && !scope && current?.result && showResults) {
      event.preventDefault();
      setScope(current.result);
      setQuery("");
      setActive(0);
    } else if (event.key === "Tab" && event.shiftKey && scope) {
      event.preventDefault();
      leaveScope();
    } else if (event.key === "Escape") {
      if (scope) {
        // The dialog stays open: Esc only leaves the actions.
        event.preventDefault();
        event.stopPropagation();
        leaveScope();
        return;
      }
      if (query === "") {
        input.current?.blur();
      }
      setQuery("");
    } else if (event.key === "Backspace" && scope && query === "") {
      leaveScope();
    }
  };

  const hint = t("home.search.hint");

  return (
    <div
      className="relative"
      onBlur={(event) => {
        if (!event.currentTarget.contains(event.relatedTarget)) {
          setOpen(false);
        }
      }}
    >
      <div
        className={cn(
          "flex items-center gap-3 px-4",
          inline
            ? "border-b"
            : "bg-card focus-within:border-ring focus-within:ring-ring/30 rounded-xl border shadow-xs focus-within:ring-3",
        )}
      >
        <SearchIcon className="text-muted-foreground size-5 shrink-0" aria-hidden />
        {scope && (
          <span className="bg-muted shrink-0 rounded px-1.5 py-0.5 text-xs font-medium">
            {scope.kind === "stack" ? scope.stack.name : scope.kind === "container" ? scope.container.name : ""}
          </span>
        )}
        <input
          ref={input}
          type="search"
          role="combobox"
          aria-label={t("home.search.label")}
          aria-expanded={showResults}
          aria-controls={listId}
          aria-autocomplete="list"
          aria-activedescendant={showResults && current ? `${listId}-${current.key}` : undefined}
          placeholder={inline ? t("home.search.jumpPlaceholder") : t("home.search.placeholder")}
          className="placeholder:text-muted-foreground h-12 min-w-0 flex-1 bg-transparent text-base outline-none [&::-webkit-search-cancel-button]:hidden"
          value={query}
          autoComplete="off"
          spellCheck={false}
          onChange={(event) => {
            setQuery(event.target.value);
            setActive(0);
            setOpen(true);
          }}
          onFocus={() => setOpen(true)}
          onKeyDown={onKeyDown}
        />
        {query === "" && !scope ? (
          inline ? (
            <kbd className="text-muted-foreground rounded border px-1.5 font-mono text-[11px]">Esc</kbd>
          ) : (
            <span className="text-muted-foreground hidden items-center gap-2 text-xs md:flex">
              {hint}
              <kbd className="rounded border px-1.5 font-mono text-[11px]">Ctrl K</kbd>
            </span>
          )
        ) : (
          <>
            <span className="text-muted-foreground hidden text-xs md:block">{t("home.search.results", { count: rows.length })}</span>
            <button
              type="button"
              className="text-muted-foreground hover:text-foreground rounded border px-1.5 font-mono text-[11px]"
              aria-label={t("home.search.clear")}
              title={t("home.search.clear")}
              onClick={() => {
                leaveScope();
                input.current?.focus();
              }}
            >
              Esc
            </button>
          </>
        )}
      </div>

      {inline && !listing && <p className="text-muted-foreground px-4 py-3 text-sm">{t("jump.empty")}</p>}
      {showResults && (
        <div
          id={listId}
          role="listbox"
          aria-label={t("home.search.label")}
          className={cn(
            "max-h-[min(32rem,70vh)] overflow-y-auto",
            inline
              ? "max-h-[min(28rem,60vh)] p-2"
              : "bg-popover text-popover-foreground absolute inset-x-0 top-full z-30 mt-2 rounded-xl border p-2 shadow-lg",
          )}
        >
          {rows.length === 0 ? (
            <p className="text-muted-foreground px-3 py-2 text-sm">{t("home.search.none", { query: trimmed })}</p>
          ) : (
            groups
              .filter((group) => group.rows.length > 0)
              .map((group) => (
                <div key={group.key} role="group" aria-label={group.title} className="grid">
                  <p className="text-muted-foreground px-3 pt-2 pb-1 text-xs font-semibold" aria-hidden>
                    {group.title}
                  </p>
                  {group.rows.map((row) => (
                    <ResultRow
                      key={row.key}
                      id={`${listId}-${row.key}`}
                      row={row}
                      active={row === current}
                      onHover={() => setActive(rows.indexOf(row))}
                      onGo={(newTab) => go(row, newTab)}
                    />
                  ))}
                </div>
              ))
          )}
          {rows.length > 0 && <KeyHints canAct={current?.result !== undefined || scope !== undefined} />}
        </div>
      )}
    </div>
  );
}

function ResultRow({
  id,
  row,
  active,
  onHover,
  onGo,
}: {
  id: string;
  row: Row;
  active: boolean;
  onHover: () => void;
  onGo: (newTab: boolean) => void;
}) {
  const { t } = useTranslation();
  const onClick = (event: MouseEvent<HTMLAnchorElement>) => {
    // A middle click or Shift-click is the browser's; a plain click navigates inside the panel.
    if (event.button !== 0 || event.shiftKey || event.altKey) {
      return;
    }
    event.preventDefault();
    onGo(event.ctrlKey || event.metaKey);
  };

  return (
    <a
      href={row.href}
      id={id}
      role="option"
      aria-selected={active}
      tabIndex={-1}
      onMouseMove={onHover}
      onClick={onClick}
      className={cn(
        "flex items-center gap-3 rounded-lg px-3 py-2 text-sm",
        active && "bg-primary/15 text-foreground shadow-[inset_2px_0_0_var(--color-primary)]",
      )}
    >
      <span className="flex size-4 shrink-0 items-center justify-center" aria-hidden>
        {row.icon}
      </span>
      <span className="truncate font-semibold">
        <Highlighted text={row.name} match={row.match} />
      </span>
      {row.details && <span className="text-muted-foreground min-w-0 truncate text-xs">{row.details}</span>}
      <span className="ml-auto flex shrink-0 items-center gap-2">
        {active && <span className="text-muted-foreground hidden text-xs sm:inline">↵ {t("home.search.open")}</span>}
        {row.chip && <span className="text-muted-foreground rounded border px-1.5 text-xs font-semibold">{row.chip}</span>}
      </span>
    </a>
  );
}

/** The keys of the list, under it. */
function KeyHints({ canAct }: { canAct: boolean }) {
  const { t } = useTranslation();
  const key = (label: string) => <kbd className="rounded border px-1 font-mono text-[11px]">{label}</kbd>;
  return (
    <div className="text-muted-foreground mt-2 hidden items-center gap-4 border-t px-3 pt-2 pb-1 text-xs md:flex" aria-hidden>
      <span className="flex items-center gap-1.5">
        {key("↑")}
        {key("↓")} {t("home.search.keys.choose")}
      </span>
      <span className="flex items-center gap-1.5">
        {key("↵")} {t("home.search.keys.open")}
      </span>
      <span className="flex items-center gap-1.5">
        {key("Ctrl")}
        {key("↵")} {t("home.search.keys.newTab")}
      </span>
      {canAct && (
        <span className="flex items-center gap-1.5">
          {key("Tab")} {t("home.search.keys.actions")}
        </span>
      )}
      <span className="ml-auto flex items-center gap-1.5">
        {key("Esc")} {t("home.search.keys.close")}
      </span>
    </div>
  );
}

function Highlighted({ text, match }: { text: string; match: Match | undefined }) {
  if (!match) {
    return text;
  }

  const [start, end] = match;
  return (
    <>
      {text.slice(0, start)}
      <span className="decoration-primary underline decoration-2 underline-offset-4">{text.slice(start, end)}</span>
      {text.slice(end)}
    </>
  );
}

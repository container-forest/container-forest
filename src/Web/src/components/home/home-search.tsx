import { Link, type LinkProps, useNavigate } from "@tanstack/react-router";
import { type KeyboardEvent, useEffect, useId, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { HealthDot } from "@/components/home/home-cards";
import { FileSearchIcon, LayersIcon, SearchIcon, ServerIcon, XIcon } from "@/components/icons";
import type { EnvironmentData, PlacedDeployment } from "@/features/home/model";
import { containerLogsLink, stackLink, stacksLink, unmanagedStackLink } from "@/features/navigation/paths";
import { type Match, type SearchResult, search } from "@/features/search/model";
import { cn } from "@/lib/utils";

/** Where a result leads: a stack's page, a container's log, an environment's stacks, or the page itself. */
export function resultLink(result: SearchResult): LinkProps {
  switch (result.kind) {
    case "stack":
      return stackLink(result.environment.slug, result.stack.name);
    case "unmanaged":
      return unmanagedStackLink(result.environment.slug, result.name);
    case "container":
      return containerLogsLink(result.environment.slug, result.container.name);
    case "environment":
      return stacksLink(result.environment.slug);
    case "page":
      return { to: result.page.to };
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

/**
 * The search on the home page: typing anywhere on the page starts it (nothing else there takes letters), results come
 * as you type, grouped, and the arrows and Enter pick one. A combobox in ARIA terms: focus stays in the field.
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
  const input = useRef<HTMLInputElement>(null);
  const listId = useId();
  const [query, setQuery] = useState("");
  const [open, setOpen] = useState(false);
  const [active, setActive] = useState(0);

  const groups = search(query, data, latest, (page) => t(`layout.nav.${page.key}`), isAdmin);
  const results = groups.flatMap((g) => g.results);
  const current = results[Math.min(active, results.length - 1)];
  const showResults = (inline || open) && query.trim() !== "";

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

  const onKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      if (results.length > 0) {
        const step = event.key === "ArrowDown" ? 1 : -1;
        setActive((i) => (Math.min(i, results.length - 1) + step + results.length) % results.length);
      }
      setOpen(true);
    } else if (event.key === "Enter" && current && showResults) {
      event.preventDefault();
      void navigate(resultLink(current));
      onPick?.();
    } else if (event.key === "Escape") {
      if (query === "") {
        input.current?.blur();
      }
      setQuery("");
    }
  };

  return (
    <div
      className="relative"
      onBlur={(event) => {
        if (!event.currentTarget.contains(event.relatedTarget)) {
          setOpen(false);
        }
      }}
    >
      <div className="bg-card focus-within:border-ring focus-within:ring-ring/30 flex items-center gap-3 rounded-xl border px-4 shadow-xs focus-within:ring-3">
        <SearchIcon className="text-muted-foreground size-5 shrink-0" aria-hidden />
        <input
          ref={input}
          type="search"
          role="combobox"
          aria-label={t("home.search.label")}
          aria-expanded={showResults}
          aria-controls={listId}
          aria-autocomplete="list"
          aria-activedescendant={showResults && current ? `${listId}-${current.key}` : undefined}
          placeholder={t("home.search.placeholder")}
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
        {query === "" ? (
          <span className="text-muted-foreground hidden text-xs md:block">{t("home.search.hint")}</span>
        ) : (
          <>
            <span className="text-muted-foreground hidden text-xs md:block">{t("home.search.results", { count: results.length })}</span>
            <button
              type="button"
              className="text-muted-foreground hover:text-foreground rounded-md p-1"
              aria-label={t("home.search.clear")}
              onClick={() => {
                setQuery("");
                input.current?.focus();
              }}
            >
              <XIcon className="size-4" />
            </button>
          </>
        )}
      </div>

      {inline && query.trim() === "" && <p className="text-muted-foreground mt-3 px-1 text-sm">{t("jump.empty")}</p>}
      {showResults && (
        <div
          id={listId}
          role="listbox"
          aria-label={t("home.search.label")}
          className={cn(
            "max-h-[min(32rem,70vh)] overflow-y-auto",
            inline
              ? "mt-3 max-h-[min(28rem,60vh)]"
              : "bg-popover text-popover-foreground absolute inset-x-0 top-full z-30 mt-2 rounded-xl border p-2 shadow-lg",
          )}
        >
          {groups.length === 0 ? (
            <p className="text-muted-foreground px-3 py-2 text-sm">{t("home.search.none", { query: query.trim() })}</p>
          ) : (
            groups.map((group) => (
              <div key={group.kind} role="group" aria-label={t(`home.search.groups.${group.kind}`)} className="grid">
                <p className="text-muted-foreground px-3 pt-2 pb-1 text-xs font-semibold" aria-hidden>
                  {t(`home.search.groups.${group.kind}`)}
                </p>
                {group.results.map((result) => (
                  <ResultRow
                    key={result.key}
                    id={`${listId}-${result.key}`}
                    result={result}
                    active={result === current}
                    onHover={() => setActive(results.indexOf(result))}
                    onPick={onPick}
                  />
                ))}
              </div>
            ))
          )}
        </div>
      )}
    </div>
  );
}

function ResultRow({
  id,
  result,
  active,
  onHover,
  onPick,
}: {
  id: string;
  result: SearchResult;
  active: boolean;
  onHover: () => void;
  onPick?: () => void;
}) {
  const { t } = useTranslation();
  const [name, match, details, icon] = (() => {
    switch (result.kind) {
      case "stack":
        return [result.stack.name, result.match, `${result.stack.branch} · ${result.stack.composePath}`, <HealthDot health={result.health} />];
      case "unmanaged":
        return [result.name, result.match, t("home.search.unmanaged"), <LayersIcon className="text-muted-foreground size-4" />];
      case "container":
        return [
          result.container.name,
          result.match,
          [result.container.stackName, result.container.statusText, result.match ? undefined : t("home.search.image", { image: result.container.image })]
            .filter(Boolean)
            .join(" · "),
          <HealthDot health={result.health} />,
        ];
      case "environment":
        return [result.environment.name, result.match, `/env/${result.environment.slug}`, <ServerIcon className="text-muted-foreground size-4" />];
      case "page":
        return [result.label, result.match, undefined, <FileSearchIcon className="text-muted-foreground size-4" />];
    }
  })();

  return (
    <Link
      {...resultLink(result)}
      id={id}
      role="option"
      aria-selected={active}
      tabIndex={-1}
      onMouseMove={onHover}
      onClick={onPick}
      className={cn("flex items-center gap-3 rounded-lg px-3 py-2 text-sm", active && "bg-accent text-accent-foreground")}
    >
      <span className="flex size-4 shrink-0 items-center justify-center" aria-hidden>
        {icon}
      </span>
      <span className="truncate font-medium">
        <Highlighted text={name} match={match} />
      </span>
      {details && <span className="text-muted-foreground min-w-0 truncate text-xs">{details}</span>}
      {result.kind !== "environment" && result.kind !== "page" && (
        <span className="text-muted-foreground ml-auto shrink-0 rounded border px-1.5 text-xs">{result.environment.name}</span>
      )}
    </Link>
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

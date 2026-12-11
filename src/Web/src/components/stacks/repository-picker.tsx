import { type KeyboardEvent, useEffect, useId, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { RemoveScroll } from "react-remove-scroll";
import { cn } from "@/lib/utils";
import { CheckIcon, ChevronDownIcon } from "@/components/icons";
import { Popover, PopoverAnchor, PopoverContent } from "@/components/ui/popover";
import { type Repository, repositoryGroups, repositorySource, repositoryStackCount } from "@/features/stacks/model";

/**
 * The repository field of a stack's source: a combobox (focus stays in the field) that filters by name or address as
 * you type, with repositories no stack uses yet first. Rows show the name and a short address; names need not be
 * unique (ADR-0006), the address tells them apart.
 */
export function RepositoryPicker({
  id,
  value,
  onChange,
  repositories,
  placeholder,
  invalid,
  describedBy,
  className,
}: {
  id: string;
  value: string;
  onChange: (repository: Repository) => void;
  repositories: readonly Repository[] | undefined;
  placeholder: string;
  invalid?: boolean;
  describedBy?: string;
  className?: string;
}) {
  const { t } = useTranslation();
  const listId = useId();
  const input = useRef<HTMLInputElement>(null);
  const [open, setOpen] = useState(false);
  // What's typed; null while the field shows the chosen repository.
  const [query, setQuery] = useState<string | null>(null);
  const [active, setActive] = useState(0);

  const selected = repositories?.find((repository) => repository.id === value);
  const groups = repositoryGroups(repositories ?? [], query ?? "");
  const options = groups.flatMap((group) => group.options);
  const current = options[Math.min(active, options.length - 1)];
  const optionId = (repository: Repository) => `${listId}-${repository.id}`;

  const activeId = open && current ? optionId(current.repository) : undefined;
  useEffect(() => {
    if (activeId) {
      document.getElementById(activeId)?.scrollIntoView({ block: "nearest" });
    }
  }, [activeId]);

  const show = () => {
    if (open) {
      return;
    }
    // Opening starts on the chosen repository.
    const at = options.findIndex((option) => option.repository.id === value);
    setActive(Math.max(at, 0));
    setOpen(true);
  };

  const close = () => {
    setOpen(false);
    setQuery(null);
  };

  const pick = (repository: Repository) => {
    onChange(repository);
    close();
  };

  const onKeyDown = (event: KeyboardEvent<HTMLInputElement>) => {
    if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      if (!open) {
        show();
        return;
      }
      if (options.length > 0) {
        const step = event.key === "ArrowDown" ? 1 : -1;
        setActive((i) => (Math.min(i, options.length - 1) + step + options.length) % options.length);
      }
    } else if (event.key === "Enter" && open) {
      // The form isn't submitted while choosing.
      event.preventDefault();
      if (current) {
        pick(current.repository);
      }
    } else if (event.key === "Escape" && open) {
      // Esc closes the list, not the dialog around it.
      event.preventDefault();
      event.stopPropagation();
      close();
    } else if (event.key === "Tab" && open) {
      close();
    }
  };

  return (
    <Popover open={open} onOpenChange={(next) => (next ? show() : close())}>
      <PopoverAnchor asChild>
        <div
          className={cn(
            "border-input focus-within:border-ring focus-within:ring-ring/50 dark:bg-input/30 relative flex h-8 w-full min-w-0 items-center gap-2 rounded-lg border bg-transparent pr-2 pl-2.5 transition-colors focus-within:ring-3",
            invalid && "border-destructive ring-destructive/20 dark:border-destructive/50 dark:ring-destructive/40 ring-3",
            className,
          )}
          onClick={() => input.current?.focus()}
        >
          <input
            ref={input}
            id={id}
            role="combobox"
            aria-expanded={open}
            aria-controls={listId}
            aria-autocomplete="list"
            aria-activedescendant={activeId}
            aria-invalid={invalid ? true : undefined}
            aria-describedby={describedBy}
            autoComplete="off"
            spellCheck={false}
            placeholder={open ? t("stacks.form.searchRepositories") : placeholder}
            className="placeholder:text-muted-foreground min-w-0 flex-1 bg-transparent text-base outline-none md:text-sm"
            value={query ?? (open ? "" : (selected?.name ?? ""))}
            onFocus={show}
            onClick={show}
            onBlur={close}
            onChange={(event) => {
              setQuery(event.target.value);
              setActive(0);
              setOpen(true);
            }}
            onKeyDown={onKeyDown}
          />
          {selected && !open && (
            <span className="text-muted-foreground min-w-0 shrink truncate text-xs">{repositorySource(selected.url)}</span>
          )}
          <ChevronDownIcon className="text-muted-foreground pointer-events-none size-4 shrink-0" aria-hidden />
        </div>
      </PopoverAnchor>
      <PopoverContent
        className="w-(--radix-popover-trigger-width) p-1"
        // Focus stays in the field.
        onOpenAutoFocus={(event) => event.preventDefault()}
        onCloseAutoFocus={(event) => event.preventDefault()}
        onInteractOutside={(event) => {
          if (event.target instanceof Node && input.current?.parentElement?.contains(event.target)) {
            event.preventDefault();
          }
        }}
      >
        {/* The list sits in a portal outside the dialog, whose scroll lock would swallow its wheel and touch scrolling: a
            lock of its own (as in Radix Select) takes over while the list is open. */}
        <RemoveScroll removeScrollBar={false} allowPinchZoom>
          <div
            id={listId}
            role="listbox"
            aria-label={t("stacks.form.repository")}
            className="max-h-[min(20rem,var(--radix-popover-content-available-height))] overflow-y-auto"
          >
            {options.length === 0 ? (
              <p className="text-muted-foreground px-2 py-1.5 text-sm">
                {repositories === undefined
                  ? t("stacks.form.loadingRepositories")
                  : (query ?? "").trim() === ""
                    ? t("stacks.form.noRepositories")
                    : t("stacks.form.noRepositoryMatches", { query: (query ?? "").trim() })}
              </p>
            ) : (
              groups.map((group) => (
                <div key={group.kind} role="group" aria-label={group.kind === "all" ? undefined : t(`stacks.form.repositoryGroups.${group.kind}`)}>
                  {group.kind !== "all" && groups.length > 1 && (
                    <p className="text-muted-foreground px-2 pt-2 pb-1 text-xs font-semibold" aria-hidden>
                      {t(`stacks.form.repositoryGroups.${group.kind}`)}
                    </p>
                  )}
                  {group.options.map((option) => {
                    const repository = option.repository;
                    const count = repositoryStackCount(repository);
                    return (
                      <div
                        key={repository.id}
                        id={optionId(repository)}
                        role="option"
                        aria-selected={option === current}
                        className={cn(
                          "flex cursor-default items-center gap-2 rounded-md px-2 py-1.5 text-sm",
                          option === current && "bg-accent text-accent-foreground",
                        )}
                        // The field keeps focus.
                        onMouseDown={(event) => event.preventDefault()}
                        onMouseMove={() => setActive(options.indexOf(option))}
                        onClick={() => pick(repository)}
                      >
                        <span className="grid min-w-0 flex-1">
                          <span className="truncate font-medium">
                            <Underlined text={repository.name} match={option.match} />
                          </span>
                          <span className="text-muted-foreground truncate text-xs">{option.source}</span>
                        </span>
                        {count !== undefined && count > 1 && (
                          <span className="text-muted-foreground shrink-0 text-xs">{t("stacks.form.repositoryStacks", { count })}</span>
                        )}
                        <CheckIcon className={cn("size-4 shrink-0", repository.id !== value && "invisible")} aria-hidden />
                      </div>
                    );
                  })}
                </div>
              ))
            )}
          </div>
        </RemoveScroll>
      </PopoverContent>
    </Popover>
  );
}

function Underlined({ text, match }: { text: string; match: [number, number] | undefined }) {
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

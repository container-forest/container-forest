import { type LinkProps, useMatchRoute } from "@tanstack/react-router";
import { type ReactNode, createContext, useContext, useEffect, useId, useMemo } from "react";
import { composeTitle, setTitleEntry, type TitleMark } from "@/features/navigation/document-title";

interface Scope {
  /** The parts of the enclosing routes, most specific first. */
  parts: readonly string[];
  mark: TitleMark | undefined;
  depth: number;
}

const ScopeContext = createContext<Scope>({ parts: [], mark: undefined, depth: 0 });

/**
 * The browser tab's title for this part of the page: `parts` (most specific first) go before those of the enclosing
 * `DocumentTitle`s, and `forest` ends it (`Logs · overseer-bot-1 · R2 · forest`). The deepest one rendered sets the
 * title, so a layout's title stands for its pages that set none. A missing part (data still loading) is left out.
 * `mark` goes in front of the whole title (`⟳` while a deployment runs); a deeper mark replaces the layout's.
 * `fallback` gives way to a title of the page beside it: the open tab's name, which the tab's own page may replace.
 */
export function DocumentTitle({
  parts = [],
  mark,
  fallback = false,
  children,
}: {
  parts?: readonly (string | null | undefined | false)[];
  mark?: TitleMark | null;
  fallback?: boolean;
  children?: ReactNode;
}) {
  const parent = useContext(ScopeContext);
  const id = useId();
  const own = parts.filter((p): p is string => typeof p === "string" && p !== "");
  const key = own.join("\n");
  const scope = useMemo<Scope>(
    () => ({ parts: [...(key === "" ? [] : key.split("\n")), ...parent.parts], mark: mark ?? parent.mark, depth: parent.depth + 1 }),
    [key, mark, parent],
  );
  const title = composeTitle(scope.parts, scope.mark);
  const depth = fallback ? scope.depth - 0.5 : scope.depth;

  useEffect(() => setTitleEntry(id, depth, title), [id, depth, title]);

  return children === undefined ? null : <ScopeContext.Provider value={scope}>{children}</ScopeContext.Provider>;
}

/**
 * The title part of the open tab or settings section: its label, or nothing for the page's own tab (Overview, which
 * matches exactly). Rendered by `RouteTabs` and `SettingsLayout`, so a page with tabs needs no title of its own.
 */
export function ActiveTabTitle({ tabs }: { tabs: readonly { label: ReactNode; link: LinkProps; exact?: boolean }[] }) {
  const matchRoute = useMatchRoute();
  const active = tabs.find((tab) => matchRoute({ ...tab.link, fuzzy: !tab.exact, includeSearch: false } as Parameters<typeof matchRoute>[0]) !== false);
  return active === undefined ? null : <DocumentTitle parts={[!active.exact && typeof active.label === "string" && active.label]} fallback />;
}

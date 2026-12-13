import { Link, type LinkProps } from "@tanstack/react-router";
import type { ReactNode } from "react";
import { ActiveTabTitle } from "@/components/layout/document-title";
import { cn } from "@/lib/utils";

export interface RouteTab {
  key: string;
  label: ReactNode;
  link: LinkProps;
  /** Exact match only, for a tab whose path is a prefix of the others' (Overview at the page's own path). */
  exact?: boolean;
  /** A small pill after the label: a count, or a word such as "paused" (`tone: "warn"`). */
  count?: ReactNode;
  tone?: "warn";
}

/**
 * Tabs of a detail page as links to its child routes: each tab is a URL, so a reload, a new tab or a shared link opens
 * it. Wraps to a second line on narrow screens rather than scrolling sideways.
 */
export function RouteTabs({ label, tabs }: { label: string; tabs: RouteTab[] }) {
  return (
    <nav aria-label={label} className="border-border -mx-1 border-b">
      <ActiveTabTitle tabs={tabs} />
      <div className="flex flex-wrap gap-x-1 px-1">
        {tabs.map((tab) => (
          <Link
            key={tab.key}
            {...tab.link}
            activeOptions={{ exact: tab.exact ?? false, includeSearch: false }}
            className={cn(
              "-mb-px flex items-center gap-1.5 border-b-2 border-transparent px-3 pt-1.5 pb-2 text-sm font-semibold whitespace-nowrap transition-colors",
              "text-muted-foreground hover:text-foreground focus-visible:ring-ring rounded-t-md outline-none focus-visible:ring-2",
              "data-[status=active]:border-primary data-[status=active]:text-foreground",
            )}
          >
            {tab.label}
            {tab.count !== undefined && tab.count !== null && (
              <span
                className={cn(
                  "rounded-full px-1.5 text-[11px] leading-4 font-semibold tabular-nums",
                  tab.tone === "warn" ? "bg-warn/20 text-warn" : "bg-border text-muted-foreground",
                )}
              >
                {tab.count}
              </span>
            )}
          </Link>
        ))}
      </div>
    </nav>
  );
}

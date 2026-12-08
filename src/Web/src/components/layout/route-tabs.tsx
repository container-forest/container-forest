import { Link, type LinkProps } from "@tanstack/react-router";
import type { ReactNode } from "react";
import { cn } from "@/lib/utils";

export interface RouteTab {
  key: string;
  label: ReactNode;
  link: LinkProps;
  /** Exact match only, for a tab whose path is a prefix of the others' (Overview at the page's own path). */
  exact?: boolean;
}

/**
 * Tabs of a detail page as links to its child routes: each tab is a URL, so a reload, a new tab or a shared link opens
 * it. Scrolls sideways on narrow screens rather than wrapping.
 */
export function RouteTabs({ label, tabs }: { label: string; tabs: RouteTab[] }) {
  return (
    <nav aria-label={label} className="border-border -mx-1 overflow-x-auto border-b">
      <div className="flex min-w-max gap-1 px-1">
        {tabs.map((tab) => (
          <Link
            key={tab.key}
            {...tab.link}
            activeOptions={{ exact: tab.exact ?? false, includeSearch: false }}
            className={cn(
              "-mb-px flex items-center gap-1.5 border-b-2 border-transparent px-3 pt-1 pb-2.5 text-sm font-medium whitespace-nowrap transition-colors",
              "text-muted-foreground hover:text-foreground focus-visible:ring-ring rounded-t-md outline-none focus-visible:ring-2",
              "data-[status=active]:border-primary data-[status=active]:text-foreground",
            )}
          >
            {tab.label}
          </Link>
        ))}
      </div>
    </nav>
  );
}

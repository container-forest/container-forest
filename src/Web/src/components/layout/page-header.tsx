import type { ReactNode } from "react";
import { cn } from "@/lib/utils";

/**
 * The top of a detail page: breadcrumbs (or a back link), title with its badges, one line of facts, and the page's main actions on the
 * right (under the title on narrow screens, or in a bar at the bottom with `stickyActions`). Shared by the stack, container, environment and other detail pages.
 */
export function PageHeader({
  back,
  title,
  badges,
  meta,
  actions,
  stickyActions,
}: {
  back?: ReactNode;
  title: ReactNode;
  badges?: ReactNode;
  meta?: ReactNode;
  actions?: ReactNode;
  /** On phones the actions stay in a bar at the bottom of the screen; the page leaves room for it (`max-md:pb-20`). */
  stickyActions?: boolean;
}) {
  return (
    <div className="grid gap-3">
      {back}
      <div className="flex flex-wrap items-start justify-between gap-x-6 gap-y-3">
        <div className="grid min-w-0 gap-1">
          <div className="flex flex-wrap items-center gap-x-3 gap-y-1.5">
            <h1 className="font-heading text-[26px] leading-tight font-bold tracking-tight break-all">{title}</h1>
            {badges}
          </div>
          {meta && <div className="text-muted-foreground flex flex-wrap items-center gap-x-3.5 gap-y-1 text-[13px] [&>span]:inline-flex [&>span]:items-center [&>span]:gap-1.5">{meta}</div>}
        </div>
        {actions && (
          <div
            className={cn(
              "flex flex-wrap items-center gap-2",
              stickyActions &&
                "max-md:bg-background/95 max-md:fixed max-md:inset-x-0 max-md:bottom-0 max-md:z-30 max-md:flex-nowrap max-md:border-t max-md:px-4 max-md:py-3 max-md:backdrop-blur max-md:[&>*:first-child]:flex-1",
            )}
          >
            {actions}
          </div>
        )}
      </div>
    </div>
  );
}

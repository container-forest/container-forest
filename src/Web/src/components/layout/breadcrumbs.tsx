import { Link, type LinkProps } from "@tanstack/react-router";
import { Fragment } from "react";
import { useTranslation } from "react-i18next";
import { ArrowLeftIcon, ChevronRightIcon } from "@/components/icons";
import type { Back } from "@/components/navigation/back-link";

export interface Crumb {
  label: string;
  /** Where the crumb leads; the last crumb (the open page) has none. */
  link?: LinkProps;
}

/**
 * The path to a detail page (`L1 › Stacks › ananasik`) above its title. When the page was opened from somewhere off that
 * path (the audit log, another stack), `back` leads there, at the right end of the row.
 */
export function Breadcrumbs({ items, back }: { items: readonly Crumb[]; back?: Back }) {
  const { t } = useTranslation();

  return (
    <div className="flex min-w-0 flex-wrap items-center justify-between gap-x-4 gap-y-1 text-[13px]">
      <nav aria-label={t("navigation.breadcrumbs")} className="min-w-0">
        <ol className="text-muted-foreground flex min-w-0 flex-wrap items-center gap-x-2 gap-y-1">
          {items.map((item, i) => (
            <Fragment key={i}>
              {i > 0 && <ChevronRightIcon aria-hidden className="size-4 shrink-0 opacity-70" />}
              <li className="min-w-0 truncate">
                {item.link ? (
                  <Link {...item.link} className="hover:text-foreground">
                    {item.label}
                  </Link>
                ) : (
                  <span aria-current="page" className="text-foreground">
                    {item.label}
                  </span>
                )}
              </li>
            </Fragment>
          ))}
        </ol>
      </nav>
      {back && (
        <Link {...back.link} className="text-muted-foreground hover:text-foreground flex items-center gap-1">
          <ArrowLeftIcon className="size-4" />
          {back.label}
        </Link>
      )}
    </div>
  );
}

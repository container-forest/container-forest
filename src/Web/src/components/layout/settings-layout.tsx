import { Link, type LinkProps } from "@tanstack/react-router";
import { Fragment, type ComponentType, type ReactNode, type SVGProps } from "react";
import { ActiveTabTitle, DocumentTitle } from "@/components/layout/document-title";
import { cn } from "@/lib/utils";

export interface SettingsSection {
  key: string;
  label: string;
  icon: ComponentType<SVGProps<SVGSVGElement>>;
  link: LinkProps;
  /** A count or a word at the right of the menu item ("2", "linked"). */
  hint?: ReactNode;
  /** Items with a group come after the others, under its name (links that lead elsewhere). */
  group?: string;
}

/**
 * A settings page: a menu of sections on the left (a row of links on narrow screens) and the open section beside it.
 * Each section is a child route, so it has its own URL.
 */
export function SettingsLayout({
  title,
  meta,
  label,
  sections,
  children,
}: {
  title: string;
  /** One line under the title: a description or facts. */
  meta?: ReactNode;
  label: string;
  sections: SettingsSection[];
  children: ReactNode;
}) {
  const groups = [...new Set(sections.map((s) => s.group))];
  return (
    <div className="@container mx-auto grid w-full max-w-5xl gap-6">
      <div className="grid gap-1">
        <h1 className="font-heading text-[26px] font-bold tracking-tight">{title}</h1>
        {meta && <div className="text-muted-foreground flex flex-wrap gap-x-3.5 text-[13px]">{meta}</div>}
      </div>
      <div className="grid gap-6 @3xl:grid-cols-[12.5rem_minmax(0,1fr)]">
        <nav aria-label={label} className="-mx-1 @3xl:mx-0">
          <ul className="flex flex-wrap gap-1 px-1 @3xl:sticky @3xl:top-6 @3xl:flex-nowrap @3xl:flex-col @3xl:gap-0.5 @3xl:px-0">
            {groups.map((group) => (
              <Fragment key={group ?? ""}>
                {group && (
                  <li className="text-muted-foreground hidden px-3 pt-4 pb-1 text-xs font-bold @3xl:block" aria-hidden>
                    {group}
                  </li>
                )}
                {sections
                  .filter((s) => s.group === group)
                  .map((section) => (
                    <li key={section.key}>
                      <Link
                        {...section.link}
                        className={cn(
                          "text-muted-foreground hover:bg-muted hover:text-foreground flex items-center gap-2.5 rounded-lg px-3 py-2 text-sm font-medium whitespace-nowrap transition-colors [&>svg]:size-[18px]",
                          "data-[status=active]:bg-muted data-[status=active]:text-foreground data-[status=active]:[&>svg]:text-primary",
                        )}
                      >
                        <section.icon aria-hidden />
                        {section.label}
                        {section.hint !== undefined && <span className="text-muted-foreground ml-auto pl-2 text-xs">{section.hint}</span>}
                      </Link>
                    </li>
                  ))}
              </Fragment>
            ))}
          </ul>
        </nav>
        <DocumentTitle parts={[title]}>
          <ActiveTabTitle
            tabs={sections
              .filter((s) => s.group === undefined)
              .map((s) => ({ label: s.label, link: s.link, exact: (s.link.activeOptions as { exact?: boolean } | undefined)?.exact }))}
          />
          <div className="grid min-w-0 content-start gap-[22px]">{children}</div>
        </DocumentTitle>
      </div>
    </div>
  );
}

/** The heading of the open section, inside a settings page. */
export function SectionIntro({ title, description }: { title: string; description?: string }) {
  return (
    <div>
      <h2 className="font-heading text-xl font-semibold">{title}</h2>
      {description && <p className="text-muted-foreground mt-1 text-sm">{description}</p>}
    </div>
  );
}

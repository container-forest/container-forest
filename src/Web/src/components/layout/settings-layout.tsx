import { Link, type LinkProps } from "@tanstack/react-router";
import type { ComponentType, ReactNode, SVGProps } from "react";
import { cn } from "@/lib/utils";

export interface SettingsSection {
  key: string;
  label: string;
  icon: ComponentType<SVGProps<SVGSVGElement>>;
  link: LinkProps;
}

/**
 * A settings page: a menu of sections on the left (a row of links on narrow screens) and the open section beside it.
 * Each section is a child route, so it has its own URL.
 */
export function SettingsLayout({
  title,
  description,
  label,
  sections,
  children,
}: {
  title: string;
  description: string;
  label: string;
  sections: SettingsSection[];
  children: ReactNode;
}) {
  return (
    <div className="mx-auto grid w-full max-w-5xl gap-6">
      <div>
        <h1 className="font-heading text-2xl font-semibold">{title}</h1>
        <p className="text-muted-foreground mt-1">{description}</p>
      </div>
      <div className="grid gap-6 md:grid-cols-[13rem_1fr]">
        <nav aria-label={label} className="-mx-1 overflow-x-auto md:mx-0 md:overflow-visible">
          <ul className="flex min-w-max gap-1 px-1 md:sticky md:top-6 md:min-w-0 md:flex-col md:px-0">
            {sections.map((section) => (
              <li key={section.key}>
                <Link
                  {...section.link}
                  className={cn(
                    "text-muted-foreground hover:bg-muted hover:text-foreground flex items-center gap-2.5 rounded-lg px-3 py-2 text-sm font-medium whitespace-nowrap transition-colors [&>svg]:size-5",
                    "data-[status=active]:bg-muted data-[status=active]:text-foreground",
                  )}
                >
                  <section.icon aria-hidden />
                  {section.label}
                </Link>
              </li>
            ))}
          </ul>
        </nav>
        <div className="min-w-0">{children}</div>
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

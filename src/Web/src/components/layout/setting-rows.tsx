import type { ReactNode } from "react";
import { useId } from "react";

/** Settings under a short heading, as rows in one bordered box. */
export function SettingsGroup({ title, description, children }: { title: string; description?: string; children: ReactNode }) {
  const id = useId();
  return (
    <section aria-labelledby={id} className="grid gap-2">
      <h2 id={id} className="text-muted-foreground ml-0.5 text-[13px] font-bold">
        {title}
      </h2>
      {description && <p className="text-muted-foreground -mt-1 max-w-3xl text-sm">{description}</p>}
      <div className="bg-card divide-y rounded-[14px] border">{children}</div>
    </section>
  );
}

/**
 * One setting: its name and a line about it on the left, its switch or button on the right. `htmlFor` makes the name
 * the switch's label; `children` (a token shown once, an error) go under the text, across the row.
 */
export function SettingRow({
  title,
  description,
  control,
  htmlFor,
  children,
}: {
  title: ReactNode;
  description?: ReactNode;
  control?: ReactNode;
  htmlFor?: string;
  children?: ReactNode;
}) {
  return (
    <div className="flex flex-col gap-2.5 px-4 py-3.5">
      <div className="flex items-center justify-between gap-x-4 gap-y-3 max-sm:flex-wrap">
        <div className="grid min-w-0 gap-0.5">
          {htmlFor ? (
            <label htmlFor={htmlFor} className="text-sm font-bold">
              {title}
            </label>
          ) : (
            <p className="text-sm font-bold">{title}</p>
          )}
          {description && <p className="text-muted-foreground text-[12.5px] leading-snug [overflow-wrap:anywhere]">{description}</p>}
        </div>
        {control && <div className="flex max-w-full shrink-0 flex-wrap items-center gap-2">{control}</div>}
      </div>
      {children}
    </div>
  );
}

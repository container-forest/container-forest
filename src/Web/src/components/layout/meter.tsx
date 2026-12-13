import { cn } from "@/lib/utils";

/** A value over a thin bar filled to `ratio` (0–1); amber from `warnAt` on. */
export function Meter({
  text,
  ratio,
  warnAt,
  className,
  inline = false,
}: {
  text: string;
  ratio: number;
  warnAt?: number;
  className?: string;
  /**
   * In a table row: the value left of a wider bar once the table is wide enough (a container query on the table),
   * above a short bar while it is narrow.
   */
  inline?: boolean;
}) {
  const warn = warnAt !== undefined && ratio >= warnAt;
  return (
    <span className={cn(inline ? "grid w-16 gap-1 @4xl:w-auto @4xl:grid-cols-[3.25rem_5rem] @4xl:items-center @4xl:gap-2.5" : "grid w-20 gap-1", className)}>
      <span className={cn("text-xs tabular-nums", warn && "font-semibold text-warn")}>{text}</span>
      <span className="bg-muted h-1 overflow-hidden rounded-full" aria-hidden>
        <span
          className={cn("block h-full rounded-full", warn ? "bg-warn" : "bg-primary")}
          style={{ width: `${Math.min(100, Math.max(2, ratio * 100))}%` }}
        />
      </span>
    </span>
  );
}

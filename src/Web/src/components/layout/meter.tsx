import { cn } from "@/lib/utils";

/** A value over a thin bar filled to `ratio` (0–1); amber from `warnAt` on. */
export function Meter({ text, ratio, warnAt, className }: { text: string; ratio: number; warnAt?: number; className?: string }) {
  const warn = warnAt !== undefined && ratio >= warnAt;
  return (
    <span className={cn("grid w-20 gap-1", className)}>
      <span className={cn("text-xs tabular-nums", warn && "font-semibold text-amber-700 dark:text-amber-300")}>{text}</span>
      <span className="bg-muted h-1 overflow-hidden rounded-full" aria-hidden>
        <span
          className={cn("block h-full rounded-full", warn ? "bg-amber-500" : "bg-primary")}
          style={{ width: `${Math.min(100, Math.max(2, ratio * 100))}%` }}
        />
      </span>
    </span>
  );
}

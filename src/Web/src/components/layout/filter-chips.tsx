import { cn } from "@/lib/utils";

export interface FilterChip {
  key: string;
  label: string;
  count?: number;
  /** A dot before the label for chips about problems. */
  tone?: "bad" | "warn" | "ok" | "idle";
}

/**
 * One choice out of a few, as pills with counts over a list (all, needs attention, held, …). Buttons with
 * `aria-pressed` in a labelled group: each is a toggle the keyboard reaches with Tab.
 */
export function FilterChips({
  label,
  chips,
  value,
  onChange,
}: {
  label: string;
  chips: readonly FilterChip[];
  value: string;
  onChange: (key: string) => void;
}) {
  return (
    <div role="group" aria-label={label} className="flex flex-wrap gap-2">
      {chips.map((chip) => {
        const active = chip.key === value;
        return (
          <button
            key={chip.key}
            type="button"
            aria-pressed={active}
            onClick={() => onChange(chip.key)}
            className={cn(
              "focus-visible:ring-ring/50 inline-flex h-[30px] items-center gap-1.5 rounded-full border px-3 text-[13px] font-semibold transition-colors outline-none focus-visible:ring-3",
              active ? "border-primary/55 bg-primary/[0.18] text-foreground" : "text-muted-foreground hover:text-foreground hover:bg-muted",
            )}
          >
            {chip.tone && (
              <span aria-hidden className={cn("size-[7px] rounded-full", chip.tone === "bad" ? "bg-bad" : chip.tone === "warn" ? "bg-warn" : chip.tone === "ok" ? "bg-ok" : "bg-muted-foreground")} />
            )}
            {chip.label}
            {chip.count !== undefined && <span className="text-foreground font-bold tabular-nums">{chip.count}</span>}
          </button>
        );
      })}
    </div>
  );
}

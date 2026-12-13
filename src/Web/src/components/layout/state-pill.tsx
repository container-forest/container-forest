import type { ReactNode } from "react";
import { cn } from "@/lib/utils";

export type PillTone = "ok" | "warn" | "bad" | "idle" | "primary";

const tones: Record<PillTone, string> = {
  ok: "bg-ok/15 text-ok",
  warn: "bg-warn/15 text-warn",
  bad: "bg-bad/15 text-bad",
  idle: "bg-border text-muted-foreground",
  primary: "bg-primary/15 text-primary",
};

/** A soft coloured pill: a state (healthy, failed, held), an endorsement or a count. `dot` puts a dot before the text. */
export function StatePill({ tone, dot, className, children, title }: { tone: PillTone; dot?: boolean; className?: string; children: ReactNode; title?: string }) {
  return (
    <span
      title={title}
      className={cn("inline-flex w-fit items-center gap-1.5 rounded-full px-2.5 py-0.5 text-xs font-bold whitespace-nowrap", tones[tone], className)}
    >
      {dot && <span aria-hidden className="size-1.5 rounded-full bg-current" />}
      {children}
    </span>
  );
}

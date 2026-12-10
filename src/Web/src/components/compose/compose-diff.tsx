import { Link, useParams } from "@tanstack/react-router";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { FileKindPill } from "@/components/compose/compose-files";
import { ChevronDownIcon, ChevronRightIcon } from "@/components/icons";
import { type PillTone, StatePill } from "@/components/layout/state-pill";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { type StackChanges, type StackChangeEffect, type StackFileChange, diffHunks, diffStat } from "@/features/compose/model";
import { cn } from "@/lib/utils";

// What a change to the stack's files does: the Changes view and the editor's review show it alike.

const effectTones: Record<StackChangeEffect["kind"], PillTone> = {
  Create: "ok",
  Remove: "bad",
  Recreate: "warn",
  Restart: "primary",
};

/** What compose would do to each service, and the new volumes; an estimate from the files as written. */
export function EffectsCard({ changes }: { changes: Pick<StackChanges, "effects" | "newVolumes" | "effectsPartial"> }) {
  const { t } = useTranslation();
  return (
    <Card className="min-w-0">
      <CardHeader>
        <CardTitle>{t("compose.changes.effects")}</CardTitle>
      </CardHeader>
      <CardContent className="grid gap-2 text-sm">
        {changes.effects.length === 0 && changes.newVolumes.length === 0 && (
          <p className="text-muted-foreground">{t("compose.changes.noEffects")}</p>
        )}
        <ul className="grid gap-2">
          {changes.effects.map((effect) => (
            <li key={`${effect.service}:${effect.kind}`} className="flex min-w-0 flex-wrap items-center gap-2">
              <StatePill tone={effectTones[effect.kind]}>{t(`compose.effect.${effect.kind}`)}</StatePill>
              <code className="font-mono font-semibold wrap-anywhere">{effect.service}</code>
              <span className="text-muted-foreground min-w-0">
                {t(`compose.reason.${effect.reason as EffectReason}`, { file: effect.file ?? "" })}
              </span>
            </li>
          ))}
          {changes.newVolumes.map((volume) => (
            <li key={volume} className="flex min-w-0 flex-wrap items-center gap-2">
              <StatePill tone="ok">{t("compose.effect.Create")}</StatePill>
              <code className="font-mono font-semibold wrap-anywhere">{volume}</code>
              <span className="text-muted-foreground">{t("compose.reason.volume")}</span>
            </li>
          ))}
        </ul>
        <p className="text-muted-foreground text-xs">
          {t(changes.effectsPartial ? "compose.changes.effectsPartial" : "compose.changes.effectsHint")}
        </p>
      </CardContent>
    </Card>
  );
}

type EffectReason = "added" | "removed" | "image" | "definition" | "file" | "restartOnFileChange";

const changeTones: Record<StackFileChange["change"], PillTone> = {
  Added: "ok",
  Removed: "bad",
  Modified: "primary",
};

/** One changed file: the diff with three lines of context, folded by default when it is long. */
export function FileDiff({ file }: { file: StackFileChange }) {
  const { t } = useTranslation();
  const params = useParams({ from: "/_authed/env/$env/stacks/$stack" });
  const hasText = file.before != null || file.after != null;
  const hunks = hasText ? diffHunks(file.before ?? "", file.after ?? "") : [];
  const stat = diffStat(hunks);
  const [open, setOpen] = useState(stat.added + stat.removed <= 200);

  return (
    <section aria-label={file.path} className="bg-card min-w-0 overflow-hidden rounded-[14px] border">
      <button
        type="button"
        aria-expanded={open}
        onClick={() => setOpen(!open)}
        className="hover:bg-muted/50 flex w-full min-w-0 flex-wrap items-center gap-2 px-3 py-2 text-left"
      >
        {open ? <ChevronDownIcon className="size-4 shrink-0" /> : <ChevronRightIcon className="size-4 shrink-0" />}
        <code className="min-w-0 font-mono text-sm font-semibold wrap-anywhere">{file.path}</code>
        <StatePill tone={changeTones[file.change]}>{t(`compose.change.${file.change}`)}</StatePill>
        {file.kind !== "Text" && <FileKindPill kind={file.kind} />}
        {hasText && (
          <span className="text-xs font-semibold tabular-nums">
            <span className="text-ok">+{stat.added}</span> <span className="text-bad">−{stat.removed}</span>
          </span>
        )}
      </button>
      {open && (
        <div className="border-t">
          {!hasText && (
            <p className="text-muted-foreground p-3 text-sm">
              {file.kind === "Encrypted" ? (
                <>
                  {t("compose.changes.encrypted")}{" "}
                  <Link to="/env/$env/stacks/$stack/secrets" params={params} className="text-primary font-semibold">
                    {t("compose.changes.toSecrets")}
                  </Link>
                </>
              ) : (
                t(`compose.changes.noText.${file.kind === "Unencrypted" ? "Unencrypted" : "Binary"}`)
              )}
            </p>
          )}
          {hunks.map((hunk, index) => (
            <div key={index} className={cn("font-mono text-[12.5px] leading-5", index > 0 && "border-t border-dashed")}>
              {hunk.lines.map((line, at) => (
                <div
                  key={at}
                  className={cn(
                    "grid grid-cols-[2.75rem_2.75rem_1rem_minmax(0,1fr)]",
                    line.kind === "added" && "bg-ok/12",
                    line.kind === "removed" && "bg-bad/12",
                  )}
                >
                  <span className="text-muted-foreground/70 pr-2 text-right tabular-nums select-none">{line.before ?? ""}</span>
                  <span className="text-muted-foreground/70 pr-2 text-right tabular-nums select-none">{line.after ?? ""}</span>
                  <span className="text-muted-foreground select-none">{line.kind === "added" ? "+" : line.kind === "removed" ? "−" : ""}</span>
                  <span className="pr-3 whitespace-pre-wrap break-all">{line.text || " "}</span>
                </div>
              ))}
            </div>
          ))}
        </div>
      )}
    </section>
  );
}

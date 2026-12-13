import type { ReactNode } from "react";
import { Link } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { HealthDot, healthColor } from "@/components/home/home-cards";
import { ChartIcon, ChevronRightIcon, ScrollTextIcon, TerminalIcon } from "@/components/icons";
import { Button } from "@/components/ui/button";
import { TableCell, TableRow } from "@/components/ui/table";
import type { Container } from "@/features/containers/model";
import { containerHealth } from "@/features/home/model";
import { containerLogsLink, containerMetricsLink, containerTerminalLink } from "@/features/navigation/paths";
import { expectedStackContainers } from "@/features/stacks/model";
import { cn } from "@/lib/utils";

/** A bar per container, coloured by its health, and "running of total"; a dash without containers or while unknown. */
export function ContainerBars({ containers }: { containers: readonly Container[] | undefined }) {
  const { t } = useTranslation();
  const expected = containers && expectedStackContainers(containers);
  if (expected === undefined || expected.length === 0) {
    return <span className="text-muted-foreground">—</span>;
  }

  const running = expected.filter((c) => c.state === "Running").length;
  return (
    // The bars and the count wrap in a narrow column, so a stack with many containers doesn't widen the table.
    <span className="inline-flex flex-wrap items-center gap-x-2 gap-y-1">
      <span className="flex flex-wrap gap-0.5" aria-hidden>
        {expected.slice(0, 12).map((c) => (
          <span key={c.id} className={cn("h-3.5 w-1.5 rounded-[2px]", healthColor[containerHealth(c)])} />
        ))}
      </span>
      <span className="text-sm whitespace-nowrap tabular-nums" aria-label={t("home.pinned.running", { running, total: expected.length })}>
        {running}/{expected.length}
      </span>
    </span>
  );
}

/** The chevron that folds a stack's row open to its containers. */
export function ExpandButton({ open, name, onToggle }: { open: boolean; name: string; onToggle: () => void }) {
  const { t } = useTranslation();
  const label = t(open ? "stacks.collapse" : "stacks.expand", { name });

  return (
    <Button
      variant="ghost"
      size="icon-sm"
      className="relative z-10 -my-1 -ml-1.5 shrink-0"
      aria-expanded={open}
      aria-label={label}
      title={label}
      onClick={onToggle}
    >
      <ChevronRightIcon className={cn("transition-transform", open && "rotate-90")} />
    </Button>
  );
}

/** What a container row shows under one of the stack table's middle columns, with that column's class. */
export interface ContainerColumn {
  show: "state" | "image" | "status" | "imageAndStatus" | null;
  className?: string;
}

/**
 * A container row's cell content: as wide as the column the stack rows set, never wider, so opening a stack doesn't
 * resize the table (long container names and images wrap instead).
 */
function Unsized({ className, children }: { className?: string; children: ReactNode }) {
  return <div className={cn("w-0 min-w-full", className)}>{children}</div>;
}

/**
 * A stack's containers under its row: name with its health, then state, image and Docker's status under the
 * table's middle columns (`columns`, with the same responsive classes, so hidden columns stay hidden), and links to the
 * log, the metrics and, where allowed, the terminal.
 */
export function StackContainerRows({
  env,
  containers,
  columns,
  from,
}: {
  env: string;
  containers: readonly Container[] | undefined;
  columns: readonly ContainerColumn[];
  from: string;
}) {
  const { t } = useTranslation();

  if (containers === undefined || containers.length === 0) {
    return (
      <TableRow className="bg-muted/30 hover:bg-muted/30">
        <TableCell className="text-muted-foreground pl-10 text-sm">
          <Unsized>{t("stacks.noContainers")}</Unsized>
        </TableCell>
        {columns.map((column, i) => (
          <TableCell key={i} className={column.className} />
        ))}
        <TableCell />
      </TableRow>
    );
  }

  return containers.map((container) => (
    <TableRow key={container.id} className="bg-muted/30 hover:bg-muted/50">
      <TableCell className="pl-10">
        <Unsized className="flex items-center gap-2">
          <HealthDot health={containerHealth(container)} />
          <Link
            {...containerLogsLink(env, container.name)}
            search={{ from }}
            className="min-w-0 font-mono text-sm wrap-anywhere hover:underline"
          >
            {container.name}
          </Link>
        </Unsized>
      </TableCell>
      {columns.map((column, i) => (
        <TableCell key={i} className={cn("text-muted-foreground text-xs whitespace-normal", column.className)}>
          <Unsized>
          {column.show === "state" && <span className="text-foreground">{t(container.completed ? "containers.states.Completed" : `containers.states.${container.state}`)}</span>}
          {(column.show === "image" || column.show === "imageAndStatus") && <span className="font-mono wrap-anywhere">{container.image}</span>}
          {column.show === "imageAndStatus" && " · "}
          {(column.show === "status" || column.show === "imageAndStatus") && container.statusText}
          </Unsized>
        </TableCell>
      ))}
      <TableCell className="text-right">
        {/* Wider than the row menu above it: it runs left into the stack's last column, which these rows leave empty. */}
        <Unsized className="flex justify-end gap-0.5">
          <Button asChild variant="ghost" size="icon-sm" title={t("metrics.tabs.logs")}>
            <Link {...containerLogsLink(env, container.name)} search={{ from }} aria-label={`${t("metrics.tabs.logs")}: ${container.name}`}>
              <ScrollTextIcon />
            </Link>
          </Button>
          <Button asChild variant="ghost" size="icon-sm" className="hidden sm:inline-flex" title={t("metrics.tabs.metrics")}>
            <Link {...containerMetricsLink(env, container.name)} search={{ from }} aria-label={`${t("metrics.tabs.metrics")}: ${container.name}`}>
              <ChartIcon />
            </Link>
          </Button>
          {(container.canExec || container.canAttach) && (
            <Button asChild variant="ghost" size="icon-sm" className="hidden sm:inline-flex" title={t("metrics.tabs.terminal")}>
              <Link
                {...containerTerminalLink(env, container.name)}
                search={{ from }}
                aria-label={`${t("metrics.tabs.terminal")}: ${container.name}`}
              >
                <TerminalIcon />
              </Link>
            </Button>
          )}
        </Unsized>
      </TableCell>
    </TableRow>
  ));
}

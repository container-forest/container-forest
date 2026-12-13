import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { Fragment, useState } from "react";
import { useTranslation } from "react-i18next";
import { unmanagedStacksQuery } from "@/api/queries";
import { useUnmanagedStackActionMutation } from "@/api/unmanaged-stacks";
import { ConfirmAction } from "@/components/confirm-action";
import { ErrorText } from "@/components/form-messages";
import { ChevronRightIcon, DownloadIcon, Loader2Icon, MoreHorizontalIcon, PlayIcon, RotateCwIcon, SquareIcon } from "@/components/icons";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import type { Container, Environment } from "@/features/containers/model";
import { ContainerBars, ExpandButton, StackContainerRows } from "@/components/stacks/stack-list-parts";
import { originParam } from "@/features/navigation/back";
import { type StacksSearch, describeError, filterUnmanagedStacks } from "@/features/stacks/model";
import type { MessageKey } from "@/i18n";
import {
  type UnmanagedStack,
  type UnmanagedStackAction,
  isUnmanagedActionAllowed,
  isUnmanagedActionEnabled,
  needsUnmanagedConfirmation,
  shortConfigFiles,
  unmanagedStackActions,
} from "@/features/unmanaged-stacks/model";
import { unmanagedStackLink } from "@/features/navigation/paths";
import { rowActionsClass, rowClass, rowLinkClass } from "@/lib/row-link";
import { cn } from "@/lib/utils";

/** The last action's outcome, with what compose printed. Keys, not text, so it follows a language switch. */
type Outcome =
  | { kind: "done"; stack: string; action: UnmanagedStackAction; output: string[] }
  | { kind: "composeFailed"; stack: string; error: string | null; output: string[] }
  | { kind: "error"; stack: string; key: MessageKey; detail?: string };

const icons = { up: PlayIcon, pull: DownloadIcon, restart: RotateCwIcon, down: SquareIcon } as const;

/**
 * Compose projects the host's administrator runs by hand (ADR-0016), under the managed stacks. A row opens the
 * stack's page; its ⋯ menu has quick compose operations on the whole project. Shown only to users with a role on
 * the whole environment, and only when its agent finds such projects.
 */
export function UnmanagedStacksSection({
  environment,
  search,
  containers,
}: {
  environment: Environment;
  search: StacksSearch;
  /** The environment's containers, for each stack's bars and its rows folded open; undefined while unknown. */
  containers: readonly Container[] | undefined;
}) {
  const { t } = useTranslation();
  const stacks = useQuery({ ...unmanagedStacksQuery(environment.id), enabled: environment.isOnline });
  const action = useUnmanagedStackActionMutation(environment.id);
  const [outcome, setOutcome] = useState<Outcome>();
  const [open, setOpen] = useState<ReadonlySet<string>>(new Set());

  // Nothing to show: an offline agent, one without unmanaged stack roots, or a user without a role on the environment.
  // Only when the filter asks for unmanaged stacks alone does the screen say so; otherwise the section is just absent.
  if (!environment.isOnline || stacks.isPending || (stacks.isSuccess && stacks.data.length === 0)) {
    return search.show === "unmanaged" && (!environment.isOnline || stacks.isSuccess) ? (
      <p className="text-muted-foreground">{environment.isOnline ? t("unmanagedStacks.empty") : t("unmanagedStack.agentOffline")}</p>
    ) : null;
  }

  const shown = stacks.isSuccess ? filterUnmanagedStacks(stacks.data, search) : [];

  const run = (stack: UnmanagedStack, kind: UnmanagedStackAction) => {
    setOutcome(undefined);
    action.mutate(
      { stack: stack.name, action: kind },
      {
        onSuccess: (result) =>
          setOutcome(
            result.succeeded
              ? { kind: "done", stack: stack.name, action: kind, output: [...result.output] }
              : { kind: "composeFailed", stack: stack.name, error: result.error, output: [...result.output] },
          ),
        onError: (error) => setOutcome({ kind: "error", stack: stack.name, ...describeError(error) }),
      },
    );
  };

  const toggle = (name: string) =>
    setOpen((previous) => {
      const next = new Set(previous);
      if (!next.delete(name)) {
        next.add(name);
      }
      return next;
    });

  // A group under the managed stacks, open by default: folding it is for this visit only.
  return (
    <details open className="bg-card group/unmanaged rounded-[14px] border">
      <summary className="flex cursor-pointer list-none flex-wrap items-center justify-between gap-x-4 gap-y-1 px-4 py-3 [&::-webkit-details-marker]:hidden">
        <span className="font-heading flex items-center gap-2 text-[15px] font-bold">
          <ChevronRightIcon className="size-4 transition-transform group-open/unmanaged:rotate-90" aria-hidden />
          {t("unmanagedStacks.groupTitle", { environment: environment.name })}
          {stacks.isSuccess && <span className="text-muted-foreground font-normal">· {stacks.data.length}</span>}
        </span>
        <span className="text-muted-foreground text-sm" title={t("unmanagedStacks.description")}>
          {t("unmanagedStacks.groupHint")}
        </span>
      </summary>

      <div className="grid gap-3 px-2 pb-2">
        {stacks.isError ? (
          <ErrorText>
            {t("unmanagedStacks.loadFailed")} {t(describeError(stacks.error).key)} {describeError(stacks.error).detail}
          </ErrorText>
        ) : (
          <>
            <OutcomeText outcome={outcome} />
            {shown.length === 0 ? (
              <p className="text-muted-foreground px-2 pb-2">{t("stacks.filters.noMatch")}</p>
            ) : (
              <Table>
                <TableHeader>
                  <TableRow>
                    <TableHead>{t("unmanagedStacks.columns.name")}</TableHead>
                    <TableHead>{t("unmanagedStacks.columns.containers")}</TableHead>
                    <TableHead className="hidden @2xl:table-cell">{t("unmanagedStacks.columns.directory")}</TableHead>
                    <TableHead className="text-right">
                      <span className="sr-only">{t("unmanagedStacks.columns.actions")}</span>
                    </TableHead>
                  </TableRow>
                </TableHeader>
                <TableBody>
                  {shown.map((stack) => {
                    const own = containers?.filter((c) => c.stackName === stack.name);
                    const expanded = open.has(stack.name);
                    return (
                      <Fragment key={stack.name}>
                        <TableRow className={rowClass}>
                          <TableCell className="whitespace-normal">
                            <span className="flex items-center gap-2">
                              <ExpandButton open={expanded} name={stack.name} onToggle={() => toggle(stack.name)} />
                              <Link
                                {...unmanagedStackLink(environment.slug, stack.name)}
                                className={cn("font-semibold", rowLinkClass)}
                              >
                                {stack.name}
                              </Link>
                              {stack.isSystem && (
                                <Badge variant="outline" title={t("unmanagedStacks.systemHint")}>
                                  {t("stacks.system")}
                                </Badge>
                              )}
                            </span>
                          </TableCell>
                          <TableCell>
                            {own === undefined ? (
                              <span className="text-muted-foreground text-sm">
                                {stack.hasContainers ? t("unmanagedStacks.hasContainers") : t("unmanagedStacks.noContainers")}
                              </span>
                            ) : (
                              <ContainerBars containers={own} />
                            )}
                          </TableCell>
                          <TableCell className="hidden whitespace-normal @2xl:table-cell">
                            <div className="font-mono text-xs break-all">{stack.directory}</div>
                            <div className="text-muted-foreground font-mono text-xs">{shortConfigFiles(stack).join(", ")}</div>
                          </TableCell>
                          <TableCell className={cn("text-right", rowActionsClass)}>
                            <StackActions
                              stack={stack}
                              busy={action.isPending && action.variables?.stack === stack.name}
                              locked={action.isPending}
                              onAction={run}
                            />
                          </TableCell>
                        </TableRow>
                        {expanded && (
                          <StackContainerRows
                            env={environment.slug}
                            containers={own}
                            columns={[{ show: "state" }, { show: "imageAndStatus", className: "hidden @2xl:table-cell" }]}
                            from={originParam({ kind: "unmanaged", stackName: stack.name })}
                          />
                        )}
                      </Fragment>
                    );
                  })}
                </TableBody>
              </Table>
            )}
          </>
        )}
      </div>
    </details>
  );
}

function StackActions({
  stack,
  busy,
  locked,
  onAction,
}: {
  stack: UnmanagedStack;
  busy: boolean;
  locked: boolean;
  onAction: (stack: UnmanagedStack, action: UnmanagedStackAction) => void;
}) {
  const { t } = useTranslation();
  const [confirm, setConfirm] = useState<"restart" | "down">();
  const allowed = unmanagedStackActions.filter((kind) => isUnmanagedActionAllowed(kind, stack));
  if (allowed.length === 0) {
    return null;
  }

  // The same ⋯ menu as a managed stack's row; restart and down ask first.
  return (
    <>
      <DropdownMenu>
        <DropdownMenuTrigger asChild>
          <Button variant="outline" size="icon-sm" aria-label={`${t("unmanagedStacks.columns.actions")}: ${stack.name}`} disabled={locked}>
            {busy ? <Loader2Icon className="animate-spin" /> : <MoreHorizontalIcon />}
          </Button>
        </DropdownMenuTrigger>
        <DropdownMenuContent align="end">
          {allowed.map((kind) => {
            const Icon = icons[kind];
            return (
              <DropdownMenuItem
                key={kind}
                variant={kind === "down" ? "destructive" : "default"}
                disabled={!isUnmanagedActionEnabled(kind, stack)}
                onSelect={() => (needsUnmanagedConfirmation(kind) ? setConfirm(kind as "restart" | "down") : onAction(stack, kind))}
              >
                <Icon />
                {t(`unmanagedStacks.actions.${kind}`)}
              </DropdownMenuItem>
            );
          })}
        </DropdownMenuContent>
      </DropdownMenu>
      {(["restart", "down"] as const).map((kind) => (
        <ConfirmAction
          key={kind}
          open={confirm === kind}
          onOpenChange={(open) => !open && setConfirm(undefined)}
          title={t(`unmanagedStacks.confirm.${kind}Title`, { name: stack.name })}
          description={t(`unmanagedStacks.confirm.${kind}Description`)}
          confirmLabel={t(`unmanagedStacks.actions.${kind}`)}
          label={`${t(`unmanagedStacks.actions.${kind}`)}: ${stack.name}`}
          onConfirm={() => onAction(stack, kind)}
        />
      ))}
    </>
  );
}

/** The last action's outcome above the list; compose's output folds out below it. */
function OutcomeText({ outcome }: { outcome: Outcome | undefined }) {
  const { t } = useTranslation();

  return (
    <div aria-live="polite" className="grid gap-2">
      {outcome?.kind === "done" && (
        <p role="status" className="text-sm">
          {t(`unmanagedStacks.done.${outcome.action}`, { name: outcome.stack })}
        </p>
      )}
      {outcome?.kind === "composeFailed" && (
        <ErrorText>
          {t("stacks.quick.composeFailed", { name: outcome.stack })} {outcome.error}
        </ErrorText>
      )}
      {outcome?.kind === "error" && (
        <ErrorText>
          {outcome.stack}: {t(outcome.key)} {outcome.detail}
        </ErrorText>
      )}
      {outcome !== undefined && outcome.kind !== "error" && outcome.output.length > 0 && (
        <details open={outcome.kind === "composeFailed"}>
          <summary className="text-muted-foreground cursor-pointer text-sm">{t("unmanagedStacks.output")}</summary>
          <pre className="bg-muted mt-2 max-h-80 overflow-auto rounded-md p-3 font-mono text-xs whitespace-pre-wrap">
            {outcome.output.join("\n")}
          </pre>
        </details>
      )}
    </div>
  );
}

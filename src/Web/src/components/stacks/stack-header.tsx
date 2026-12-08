import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useNavigate } from "@tanstack/react-router";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { containersQuery, deploymentsQuery, stackBranchQuery } from "@/api/queries";
import { useDeployStackMutation, useReleaseHoldMutation, useStackActionMutation } from "@/api/stacks";
import { ConfirmAction } from "@/components/confirm-action";
import { ErrorText } from "@/components/form-messages";
import {
  BranchIcon,
  ChevronDownIcon,
  CommitIcon,
  Loader2Icon,
  MoreHorizontalIcon,
  PinIcon,
  PinFilledIcon,
  PlayIcon,
  RefreshCwIcon,
  RotateCwIcon,
  SquareIcon,
  UndoIcon,
} from "@/components/icons";
import { PageHeader } from "@/components/layout/page-header";
import type { ReactNode } from "react";
import { useNow } from "@/components/home/home-cards";
import { useEnvironmentSlug } from "@/components/navigation/use-environment-slug";
import { CommandOutput } from "@/components/stacks/stack-cards";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
} from "@/components/ui/alert-dialog";
import { Dialog, DialogContent, DialogDescription, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu";
import { originParam } from "@/features/navigation/back";
import { deploymentLink } from "@/features/navigation/paths";
import { isPinned, pinnedStacksState, togglePinned, useStoredState } from "@/features/navigation/sidebar";
import {
  type Stack,
  type StackAction,
  type StackCommandResult,
  type StackStatus,
  describeError,
  hasUnfinished,
  shortCommit,
  stackStatusOf,
} from "@/features/stacks/model";
import { formatAgo, formatDateTime, formatShortDateTime } from "@/lib/format";
import { cn } from "@/lib/utils";

/**
 * The stack page's header, the same on every tab: name, state, where it deploys from and when, and the everyday
 * actions. A rollback hold shows as a banner under it.
 */
export function StackHeader({ stack, crumbs }: { stack: Stack; crumbs: ReactNode }) {
  const { t, i18n } = useTranslation();
  const now = useNow();
  const deployments = useQuery(deploymentsQuery(stack.id));
  const containers = useQuery(containersQuery(stack.environmentId));
  const status = stackStatusOf(stack, deployments.data, containers.isSuccess ? containers.data : undefined);
  const branch = useQuery({ ...stackBranchQuery(stack.id, stack.deployedCommit), enabled: !!stack.deployedCommit });
  const ahead = branch.data?.moreAhead ? "99+" : branch.data?.commitsAhead ? String(branch.data.commitsAhead) : undefined;
  // The deployment that put the running commit there: its trigger is the "by push" of the header.
  const last = deployments.data?.find((d) => d.status === "Succeeded" && d.commit === stack.deployedCommit);

  return (
    <div className="grid gap-4">
      <PageHeader
        back={crumbs}
        title={stack.name}
        badges={
          <>
            <StatusPill status={status} heldCommit={stack.heldCommit} />
            {stack.isSystem && <Badge variant="outline">{t("stacks.system")}</Badge>}
          </>
        }
        meta={
          <>
            {stack.deployedCommit && (
              <span className="text-foreground font-mono">
                <CommitIcon aria-hidden className="text-muted-foreground size-4" />
                {shortCommit(stack.deployedCommit)}
              </span>
            )}
            <span>
              <BranchIcon aria-hidden className="size-4" />
              {stack.branch} · {stack.composePath}
            </span>
            {ahead !== undefined && (
              <span className="text-warn" title={branch.data?.head}>
                {t("stack.header.ahead", { n: ahead })}
              </span>
            )}
            {stack.deployedAt && !stack.heldCommit && (
              <span title={formatDateTime(stack.deployedAt, i18n.resolvedLanguage)}>
                {last
                  ? t("stack.header.deployedBy", { ago: formatAgo(stack.deployedAt, now, i18n.resolvedLanguage), trigger: t(`stack.header.by.${last.trigger}`) })
                  : t("stack.header.deployedAt", { date: formatAgo(stack.deployedAt, now, i18n.resolvedLanguage) })}
              </span>
            )}
          </>
        }
        actions={<StackActions stack={stack} deploying={status.kind === "deploying"} />}
        stickyActions
      />
      {stack.heldCommit && <HoldBanner stack={stack} heldCommit={stack.heldCommit} />}
    </div>
  );
}

const pillTone: Record<StackStatus["kind"], string> = {
  running: "bg-ok/15 text-ok",
  completed: "bg-ok/15 text-ok",
  partial: "bg-warn/15 text-warn",
  held: "bg-warn/15 text-warn",
  deploying: "bg-primary/15 text-primary",
  stopped: "bg-muted text-muted-foreground",
  notDeployed: "bg-muted text-muted-foreground",
  unknown: "bg-muted text-muted-foreground",
};

function StatusPill({ status, heldCommit }: { status: StackStatus; heldCommit: string | null | undefined }) {
  const { t } = useTranslation();
  const text =
    status.kind === "running" || status.kind === "partial" || status.kind === "stopped"
      ? t(`stack.status.${status.kind}`, { running: status.running, total: status.total })
      : status.kind === "held" && heldCommit
        ? t("stack.status.heldAt", { commit: shortCommit(heldCommit) })
        : t(`stack.status.${status.kind}`);

  return (
    <span className={cn("inline-flex items-center gap-1.5 rounded-full px-2.5 py-0.5 text-xs font-semibold", pillTone[status.kind])}>
      {status.kind === "deploying" ? (
        <Loader2Icon className="size-3.5 animate-spin" aria-hidden />
      ) : status.kind === "held" ? (
        <UndoIcon className="size-3.5" aria-hidden />
      ) : (
        <span aria-hidden className="size-1.5 rounded-full bg-current" />
      )}
      {text}
    </span>
  );
}

/**
 * Deploy (pulling images is in its menu), Restart, and Down behind "more". A deployment opens its page; restart and
 * down show what compose printed in a dialog.
 */
function StackActions({ stack, deploying }: { stack: Stack; deploying: boolean }) {
  const { t } = useTranslation();
  const env = useEnvironmentSlug();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const deploy = useDeployStackMutation(stack.id);
  const action = useStackActionMutation(stack.id);
  const [result, setResult] = useState<{ action: StackAction; result: StackCommandResult }>();
  const [confirmDown, setConfirmDown] = useState(false);
  const deployments = useQuery(deploymentsQuery(stack.id));
  const [pinned, setPinned] = useStoredState(pinnedStacksState);
  const pinItem = { environmentId: stack.environmentId, name: stack.name };
  const isPinnedNow = isPinned(pinned, pinItem);

  const busy = deploy.isPending || action.isPending;
  // The aggregator answers 409 while a deployment is unfinished; the buttons say so before the click.
  const unfinished = deploying || (deployments.data !== undefined && hasUnfinished(deployments.data));
  const blocked = busy || unfinished || stack.isSystem;

  const onDeploy = (pull: boolean) => {
    action.reset();
    deploy.mutate(pull, {
      onSuccess: (deployment) =>
        void navigate({
          ...deploymentLink(env, stack.name, deployment.number),
          search: { from: originParam({ kind: "stack", stackName: stack.name }) },
        }),
    });
  };

  const onAction = (kind: StackAction) => {
    deploy.reset();
    action.mutate(
      { action: kind },
      {
        onSuccess: (outcome) => setResult({ action: kind, result: outcome }),
        // The stack's containers change with it.
        onSettled: () => queryClient.invalidateQueries({ queryKey: containersQuery(stack.environmentId).queryKey }),
      },
    );
  };

  const error = deploy.error ?? action.error;
  const errorText = error ? describeError(error) : undefined;

  return (
    <div className="grid justify-items-end gap-1.5">
      <div className="flex flex-wrap items-center gap-2">
        {stack.canDeploy && (
          <div className="flex">
            <Button className="rounded-r-none" disabled={blocked} onClick={() => onDeploy(false)}>
              {deploy.isPending ? <Loader2Icon data-icon="inline-start" className="animate-spin" /> : <PlayIcon data-icon="inline-start" />}
              {t("stack.actions.deployBranch", { branch: stack.branch })}
            </Button>
            <DropdownMenu>
              <DropdownMenuTrigger asChild>
                <Button
                  className="border-primary-foreground/25 rounded-l-none border-l px-2"
                  disabled={blocked}
                  aria-label={t("stack.actions.deployOptions")}
                >
                  <ChevronDownIcon />
                </Button>
              </DropdownMenuTrigger>
              <DropdownMenuContent align="end" className="min-w-56">
                <DropdownMenuItem onSelect={() => onDeploy(false)}>
                  <PlayIcon />
                  {t("stack.actions.deploy")}
                </DropdownMenuItem>
                <DropdownMenuItem onSelect={() => onDeploy(true)}>
                  <RefreshCwIcon />
                  {t("stack.actions.deployWithPull")}
                </DropdownMenuItem>
              </DropdownMenuContent>
            </DropdownMenu>
          </div>
        )}
        {stack.canRestart && (
          <ConfirmAction
            variant="outline"
            title={t("stack.actions.confirmRestart.title", { name: stack.name })}
            description={t("stack.actions.confirmRestart.description")}
            confirmLabel={t("stack.actions.restart")}
            disabled={blocked || stack.deployedCommit === null}
            onConfirm={() => onAction("restart")}
          >
            {action.isPending && action.variables?.action === "restart" ? (
              <Loader2Icon data-icon="inline-start" className="animate-spin" />
            ) : (
              <RotateCwIcon data-icon="inline-start" />
            )}
            {t("stack.actions.restart")}
          </ConfirmAction>
        )}
        <DropdownMenu>
              <DropdownMenuTrigger asChild>
                <Button variant="outline" size="icon" aria-label={t("stack.actions.more")}>
                  {action.isPending && action.variables?.action === "down" ? <Loader2Icon className="animate-spin" /> : <MoreHorizontalIcon />}
                </Button>
              </DropdownMenuTrigger>
              <DropdownMenuContent align="end">
                <DropdownMenuItem onSelect={() => setPinned(togglePinned(pinned, pinItem))}>
                  {isPinnedNow ? <PinFilledIcon /> : <PinIcon />}
                  {isPinnedNow ? t("stack.header.unpin") : t("stack.header.pin")}
                </DropdownMenuItem>
                {stack.canDeploy && (
                  <DropdownMenuItem
                    variant="destructive"
                    disabled={blocked || stack.deployedCommit === null}
                    onSelect={() => setConfirmDown(true)}
                  >
                    <SquareIcon />
                    {t("stack.actions.down")}
                  </DropdownMenuItem>
                )}
              </DropdownMenuContent>
            </DropdownMenu>
        {stack.canDeploy && (
          <>
            <AlertDialog open={confirmDown} onOpenChange={setConfirmDown}>
              <AlertDialogContent>
                <AlertDialogHeader>
                  <AlertDialogTitle>{t("stack.actions.confirmDown.title", { name: stack.name })}</AlertDialogTitle>
                  <AlertDialogDescription>{t("stack.actions.confirmDown.description")}</AlertDialogDescription>
                </AlertDialogHeader>
                <AlertDialogFooter>
                  <AlertDialogCancel>{t("users.cancel")}</AlertDialogCancel>
                  <AlertDialogAction variant="destructive" onClick={() => onAction("down")}>
                    {t("stack.actions.down")}
                  </AlertDialogAction>
                </AlertDialogFooter>
              </AlertDialogContent>
            </AlertDialog>
          </>
        )}
      </div>
      <div aria-live="polite" className="max-w-sm text-right">
        {unfinished && !deploying && (
          <p role="status" className="text-muted-foreground text-sm">
            {t("stack.actions.deploymentRunning")}
          </p>
        )}
        {action.isPending && (
          <p role="status" className="text-muted-foreground text-sm">
            {t("stack.actions.waiting")}
          </p>
        )}
        {errorText && (
          <ErrorText>
            {t(errorText.key)} {errorText.detail}
          </ErrorText>
        )}
      </div>
      <Dialog open={result !== undefined} onOpenChange={(open) => !open && setResult(undefined)}>
        <DialogContent className="sm:max-w-2xl">
          <DialogHeader>
            <DialogTitle>{result && t(`stack.actions.resultTitle.${result.action}`, { name: stack.name })}</DialogTitle>
            <DialogDescription className="sr-only">{t("stack.actions.resultDescription")}</DialogDescription>
          </DialogHeader>
          {result && <CommandOutput action={result.action} result={result.result} />}
        </DialogContent>
      </Dialog>
    </div>
  );
}

/**
 * The stack runs the commit of a rollback, and automatic deployments leave it alone; deploying the branch or releasing
 * the hold ends it. On every tab, under the header.
 */
function HoldBanner({ stack, heldCommit }: { stack: Stack; heldCommit: string }) {
  const { t, i18n } = useTranslation();
  const release = useReleaseHoldMutation(stack.id);
  const error = release.error ? describeError(release.error) : undefined;

  return (
    <div role="status" className="flex flex-wrap items-center gap-x-3 gap-y-2 rounded-xl border border-warn/45 bg-warn/[0.09] px-3.5 py-3">
      <UndoIcon className="size-5 shrink-0 text-warn" aria-hidden />
      <div className="grid min-w-0 flex-1 text-sm">
        <p className="font-semibold">
          {t("stack.hold.title", {
            commit: shortCommit(heldCommit),
            date: stack.heldSince ? formatShortDateTime(stack.heldSince, i18n.resolvedLanguage) : "—",
          })}
        </p>
        <p className="text-muted-foreground text-xs">{t("stack.hold.description")}</p>
        {error && (
          <ErrorText>
            {t("stack.hold.failed")} {t(error.key)} {error.detail}
          </ErrorText>
        )}
      </div>
      {stack.canDeploy && (
        <ConfirmAction
          variant="outline"
          size="sm"
          title={t("stack.hold.confirmTitle", { name: stack.name })}
          description={t("stack.hold.confirmDescription")}
          confirmLabel={t("stack.hold.release")}
          disabled={release.isPending}
          onConfirm={() => release.mutate()}
        >
          {release.isPending && <Loader2Icon data-icon="inline-start" className="animate-spin" />}
          {t("stack.hold.release")}
        </ConfirmAction>
      )}
    </div>
  );
}

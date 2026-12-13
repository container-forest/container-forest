import { useQueryClient } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { containersQuery } from "@/api/queries";
import { useDeployStackMutation, useStackActionMutation } from "@/api/stacks";
import { ConfirmAction } from "@/components/confirm-action";
import { Loader2Icon, MoreHorizontalIcon, PlayIcon, RotateCwIcon, SquareIcon } from "@/components/icons";
import { Button } from "@/components/ui/button";
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu";
import type { MessageKey } from "@/i18n";
import { type Stack, type StackAction, describeError } from "@/features/stacks/model";

/** What a quick action ended with, for the line above the list. Keys, not text, so it follows a language switch. */
export type StackQuickResult =
  | { kind: "deployed"; stack: string; deploymentNumber: number | string }
  | { kind: "done"; stack: string; action: StackAction }
  | { kind: "composeFailed"; stack: string; error: string | null }
  | { kind: "error"; stack: string; key: MessageKey; detail?: string };

/**
 * The stack's actions in a ⋯ menu: deploy, restart and take down. Take down and restart ask first. Shown only where the user may do them; the aggregator decides anyway.
 */
export function StackQuickActions({ stack, onResult }: { stack: Stack; onResult: (result: StackQuickResult | undefined) => void }) {
  const { t } = useTranslation();
  const queryClient = useQueryClient();
  const deploy = useDeployStackMutation(stack.id);
  const action = useStackActionMutation(stack.id);
  const busy = deploy.isPending || action.isPending;
  const [confirm, setConfirm] = useState<"down" | "restart">();
  // Containers of the stack change with every action; their list may be open elsewhere.
  const refreshContainers = () => queryClient.invalidateQueries({ queryKey: containersQuery(stack.environmentId).queryKey });

  const fail = (error: unknown) => onResult({ kind: "error", stack: stack.name, ...describeError(error) });

  const onDeploy = () => {
    onResult(undefined);
    deploy.mutate(false, {
      onSuccess: (deployment) => onResult({ kind: "deployed", stack: stack.name, deploymentNumber: deployment.number }),
      onError: fail,
    });
  };

  const onAction = (kind: StackAction) => {
    onResult(undefined);
    action.mutate(
      { action: kind },
      {
        onSuccess: (result) =>
          onResult(
            result.succeeded
              ? { kind: "done", stack: stack.name, action: kind }
              : { kind: "composeFailed", stack: stack.name, error: result.error },
          ),
        onError: fail,
        onSettled: refreshContainers,
      },
    );
  };

  // System stacks are updated through the helper container, not from here; a stack never deployed has nothing to stop.
  const deployed = stack.deployedCommit !== null;

  if (stack.isSystem || (!stack.canDeploy && !stack.canRestart)) {
    return null;
  }

  return (
    <>
      <DropdownMenu>
        <DropdownMenuTrigger asChild>
          <Button variant="outline" size="icon-sm" aria-label={`${t("stacks.columns.actions")}: ${stack.name}`} disabled={busy}>
            {busy ? <Loader2Icon className="animate-spin" /> : <MoreHorizontalIcon />}
          </Button>
        </DropdownMenuTrigger>
        <DropdownMenuContent align="end">
          {stack.canDeploy && (
            <DropdownMenuItem onSelect={onDeploy}>
              <PlayIcon />
              {t("stack.actions.deploy")}
            </DropdownMenuItem>
          )}
          {stack.canRestart && (
            <DropdownMenuItem disabled={!deployed} onSelect={() => setConfirm("restart")}>
              <RotateCwIcon />
              {t("stack.actions.restart")}
            </DropdownMenuItem>
          )}
          {stack.canDeploy && (
            <DropdownMenuItem variant="destructive" disabled={!deployed} onSelect={() => setConfirm("down")}>
              <SquareIcon />
              {t("stack.actions.down")}
            </DropdownMenuItem>
          )}
        </DropdownMenuContent>
      </DropdownMenu>
      <ConfirmAction
        open={confirm === "down"}
        onOpenChange={(open) => !open && setConfirm(undefined)}
        title={t("stack.actions.confirmDown.title", { name: stack.name })}
        description={t("stack.actions.confirmDown.description")}
        confirmLabel={t("stack.actions.down")}
        label={`${t("stack.actions.down")}: ${stack.name}`}
        onConfirm={() => onAction("down")}
      />
      <ConfirmAction
        open={confirm === "restart"}
        onOpenChange={(open) => !open && setConfirm(undefined)}
        title={t("stack.actions.confirmRestart.title", { name: stack.name })}
        description={t("stack.actions.confirmRestart.description")}
        confirmLabel={t("stack.actions.restart")}
        label={`${t("stack.actions.restart")}: ${stack.name}`}
        onConfirm={() => onAction("restart")}
      />
    </>
  );
}

import { useNavigate, useSearch } from "@tanstack/react-router";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { useContainerActionMutation } from "@/api/containers";
import { type Notice, type PendingAction, StopDialog, actionIcons } from "@/components/containers/container-table";
import { Loader2Icon } from "@/components/icons";
import { Button } from "@/components/ui/button";
import { type Container, type ContainerAction, describeError, isActionAvailable, needsConfirmation } from "@/features/containers/model";

/**
 * Start, stop and restart in a container page's header, for those who may control it; stop and restart ask first, as
 * in the list. Removing stays in the list: the page would lose its container.
 */
export function ContainerHeaderActions({ environmentId, container }: { environmentId: string; container: Container }) {
  const { t } = useTranslation();
  const action = useContainerActionMutation(environmentId);
  const [pending, setPending] = useState<PendingAction>();
  const [notice, setNotice] = useState<Notice>();

  const { do: requested } = useSearch({ from: "/_authed/env/$env/containers/$container" });
  const navigate = useNavigate();
  useEffect(() => {
    if (!requested) return;
    if (isActionAvailable(requested, container)) {
      setPending({ container, action: requested });
    }
    void navigate({ to: ".", search: (prev) => ({ ...prev, do: undefined }), replace: true, resetScroll: false });
  }, [container, navigate, requested]);

  if (!container.canControl) {
    return null;
  }

  const run = (kind: ContainerAction, timeoutSeconds?: number) => {
    setNotice(undefined);
    action.mutate(
      { containerId: container.id, action: kind, timeoutSeconds },
      {
        onSuccess: () => setNotice({ kind: "success", key: `containers.done.${kind}`, name: container.name }),
        onError: (error) => setNotice({ kind: "error", ...describeError(error) }),
      },
    );
  };

  return (
    <>
      {(["restart", "stop", "start"] as const)
        .filter((kind) => isActionAvailable(kind, container))
        .map((kind) => {
          const Icon = actionIcons[kind];
          const busy = action.isPending && action.variables?.action === kind;
          return (
            <Button
              key={kind}
              variant={kind === "start" ? "default" : "outline"}
              disabled={action.isPending}
              onClick={() => (needsConfirmation(kind) ? setPending({ container, action: kind }) : run(kind))}
            >
              {busy ? <Loader2Icon className="animate-spin" data-icon="inline-start" /> : <Icon data-icon="inline-start" />}
              {t(`containers.actions.${kind}`)}
            </Button>
          );
        })}
      <span aria-live="polite" className="basis-full empty:hidden">
        {notice && (
          <span role={notice.kind === "error" ? "alert" : "status"} className={notice.kind === "error" ? "text-destructive text-sm" : "text-sm"}>
            {t(notice.key, { name: notice.name })}
            {notice.detail && ` ${notice.detail}`}
          </span>
        )}
      </span>
      <StopDialog
        pending={pending}
        onCancel={() => setPending(undefined)}
        onConfirm={(timeoutSeconds) => {
          if (pending && !action.isPending && isActionAvailable(pending.action, container)) {
            run(pending.action, timeoutSeconds);
          }

          setPending(undefined);
        }}
      />
    </>
  );
}

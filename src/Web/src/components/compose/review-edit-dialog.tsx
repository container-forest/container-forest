import { Link } from "@tanstack/react-router";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { useEditStackFilesMutation } from "@/api/stack-files";
import { EffectsCard, FileDiff } from "@/components/compose/compose-diff";
import { useComposeDraft } from "@/components/compose/draft-context";
import { ConfirmIdentityDialog } from "@/components/confirm-identity-dialog";
import { ErrorText } from "@/components/form-messages";
import { Loader2Icon, RocketIcon } from "@/components/icons";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { type Draft, type StackFilesEdit, defaultMessage, draftChanges, editRequest } from "@/features/compose/draft";
import { deploymentLink } from "@/features/navigation/paths";
import { describeError, shortCommit } from "@/features/stacks/model";

/**
 * The review of the draft: the aggregator checks it against the branch head without committing (a dry run) and says
 * what each file and service gets; *Commit and deploy* then commits it, after an identity confirmation on a stack
 * that requires signed commits (ADR-0028).
 */
export function ReviewEditDialog({
  stack,
  env,
  draft,
  needsConfirmation,
  onClose,
}: {
  stack: { id: string; name: string };
  env: string;
  draft: Draft;
  needsConfirmation: boolean;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const { clear } = useComposeDraft();
  const preview = useEditStackFilesMutation(stack.id);
  const commit = useEditStackFilesMutation(stack.id);
  const [message, setMessage] = useState("");
  const [confirming, setConfirming] = useState(false);
  const [done, setDone] = useState<StackFilesEdit>();
  const changes = draftChanges(draft);
  const review = preview.data;
  const error = (commit.error ?? preview.error) ? describeError(commit.error ?? preview.error) : undefined;

  // The dry run starts with the dialog; the draft cannot change while it is open.
  const { mutate } = preview;
  useEffect(() => mutate(editRequest(draft, { dryRun: true })), [mutate, draft]);

  const send = (confirmation?: string) =>
    commit.mutate(editRequest(draft, { dryRun: false, message, confirmation }), {
      onSuccess: (result) => {
        setDone(result);
        clear();
      },
    });

  return (
    <Dialog open onOpenChange={(next) => !next && !commit.isPending && onClose()}>
      <DialogContent className="sm:max-w-4xl">
        <DialogHeader>
          <DialogTitle>{t("compose.edit.review.title", { count: changes.length })}</DialogTitle>
          <DialogDescription>{t("compose.edit.review.description", { stack: stack.name })}</DialogDescription>
        </DialogHeader>

        {done ? (
          <div className="grid gap-2 text-sm">
            <p>{t("compose.edit.review.committed", { commit: shortCommit(done.commit ?? "") })}</p>
            {done.deploymentNumber != null ? (
              <Link {...deploymentLink(env, stack.name, done.deploymentNumber)} className="text-primary font-semibold">
                {t("compose.edit.review.deployment")}
              </Link>
            ) : (
              <p className="text-muted-foreground">{t("compose.edit.review.deploymentPending")}</p>
            )}
          </div>
        ) : (
          <div className="grid min-w-0 gap-4">
            {preview.isPending && (
              <p className="text-muted-foreground flex items-center gap-2 text-sm">
                <Loader2Icon className="size-4 animate-spin" />
                {t("compose.edit.review.checking")}
              </p>
            )}
            {review && (
              <>
                {review.head !== draft.base && (
                  <p className="text-muted-foreground text-sm">
                    {t("compose.edit.review.onHead", { base: shortCommit(draft.base), head: shortCommit(review.head) })}
                  </p>
                )}
                <EffectsCard changes={review} />
                <div className="grid min-w-0 gap-3">
                  {review.files.map((file) => (
                    <FileDiff key={file.path} file={file} />
                  ))}
                </div>
                <div className="grid gap-2">
                  <Label htmlFor="file-edit-message">{t("compose.edit.review.message")}</Label>
                  <Input
                    id="file-edit-message"
                    placeholder={defaultMessage(changes)}
                    maxLength={1000}
                    value={message}
                    onChange={(event) => setMessage(event.target.value)}
                  />
                </div>
                {needsConfirmation && <p className="text-muted-foreground text-xs">{t("compose.edit.review.confirmation")}</p>}
              </>
            )}
          </div>
        )}

        {error && (
          <ErrorText>
            {t(error.key)}
            {error.detail ? ` ${error.detail}` : ""}
          </ErrorText>
        )}
        <DialogFooter className="flex-wrap gap-2">
          {done ? (
            <Button onClick={onClose}>{t("compose.edit.review.close")}</Button>
          ) : (
            <>
              <Button variant="outline" disabled={commit.isPending} onClick={onClose}>
                {t("compose.edit.review.back")}
              </Button>
              <Button
                disabled={!review || commit.isPending}
                onClick={() => (needsConfirmation ? setConfirming(true) : send())}
              >
                {commit.isPending ? <Loader2Icon data-icon="inline-start" className="animate-spin" /> : <RocketIcon data-icon="inline-start" />}
                {t("compose.edit.review.commit")}
              </Button>
            </>
          )}
        </DialogFooter>
      </DialogContent>
      <ConfirmIdentityDialog
        open={confirming}
        description={t("compose.edit.review.confirmDescription")}
        onOpenChange={setConfirming}
        onConfirmed={(token) => {
          setConfirming(false);
          send(token);
        }}
      />
    </Dialog>
  );
}

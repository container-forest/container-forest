import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useCheckImagePolicyMutation, usePinImageMutation, useRemoveImagePolicyMutation, useUnpinImageMutation } from "@/api/images";
import { imagePoliciesQuery } from "@/api/queries";
import { ConfirmAction } from "@/components/confirm-action";
import { ErrorText } from "@/components/form-messages";
import { Loader2Icon, MoreHorizontalIcon, PencilIcon, PlusIcon } from "@/components/icons";
import { useNow } from "@/components/home/home-cards";
import { ImageHookRows } from "@/components/images/image-hook-card";
import { SettingsGroup } from "@/components/layout/setting-rows";
import { StatePill } from "@/components/layout/state-pill";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuSeparator, DropdownMenuTrigger } from "@/components/ui/dropdown-menu";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { Button } from "@/components/ui/button";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { type ImagePolicy, type ImageUpdateRecord, type ImageUpdateResult, outcomeKey, policyState } from "@/features/images/model";
import { type Stack, describeError, shortCommit } from "@/features/stacks/model";
import { formatAgo, formatDateTime } from "@/lib/format";
import { ImagePolicyDialog } from "./image-policy-dialog";

/**
 * The stack's image updates (ADR-0015) as one group: a row per image policy (which images the aggregator updates, how
 * it picks the tag, when it last checked) with its actions in a menu, the latest update commits, and the image hook.
 * Editors add and change policies, check now, pin and unpin.
 */
export function ImageUpdatesGroup({ stack }: { stack: Stack }) {
  const { t, i18n } = useTranslation();
  const policies = useQuery(imagePoliciesQuery(stack.id));
  const canChange = policies.data?.canChange ?? false;
  const list = policies.data?.policies ?? [];

  return (
    <SettingsGroup title={t("images.title")}>
      <div className="grid gap-3 px-4 py-3">
        {policies.isPending && <p className="text-muted-foreground text-sm">{t("images.loading")}</p>}
        {policies.isError && <ErrorText>{t("images.loadFailed")}</ErrorText>}
        {policies.data && list.length === 0 && <p className="text-muted-foreground text-[12.5px]">{t("images.empty")}</p>}
        {list.length > 0 && (
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>{t("images.columns.image")}</TableHead>
                <TableHead className="hidden @lg:table-cell">{t("images.columns.follows")}</TableHead>
                <TableHead className="hidden @2xl:table-cell">{t("images.fields.latest")}</TableHead>
                <TableHead>{t("images.fields.checked")}</TableHead>
                <TableHead className="w-10">
                  <span className="sr-only">{t("images.columns.actions")}</span>
                </TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {list.map((policy) => (
                <PolicyRow key={policy.id} stack={stack} policy={policy} canChange={canChange} />
              ))}
            </TableBody>
          </Table>
        )}
        {canChange && !stack.isSystem && (
          <div>
            <ImagePolicyDialog
              stackId={stack.id}
              trigger={
                <Button variant="outline" size="sm">
                  <PlusIcon data-icon="inline-start" />
                  {t("images.add")}
                </Button>
              }
            />
          </div>
        )}
        {policies.data && policies.data.recentUpdates.length > 0 && (
          <details className="text-sm">
            <summary className="text-muted-foreground cursor-pointer text-[13px] font-semibold">{t("images.recent")}</summary>
            <ul className="mt-2 grid gap-1">
              {policies.data.recentUpdates.map((update) => (
                <UpdateLine key={update.id} update={update} language={i18n.resolvedLanguage} />
              ))}
            </ul>
          </details>
        )}
      </div>
      {stack.canDeploy && !stack.isSystem && <ImageHookRows stack={stack} />}
    </SettingsGroup>
  );
}

function UpdateLine({ update, language }: { update: ImageUpdateRecord; language?: string }) {
  const { t } = useTranslation();
  const who = update.reason === "User" ? t("images.reason.User", { name: update.requestedBy }) : t(`images.reason.${update.reason}`);
  return (
    <li className="flex flex-wrap gap-x-2">
      <span className="text-muted-foreground">{formatDateTime(update.createdAt, language)}</span>
      <code className="font-mono">{shortCommit(update.commit)}</code>
      <span className="font-mono break-all">{update.tag}</span>
      <span className="text-muted-foreground">{who}</span>
    </li>
  );
}

/** One policy as a table row; its actions (check, pin, edit, remove) in a menu, their outcome in a row under it. */
function PolicyRow({ stack, policy, canChange }: { stack: Stack; policy: ImagePolicy; canChange: boolean }) {
  const { t, i18n } = useTranslation();
  const now = useNow();
  const check = useCheckImagePolicyMutation(stack.id, policy.id);
  const pin = usePinImageMutation(stack.id, policy.id);
  const unpin = useUnpinImageMutation(stack.id, policy.id);
  const remove = useRemoveImagePolicyMutation(stack.id, policy.id);
  const [tag, setTag] = useState("");
  const [pinOpen, setPinOpen] = useState(false);
  const [editOpen, setEditOpen] = useState(false);
  const [removeOpen, setRemoveOpen] = useState(false);
  const [result, setResult] = useState<ImageUpdateResult>();
  const state = policyState(policy);
  const busy = check.isPending || pin.isPending || unpin.isPending || remove.isPending;
  const error = check.error ?? pin.error ?? unpin.error ?? remove.error;
  const described = error ? describeError(error) : undefined;

  const reset = () => {
    setResult(undefined);
    for (const mutation of [check, pin, unpin, remove]) {
      mutation.reset();
    }
  };

  const onCheck = (dryRun: boolean) => {
    reset();
    check.mutate(dryRun, { onSuccess: setResult });
  };

  const onPin = () => {
    reset();
    pin.mutate(tag.trim(), { onSuccess: (answer) => (setResult(answer), setTag(""), setPinOpen(false)) });
  };

  const message = result || described || policy.lastError || policy.warning;

  return (
    <>
      <TableRow className={message ? "border-b-0" : undefined}>
        <TableCell className="max-w-56 truncate font-mono text-xs font-semibold" title={policy.image}>
          {policy.image}
          {policy.services.length > 0 && <div className="text-muted-foreground font-normal">{policy.services.join(", ")}</div>}
        </TableCell>
        <TableCell className="hidden @lg:table-cell">
          <span title={t(`images.order.${policy.order}`)}>
            {policy.pinDigest ? t("images.follows.digest") : t("images.follows.tags")}{" "}
            <code className="font-mono text-xs">{policy.tagPattern}</code>
          </span>
        </TableCell>
        <TableCell className="text-muted-foreground hidden font-mono text-xs @2xl:table-cell">{policy.latestTag ?? "—"}</TableCell>
        <TableCell>
          {state === "pinned" || state === "failed" ? (
            <StatePill tone={state === "failed" ? "bad" : "warn"}>
              {state === "pinned" ? t("images.state.pinned", { tag: policy.pinnedTag }) : t("images.state.failed")}
            </StatePill>
          ) : policy.lastCheckedAt ? (
            <span title={formatDateTime(policy.lastCheckedAt, i18n.resolvedLanguage)}>{formatAgo(policy.lastCheckedAt, now, i18n.resolvedLanguage)}</span>
          ) : (
            <span className="text-muted-foreground">{t("images.state.unchecked")}</span>
          )}
        </TableCell>
        <TableCell className="text-right">
          <DropdownMenu>
            <DropdownMenuTrigger asChild>
              <Button variant="outline" size="icon-sm" disabled={busy} aria-label={`${t("images.columns.actions")}: ${policy.image}`}>
                {busy ? <Loader2Icon className="animate-spin" /> : <MoreHorizontalIcon />}
              </Button>
            </DropdownMenuTrigger>
            <DropdownMenuContent align="end">
              <DropdownMenuItem onSelect={() => onCheck(true)}>{t("images.actions.dryRun")}</DropdownMenuItem>
              {canChange && (
                <>
                  <DropdownMenuItem disabled={policy.pinnedTag !== null} onSelect={() => onCheck(false)}>
                    {t("images.actions.check")}
                  </DropdownMenuItem>
                  <DropdownMenuItem onSelect={() => setPinOpen(true)}>{t("images.pin.open")}</DropdownMenuItem>
                  {policy.pinnedTag && <DropdownMenuItem onSelect={() => (reset(), unpin.mutate())}>{t("images.actions.unpin")}</DropdownMenuItem>}
                  <DropdownMenuSeparator />
                  <DropdownMenuItem onSelect={() => setEditOpen(true)}>
                    <PencilIcon />
                    {t("images.actions.edit")}
                  </DropdownMenuItem>
                  <DropdownMenuItem variant="destructive" onSelect={() => setRemoveOpen(true)}>
                    {t("images.remove.confirm")}
                  </DropdownMenuItem>
                </>
              )}
            </DropdownMenuContent>
          </DropdownMenu>
          {canChange && (
            <>
              <ImagePolicyDialog stackId={stack.id} policy={policy} open={editOpen} onOpenChange={setEditOpen} />
              <ConfirmAction
                open={removeOpen}
                onOpenChange={setRemoveOpen}
                title={t("images.remove.title", { image: policy.image })}
                description={t("images.remove.description")}
                confirmLabel={t("images.remove.confirm")}
                onConfirm={() => (reset(), remove.mutate())}
              />
              <Dialog open={pinOpen} onOpenChange={setPinOpen}>
                <DialogContent>
                  <form
                    className="grid gap-4"
                    noValidate
                    onSubmit={(event) => {
                      event.preventDefault();
                      if (tag.trim().length > 0) {
                        onPin();
                      }
                    }}
                  >
                    <DialogHeader>
                      <DialogTitle>{t("images.pin.title", { image: policy.image })}</DialogTitle>
                      <DialogDescription>{t("images.pin.label")}</DialogDescription>
                    </DialogHeader>
                    <div className="grid gap-1.5">
                      <Label htmlFor={`pin-${policy.id}`}>{t("images.pin.tag")}</Label>
                      <Input id={`pin-${policy.id}`} className="font-mono" autoComplete="off" value={tag} onChange={(event) => setTag(event.target.value)} />
                    </div>
                    <DialogFooter>
                      <Button type="submit" disabled={busy || tag.trim().length === 0}>
                        {pin.isPending && <Loader2Icon data-icon="inline-start" className="animate-spin" />}
                        {t("images.pin.submit")}
                      </Button>
                    </DialogFooter>
                  </form>
                </DialogContent>
              </Dialog>
            </>
          )}
        </TableCell>
      </TableRow>
      {message && (
        <TableRow className="hover:bg-transparent">
          <TableCell colSpan={5} className="pt-0 whitespace-normal">
            <div aria-live="polite" className="grid gap-1 text-[12.5px]">
              {result && (
                <p role="status">
                  {t(outcomeKey(result.outcome), { tag: result.targetTag, current: result.currentTag })} {result.detail}
                </p>
              )}
              {described && (
                <ErrorText>
                  {t(described.key)} {described.detail}
                </ErrorText>
              )}
              {!result && !described && policy.lastError && <ErrorText>{policy.lastError}</ErrorText>}
              {!result && !described && policy.warning && <p className="text-muted-foreground">{policy.warning}</p>}
            </div>
          </TableCell>
        </TableRow>
      )}
    </>
  );
}

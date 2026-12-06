import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { recoveryKeysQuery } from "@/api/queries";
import {
  useReencryptMutation,
  useRegisterRecoveryKeyMutation,
  useRemoveRecoveryKeyMutation,
} from "@/api/recovery-keys";
import { ConfirmAction } from "@/components/confirm-action";
import { ConfirmIdentityDialog } from "@/components/confirm-identity-dialog";
import { ErrorText } from "@/components/form-messages";
import { Loader2Icon, PlusIcon, Trash2Icon } from "@/components/icons";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import {
  Table,
  TableBody,
  TableCell,
  TableHead,
  TableHeader,
  TableRow,
} from "@/components/ui/table";
import type { Environment } from "@/features/containers/model";
import {
  type RecoveryKey,
  type ReencryptionResult,
  ageRecipientPattern,
  expectedHeads,
  recoveryKeyNamePattern,
  recoveryKeysFor,
  reencryptionChanges,
} from "@/features/keys/model";
import { describeError } from "@/features/stacks/model";
import { formatDateTime } from "@/lib/format";

/**
 * The recovery keys that read an environment's secrets (ADR-0024), registering and removing them with a fresh identity
 * confirmation, and re-encrypting the environment's repositories for them.
 */
export function RecoveryKeysSection({
  environment,
  isAdmin,
}: {
  environment: Environment;
  isAdmin: boolean;
}) {
  const { t, i18n } = useTranslation();
  const keys = useQuery(recoveryKeysQuery);
  const remove = useRemoveRecoveryKeyMutation();
  const [registering, setRegistering] = useState(false);
  const [removing, setRemoving] = useState<RecoveryKey>();
  const [reencrypting, setReencrypting] = useState(false);

  if (keys.isPending) {
    return null;
  }

  if (keys.isError) {
    const { key, detail } = describeError(keys.error);
    return (
      <ErrorText>
        {t("keys.recovery.loadFailed")} {t(key)} {detail}
      </ErrorText>
    );
  }

  const visible = recoveryKeysFor(keys.data, environment.id);
  const removeError = remove.error ? describeError(remove.error) : undefined;

  return (
    <section aria-labelledby="recovery-keys" className="grid gap-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <div className="max-w-2xl">
          <h2 id="recovery-keys" className="font-heading text-lg font-semibold">
            {t("keys.recovery.title")}
          </h2>
          <p className="text-muted-foreground mt-1 text-sm">
            {t("keys.recovery.description")}
          </p>
        </div>
        {/* Only a convenience: the aggregator refuses anyone who does not administer the environment anyway. */}
        {environment.canAdminister && (
          <div className="flex flex-wrap gap-2">
            <Button variant="outline" onClick={() => setReencrypting(true)}>
              {t("keys.recovery.reencrypt.action")}
            </Button>
            <Button onClick={() => setRegistering(true)}>
              <PlusIcon data-icon="inline-start" />
              {t("keys.recovery.register")}
            </Button>
          </div>
        )}
      </div>

      {visible.length === 0 ? (
        <p className="text-muted-foreground">{t("keys.recovery.empty")}</p>
      ) : (
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>{t("keys.recovery.columns.name")}</TableHead>
              <TableHead>{t("keys.recovery.columns.scope")}</TableHead>
              <TableHead className="hidden lg:table-cell">
                {t("keys.recovery.columns.registered")}
              </TableHead>
              <TableHead className="sr-only">
                {t("keys.columns.actions")}
              </TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {visible.map((key) => (
              <TableRow
                key={key.id}
                className={key.removedAt ? "opacity-60" : undefined}
              >
                <TableCell className="whitespace-normal">
                  <div className="flex flex-wrap items-center gap-2">
                    <span className="font-medium">{key.name}</span>
                    {key.removedAt && (
                      <Badge variant="outline">
                        {t("keys.recovery.removed")}
                      </Badge>
                    )}
                  </div>
                  {key.description && (
                    <div className="text-muted-foreground text-xs">
                      {key.description}
                    </div>
                  )}
                  <code className="text-muted-foreground hidden font-mono text-xs break-all md:block">
                    {key.recipient}
                  </code>
                </TableCell>
                <TableCell className="text-sm">
                  {key.environmentId
                    ? t("keys.recovery.thisEnvironment", {
                        name: key.environmentName ?? environment.name,
                      })
                    : t("keys.recovery.everyEnvironment")}
                </TableCell>
                <TableCell className="text-muted-foreground hidden text-sm lg:table-cell">
                  <div className="whitespace-nowrap">
                    {formatDateTime(key.createdAt, i18n.resolvedLanguage)}
                  </div>
                  <div>{key.createdBy}</div>
                </TableCell>
                <TableCell>
                  <div className="flex justify-end">
                    {key.canRemove && (
                      <ConfirmAction
                        variant="outline"
                        size="sm"
                        title={t("keys.recovery.removeTitle", {
                          name: key.name,
                        })}
                        description={t("keys.recovery.removeDescription")}
                        confirmLabel={t("keys.recovery.remove")}
                        disabled={remove.isPending}
                        onConfirm={() => setRemoving(key)}
                      >
                        <Trash2Icon data-icon="inline-start" />
                        {t("keys.recovery.remove")}
                      </ConfirmAction>
                    )}
                  </div>
                </TableCell>
              </TableRow>
            ))}
          </TableBody>
        </Table>
      )}
      <div aria-live="polite">
        {removeError && (
          <ErrorText>
            {t("keys.recovery.removeFailed")} {t(removeError.key)}{" "}
            {removeError.detail}
          </ErrorText>
        )}
      </div>

      <ConfirmIdentityDialog
        open={removing !== undefined}
        description={t("keys.recovery.confirmDescription")}
        onOpenChange={(open) => !open && setRemoving(undefined)}
        onConfirmed={(confirmation) => {
          if (removing) {
            remove.mutate(
              { id: removing.id, confirmation },
              { onSettled: () => setRemoving(undefined) },
            );
          }
        }}
      />
      <RegisterDialog
        open={registering}
        onOpenChange={setRegistering}
        environment={environment}
        isAdmin={isAdmin}
      />
      {reencrypting && (
        <ReencryptDialog
          environment={environment}
          onClose={() => setReencrypting(false)}
        />
      )}
    </section>
  );
}

function RegisterDialog({
  open,
  onOpenChange,
  environment,
  isAdmin,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  environment: Environment;
  isAdmin: boolean;
}) {
  const { t } = useTranslation();
  const register = useRegisterRecoveryKeyMutation();
  const [name, setName] = useState("");
  const [recipient, setRecipient] = useState("");
  const [description, setDescription] = useState("");
  const [everyEnvironment, setEveryEnvironment] = useState(false);
  const [confirming, setConfirming] = useState(false);
  const valid =
    recoveryKeyNamePattern.test(name.trim()) &&
    ageRecipientPattern.test(recipient.trim());
  const error = register.error ? describeError(register.error) : undefined;

  const close = () => {
    register.reset();
    setName("");
    setRecipient("");
    setDescription("");
    setEveryEnvironment(false);
    onOpenChange(false);
  };

  return (
    <>
      <Dialog
        open={open && !confirming}
        onOpenChange={(next) => (next ? onOpenChange(true) : close())}
      >
        <DialogContent>
          <DialogHeader>
            <DialogTitle>{t("keys.recovery.registerTitle")}</DialogTitle>
            <DialogDescription>
              {t("keys.recovery.registerDescription")}
            </DialogDescription>
          </DialogHeader>
          <form
            className="grid gap-4"
            onSubmit={(event) => {
              event.preventDefault();
              if (valid) {
                setConfirming(true);
              }
            }}
          >
            <div className="grid gap-2">
              <Label htmlFor="recovery-name">{t("keys.recovery.name")}</Label>
              <Input
                id="recovery-name"
                value={name}
                onChange={(e) => setName(e.target.value)}
                placeholder="offline-backup"
                autoComplete="off"
              />
            </div>
            <div className="grid gap-2">
              <Label htmlFor="recovery-recipient">
                {t("keys.recovery.recipient")}
              </Label>
              <Input
                id="recovery-recipient"
                className="font-mono"
                value={recipient}
                onChange={(e) => setRecipient(e.target.value)}
                placeholder="age1…"
                autoComplete="off"
                spellCheck={false}
              />
            </div>
            <div className="grid gap-2">
              <Label htmlFor="recovery-description">
                {t("keys.recovery.keyDescription")}
              </Label>
              <Input
                id="recovery-description"
                value={description}
                onChange={(e) => setDescription(e.target.value)}
              />
            </div>
            {isAdmin && (
              <div className="flex items-center gap-2">
                <Checkbox
                  id="recovery-every"
                  checked={everyEnvironment}
                  onCheckedChange={(checked) =>
                    setEveryEnvironment(checked === true)
                  }
                />
                <Label htmlFor="recovery-every">
                  {t("keys.recovery.everyEnvironment")}
                </Label>
              </div>
            )}
            {error && (
              <ErrorText>
                {t("keys.recovery.registerFailed")} {t(error.key)}{" "}
                {error.detail}
              </ErrorText>
            )}
            <DialogFooter>
              <Button type="submit" disabled={!valid || register.isPending}>
                {register.isPending && (
                  <Loader2Icon
                    data-icon="inline-start"
                    className="animate-spin"
                  />
                )}
                {t("keys.recovery.register")}
              </Button>
            </DialogFooter>
          </form>
        </DialogContent>
      </Dialog>
      <ConfirmIdentityDialog
        open={confirming}
        description={t("keys.recovery.confirmDescription")}
        onOpenChange={(next) => !next && setConfirming(false)}
        onConfirmed={(confirmation) => {
          setConfirming(false);
          register.mutate(
            {
              name: name.trim(),
              recipient: recipient.trim(),
              description: description.trim() || null,
              environmentId: everyEnvironment ? null : environment.id,
              confirmation,
            },
            { onSuccess: close },
          );
        }}
      />
    </>
  );
}

/** Shows the dry run for the environment's repositories, then commits it. */
function ReencryptDialog({
  environment,
  onClose,
}: {
  environment: Environment;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const reencrypt = useReencryptMutation();
  const [dropUnregistered, setDropUnregistered] = useState(false);
  const [plan, setPlan] = useState<ReencryptionResult>();
  const [result, setResult] = useState<ReencryptionResult>();
  const shown = result ?? plan;
  const planned =
    plan?.branches.filter((b) => b.status === "Planned").length ?? 0;
  const error = reencrypt.error ? describeError(reencrypt.error) : undefined;

  const check = (drop: boolean) =>
    reencrypt.mutate(
      { environmentId: environment.id, dropUnregistered: drop, dryRun: true },
      { onSuccess: setPlan },
    );

  return (
    <Dialog open onOpenChange={(open) => !open && onClose()}>
      <DialogContent className="sm:max-w-3xl">
        <DialogHeader>
          <DialogTitle>
            {t("keys.recovery.reencrypt.title", { name: environment.name })}
          </DialogTitle>
          <DialogDescription>
            {t("keys.recovery.reencrypt.description")}
          </DialogDescription>
        </DialogHeader>
        <div className="flex items-center gap-2">
          <Checkbox
            id="reencrypt-drop"
            checked={dropUnregistered}
            disabled={result !== undefined}
            onCheckedChange={(checked) => {
              setDropUnregistered(checked === true);
              setPlan(undefined);
            }}
          />
          <Label htmlFor="reencrypt-drop">
            {t("keys.recovery.reencrypt.dropUnregistered")}
          </Label>
        </div>
        {shown === undefined ? (
          <div>
            <Button
              variant="outline"
              onClick={() => check(dropUnregistered)}
              disabled={reencrypt.isPending}
            >
              {reencrypt.isPending && (
                <Loader2Icon
                  data-icon="inline-start"
                  className="animate-spin"
                />
              )}
              {reencrypt.isPending
                ? t("keys.recovery.reencrypt.planning")
                : t("keys.recovery.reencrypt.action")}
            </Button>
          </div>
        ) : (
          <ReencryptionTable result={shown} />
        )}
        {error && (
          <ErrorText>
            {t("keys.recovery.reencrypt.failed")} {t(error.key)} {error.detail}
          </ErrorText>
        )}
        <DialogFooter>
          {plan && result === undefined && planned > 0 && (
            <Button
              onClick={() =>
                reencrypt.mutate(
                  {
                    environmentId: environment.id,
                    dropUnregistered,
                    dryRun: false,
                    expectedHeads: expectedHeads(plan),
                  },
                  { onSuccess: setResult },
                )
              }
              disabled={reencrypt.isPending}
            >
              {reencrypt.isPending && (
                <Loader2Icon
                  data-icon="inline-start"
                  className="animate-spin"
                />
              )}
              {reencrypt.isPending
                ? t("keys.recovery.reencrypt.committing")
                : t("keys.recovery.reencrypt.commit", { count: planned })}
            </Button>
          )}
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

function ReencryptionTable({ result }: { result: ReencryptionResult }) {
  const { t } = useTranslation();
  if (result.branches.every((b) => b.status === "UpToDate")) {
    return (
      <p className="text-muted-foreground text-sm">
        {t("keys.recovery.reencrypt.nothing")}
      </p>
    );
  }

  return (
    <div className="grid gap-3">
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>
              {t("keys.recovery.reencrypt.columns.repository")}
            </TableHead>
            <TableHead>{t("keys.recovery.reencrypt.columns.status")}</TableHead>
            <TableHead>
              {t("keys.recovery.reencrypt.columns.changes")}
            </TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {result.branches.map((branch) => (
            <TableRow key={branch.key}>
              <TableCell>
                <div className="font-medium">{branch.repository}</div>
                <div className="text-muted-foreground font-mono text-xs">
                  {branch.branch}
                </div>
              </TableCell>
              <TableCell className="text-sm">
                <Badge
                  variant={
                    branch.status === "Failed"
                      ? "destructive"
                      : branch.status === "Skipped"
                        ? "outline"
                        : "secondary"
                  }
                >
                  {t(`keys.recovery.reencrypt.status.${branch.status}`)}
                </Badge>
                {branch.commit && (
                  <div className="text-muted-foreground font-mono text-xs">
                    {branch.commit.slice(0, 12)}
                  </div>
                )}
                {branch.headMoved && (
                  <div className="text-muted-foreground text-xs">
                    {t("keys.recovery.reencrypt.headMoved")}
                  </div>
                )}
              </TableCell>
              <TableCell className="text-sm">
                {branch.reason && (
                  <div className="text-muted-foreground" lang="en">
                    {branch.reason}
                  </div>
                )}
                {reencryptionChanges(branch).length > 0 && (
                  <div className="font-mono text-xs break-all">
                    {reencryptionChanges(branch).join(", ")}
                  </div>
                )}
                {branch.files.length > 0 && (
                  <div className="text-muted-foreground text-xs">
                    {t("keys.recovery.reencrypt.files", {
                      count: branch.files.length,
                    })}
                    {branch.files.some((f) => f.newDataKey) &&
                      `, ${t("keys.recovery.reencrypt.newDataKey")}`}
                  </div>
                )}
                {branch.leftOut.map((left) => (
                  <div
                    key={left.path}
                    className="text-muted-foreground text-xs"
                    lang="en"
                  >
                    {t("keys.recovery.reencrypt.leftOut", {
                      path: left.path,
                      reason: left.reason,
                    })}
                  </div>
                ))}
                {branch.unregistered.length > 0 && (
                  <div className="text-xs text-amber-600 dark:text-amber-400">
                    {t("keys.recovery.reencrypt.unregistered", {
                      keys: branch.unregistered.join(", "),
                    })}
                  </div>
                )}
              </TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
      {result.removedKeys.length > 0 && (
        <ErrorText>
          {t("keys.recovery.reencrypt.removedKeys", {
            keys: result.removedKeys.join(", "),
          })}
        </ErrorText>
      )}
    </div>
  );
}

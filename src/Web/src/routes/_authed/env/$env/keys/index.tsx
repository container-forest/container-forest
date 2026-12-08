import { useQueries, useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { useCreateAgeKeyMutation, useDeleteAgeKeyMutation } from "@/api/keys";
import { ageKeysQuery, environmentsQuery, stackSecretsQuery, stacksQuery } from "@/api/queries";
import { ConfirmAction } from "@/components/confirm-action";
import { CopyButton } from "@/components/copy-button";
import { ErrorText } from "@/components/form-messages";
import { LayersIcon, Loader2Icon, PlusIcon, Trash2Icon } from "@/components/icons";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import type { Environment } from "@/features/containers/model";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { type AgeKey, type KeyUsage, currentKey, isCurrent, keyUsage, sopsCommands, sopsConfig } from "@/features/keys/model";
import { describeError } from "@/features/stacks/model";
import { formatDate } from "@/lib/format";
import { cn } from "@/lib/utils";

export const Route = createFileRoute("/_authed/env/$env/keys/")({
  component: KeysTab,
});

/** The age keys SOPS files of an environment are encrypted for, what uses each, and how to use them in a repository. */
function KeysTab() {
  const { environmentId } = Route.useRouteContext();
  const { data: environments } = useSuspenseQuery(environmentsQuery);
  const environment = environments.find((e) => e.id === environmentId);

  return environment && <EnvironmentKeys key={environment.id} environment={environment} />;
}

/** "age1qz8…7mvx": enough to tell keys apart in a table; the full key is in the title and the copy button. */
const shortRecipient = (recipient: string) => `${recipient.slice(0, 8)}…${recipient.slice(-4)}`;

function EnvironmentKeys({ environment }: { environment: Environment }) {
  const { t, i18n } = useTranslation();
  const keys = useQuery(ageKeysQuery(environment.id));
  const create = useCreateAgeKeyMutation(environment.id);
  const remove = useDeleteAgeKeyMutation(environment.id);
  const stacks = useQuery(stacksQuery(environment.id));
  // Which files each key reads: the sops files at the head of every stack's branch, as the secrets tab lists them.
  const secretLists = useQueries({
    queries: (stacks.data ?? []).map((stack) => ({ ...stackSecretsQuery(stack.id), staleTime: 60_000 })),
  });
  const lists = secretLists.map((q) => q.data);
  const listsLoading = stacks.isPending || secretLists.some((q) => q.isPending);
  const [stackDialog, setStackDialog] = useState(false);
  const stackName = (stackId: string | null | undefined) =>
    stackId ? (stacks.data?.find((s) => s.id === stackId)?.name ?? stackId) : undefined;

  if (keys.isPending) {
    return (
      <p className="text-muted-foreground flex items-center gap-2">
        <Loader2Icon className="animate-spin" />
        {t("keys.loading")}
      </p>
    );
  }

  if (keys.isError) {
    const { key, detail } = describeError(keys.error);
    return (
      <ErrorText>
        {t("keys.loadFailed")} {t(key)} {detail}
      </ErrorText>
    );
  }

  const current = currentKey(keys.data);
  const createError = create.error ? describeError(create.error) : undefined;
  const removeError = remove.error ? describeError(remove.error) : undefined;
  const onCreate = () => {
    remove.reset();
    create.mutate(null);
  };
  const onDelete = (key: AgeKey) => {
    create.reset();
    remove.mutate(key.id);
  };

  return (
    <div className={cn("grid grid-cols-1 items-start gap-6", current && "lg:grid-cols-[minmax(0,1fr)_20rem]")}>
      <section aria-label={t("keys.listTitle", { name: environment.name })} className="grid min-w-0 gap-4">
        {/* Only a convenience: the aggregator refuses anyone who does not administer the environment anyway. */}
        {environment.canAdminister && (
          <div className="flex flex-wrap justify-end gap-2">
            {current === undefined ? (
              <Button variant="outline" onClick={onCreate} disabled={create.isPending}>
                {create.isPending ? <Loader2Icon data-icon="inline-start" className="animate-spin" /> : <PlusIcon data-icon="inline-start" />}
                {t("keys.createFor", { name: environment.name })}
              </Button>
            ) : (
              <ConfirmAction
                variant="outline"
                title={t("keys.rotateTitle", { name: environment.name })}
                description={t("keys.rotateDescription")}
                confirmLabel={t("keys.create")}
                disabled={create.isPending}
                onConfirm={onCreate}
              >
                {create.isPending ? <Loader2Icon data-icon="inline-start" className="animate-spin" /> : <PlusIcon data-icon="inline-start" />}
                {t("keys.createFor", { name: environment.name })}
              </ConfirmAction>
            )}
            {(stacks.data?.length ?? 0) > 0 && (
              <Button onClick={() => setStackDialog(true)} disabled={create.isPending}>
                <PlusIcon data-icon="inline-start" />
                {t("keys.stackKey.action")}
              </Button>
            )}
          </div>
        )}

        {keys.data.length === 0 ? (
          <p className="text-muted-foreground">{t("keys.empty")}</p>
        ) : (
          <div className="bg-card overflow-x-auto rounded-xl border">
            <Table>
              <TableHeader>
                <TableRow>
                  <TableHead>{t("keys.columns.scope")}</TableHead>
                  <TableHead className="hidden md:table-cell">{t("keys.columns.recipient")}</TableHead>
                  <TableHead>{t("keys.columns.status")}</TableHead>
                  <TableHead className="hidden sm:table-cell">{t("keys.columns.usedBy")}</TableHead>
                  <TableHead className="hidden lg:table-cell">{t("keys.columns.createdAt")}</TableHead>
                  <TableHead className="sr-only">{t("keys.columns.actions")}</TableHead>
                </TableRow>
              </TableHeader>
              <TableBody>
                {keys.data.map((key) => {
                  const stack = stackName(key.stackId);
                  const currentOne = isCurrent(keys.data, key);
                  return (
                    <TableRow key={key.id}>
                      <TableCell className="font-medium">
                        {stack ? (
                          <span className="flex items-center gap-1.5">
                            <LayersIcon className="text-muted-foreground size-4" />
                            {stack}
                          </span>
                        ) : (
                          t("keys.wholeEnvironment")
                        )}
                      </TableCell>
                      <TableCell className="hidden md:table-cell">
                        <code className="font-mono text-xs" title={key.recipient}>
                          {shortRecipient(key.recipient)}
                        </code>
                      </TableCell>
                      <TableCell>
                        {currentOne ? <Badge>{t("keys.current")}</Badge> : <Badge variant="outline">{t("keys.previous")}</Badge>}
                      </TableCell>
                      <TableCell className="hidden text-sm sm:table-cell">
                        <UsedBy
                          usage={keyUsage(key.recipient, lists)}
                          loading={listsLoading}
                          wholeEnvironment={key.stackId == null}
                          previous={!currentOne}
                        />
                      </TableCell>
                      <TableCell className="text-muted-foreground hidden text-sm whitespace-nowrap lg:table-cell">
                        {formatDate(key.createdAt, i18n.resolvedLanguage)}
                      </TableCell>
                      <TableCell>
                        <div className="flex justify-end gap-1">
                          <CopyButton text={key.recipient} label={t("keys.copy")} />
                          {environment.canAdminister && (
                            <ConfirmAction
                              variant="ghost"
                              size="icon-sm"
                              title={t("keys.deleteTitle")}
                              description={t("keys.deleteDescription", { recipient: key.recipient })}
                              confirmLabel={t("keys.delete")}
                              disabled={remove.isPending}
                              onConfirm={() => onDelete(key)}
                              label={t("keys.delete")}
                            >
                              <Trash2Icon />
                            </ConfirmAction>
                          )}
                        </div>
                      </TableCell>
                    </TableRow>
                  );
                })}
              </TableBody>
            </Table>
          </div>
        )}
        {keys.data.length > 0 && <p className="text-muted-foreground text-xs">{t("keys.usageHint")}</p>}
        <div aria-live="polite">
          {createError && (
            <ErrorText>
              {t("keys.createFailed")} {t(createError.key)} {createError.detail}
            </ErrorText>
          )}
          {removeError && (
            <ErrorText>
              {t("keys.deleteFailed")} {t(removeError.key)} {removeError.detail}
            </ErrorText>
          )}
        </div>
      </section>

      {current && <HowTo environment={environment} recipient={current.recipient} />}

      <StackKeyDialog
        open={stackDialog}
        onOpenChange={setStackDialog}
        stacks={stacks.data ?? []}
        pending={create.isPending}
        onCreate={(stackId) => {
          remove.reset();
          create.mutate(stackId, { onSuccess: () => setStackDialog(false) });
        }}
      />
    </div>
  );
}

/** "9 stacks · 17 files", "4 files", or for a previous key "2 files left" (still needed) or "no files" (safe to delete). */
function UsedBy({
  usage,
  loading,
  wholeEnvironment,
  previous,
}: {
  usage: KeyUsage;
  loading: boolean;
  wholeEnvironment: boolean;
  previous: boolean;
}) {
  const { t } = useTranslation();
  if (loading && usage.files === 0) {
    return <Loader2Icon className="text-muted-foreground size-4 animate-spin" aria-label={t("keys.usageLoading")} />;
  }

  const text =
    usage.files === 0
      ? t("keys.usage.none")
      : previous
        ? t("keys.usage.left", { count: usage.files })
        : wholeEnvironment
          ? t("keys.usage.stacksAndFiles", { stacks: usage.stacks, files: usage.files })
          : t("keys.usage.files", { count: usage.files });
  return (
    <span
      className={cn(
        usage.files === 0 ? "text-muted-foreground" : previous && "text-amber-700 dark:text-amber-300",
      )}
      title={usage.partial && !loading ? t("keys.usagePartial") : undefined}
    >
      {text}
      {usage.partial && !loading && "*"}
    </span>
  );
}

function StackKeyDialog({
  open,
  onOpenChange,
  stacks,
  pending,
  onCreate,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  stacks: readonly { id: string; name: string }[];
  pending: boolean;
  onCreate: (stackId: string) => void;
}) {
  const { t } = useTranslation();
  const [stackId, setStackId] = useState("");

  return (
    <Dialog open={open} onOpenChange={onOpenChange}>
      <DialogContent>
        <DialogHeader>
          <DialogTitle>{t("keys.stackKey.title")}</DialogTitle>
          <DialogDescription>{t("keys.stackKey.description")}</DialogDescription>
        </DialogHeader>
        <Select value={stackId} onValueChange={(value) => value !== "" && setStackId(value)}>
          <SelectTrigger aria-label={t("keys.stackKey.stack")}>
            <SelectValue placeholder={t("keys.stackKey.stack")} />
          </SelectTrigger>
          <SelectContent>
            {stacks.map((stack) => (
              <SelectItem key={stack.id} value={stack.id}>
                {stack.name}
              </SelectItem>
            ))}
          </SelectContent>
        </Select>
        <DialogFooter>
          <Button variant="outline" onClick={() => onOpenChange(false)}>
            {t("environments.cancel")}
          </Button>
          <Button onClick={() => onCreate(stackId)} disabled={stackId === "" || pending}>
            {pending ? <Loader2Icon data-icon="inline-start" className="animate-spin" /> : <PlusIcon data-icon="inline-start" />}
            {t("keys.stackKey.create")}
          </Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

function HowTo({ environment, recipient }: { environment: Environment; recipient: string }) {
  const { t } = useTranslation();
  const config = sopsConfig(environment.name, recipient);

  return (
    <aside aria-labelledby="keys-howto" className="bg-card grid min-w-0 gap-4 rounded-xl border p-4">
      <div>
        <h2 id="keys-howto" className="font-heading font-semibold">
          {t("keys.howTo.title")}
        </h2>
        <p className="text-muted-foreground mt-1 text-sm">{t("keys.howTo.description")}</p>
      </div>
      <ol className="grid min-w-0 grid-cols-1 list-decimal gap-4 pl-5 text-sm">
        <li className="min-w-0 space-y-2">
          <span>{t("keys.howTo.config")}</span>
          <pre className="bg-muted overflow-x-auto rounded-md p-3 font-mono text-xs">{config}</pre>
          <div>
            <CopyButton text={config} label={t("keys.howTo.copyConfig")} />
          </div>
        </li>
        <li className="min-w-0 space-y-2">
          <span>{t("keys.howTo.encrypt")}</span>
          <pre className="bg-muted overflow-x-auto rounded-md p-3 font-mono text-xs">{sopsCommands.encrypt}</pre>
        </li>
        <li>{t("keys.howTo.deploy")}</li>
        <li className="min-w-0 space-y-2">
          <span>{t("keys.howTo.rotate")}</span>
          <pre className="bg-muted overflow-x-auto rounded-md p-3 font-mono text-xs">{sopsCommands.updateKeys}</pre>
        </li>
      </ol>
    </aside>
  );
}

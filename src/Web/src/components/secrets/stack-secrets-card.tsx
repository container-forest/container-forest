import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { stackSecretHistoryQuery } from "@/api/queries";
import { ErrorText } from "@/components/form-messages";
import { KeyIcon, Loader2Icon, LockOpenIcon } from "@/components/icons";
import { useSecretReveal } from "@/components/secrets/secret-reveal";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { type StackSecretFile, shortRecipient } from "@/features/secrets/model";
import { type Stack, shortCommit } from "@/features/stacks/model";
import { formatDateTime } from "@/lib/format";

/**
 * The stack's sops files (ADR-0020): who each is encrypted for, and for those who may deploy the stack, reveal at any
 * commit of its history, download, and edit, which the aggregator encrypts, commits and deploys.
 */
export function StackSecretsCard({ stack }: { stack: Stack }) {
  const { t } = useTranslation();
  const secrets = useSecretReveal(stack);
  const list = secrets.list;
  const files = list?.files ?? [];

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("secrets.title")}</CardTitle>
        <CardDescription>{t("secrets.description")}</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4">
        {secrets.isPending && <p className="text-muted-foreground text-sm">{t("secrets.loading")}</p>}
        {secrets.isError && <ErrorText>{t("secrets.loadFailed")}</ErrorText>}
        {list && files.length === 0 && <p className="text-muted-foreground text-sm">{t("secrets.empty")}</p>}
        {files.map((file) => (
          <SecretFileItem
            key={file.path}
            stackId={stack.id}
            file={file}
            canReveal={list?.canReveal ?? false}
            busy={secrets.busyPath === file.path}
            onReveal={(commit) => secrets.open(file, commit)}
          />
        ))}
        {secrets.error}
        {list && list.canReveal && !list.canEdit && list.editUnavailable && (
          <p className="text-muted-foreground text-sm">{list.editUnavailable}</p>
        )}
      </CardContent>
      {secrets.dialogs}
    </Card>
  );
}

function SecretFileItem({
  stackId,
  file,
  canReveal,
  busy,
  onReveal,
}: {
  stackId: string;
  file: StackSecretFile;
  canReveal: boolean;
  busy: boolean;
  onReveal: (commit: string | undefined) => void;
}) {
  const { t, i18n } = useTranslation();
  const [olderOpen, setOlderOpen] = useState(false);
  const [commit, setCommit] = useState<string>("head");
  const history = useQuery({
    ...stackSecretHistoryQuery(stackId, file.path),
    enabled: olderOpen,
  });

  return (
    <section
      className="grid gap-3 rounded-md border p-3"
      aria-label={file.path}
    >
      <div className="flex flex-wrap items-center gap-2">
        <KeyIcon className="text-muted-foreground size-4" />
        <code className="font-mono text-sm font-medium break-all">
          {file.path}
        </code>
        <Badge variant="outline">{file.format}</Badge>
        {file.partiallyEncrypted && (
          <Badge variant="secondary">{t("secrets.partial")}</Badge>
        )}
        {!file.decryptable && (
          <Badge variant="destructive">{t("secrets.notDecryptable")}</Badge>
        )}
      </div>
      <dl className="grid gap-x-6 gap-y-1 text-sm sm:grid-cols-[auto_1fr]">
        <dt className="text-muted-foreground">{t("secrets.recipients")}</dt>
        <dd className="flex flex-wrap gap-1">
          {file.recipients.map((recipient) => (
            <Badge
              key={recipient.recipient}
              variant={
                recipient.kind === "Unknown" || recipient.kind === "RemovedRecovery" ? "destructive" : "secondary"
              }
              title={recipient.recipient}
            >
              {recipient.kind === "Unknown"
                ? recipient.name
                  ? t("secrets.otherEnvironmentKey", { name: recipient.name })
                  : t("secrets.unknownKey", {
                      key: shortRecipient(recipient.recipient),
                    })
                : t(`secrets.keyKind.${recipient.kind}`, {
                    name: recipient.name,
                  })}
            </Badge>
          ))}
        </dd>
        {file.selectors.length > 0 && (
          <>
            <dt className="text-muted-foreground">{t("secrets.selectors")}</dt>
            <dd className="font-mono break-all">{file.selectors.join(", ")}</dd>
          </>
        )}
        {file.macOnlyEncrypted && (
          <>
            <dt className="text-muted-foreground">{t("secrets.mac")}</dt>
            <dd>{t("secrets.macOnlyEncrypted")}</dd>
          </>
        )}
        {file.lastCommit && (
          <>
            <dt className="text-muted-foreground">
              {t("secrets.lastChanged")}
            </dt>
            <dd>
              <code className="font-mono">
                {shortCommit(file.lastCommit.commit)}
              </code>{" "}
              <span className="text-muted-foreground">
                {file.lastCommit.authorName},{" "}
                {formatDateTime(file.lastCommit.when, i18n.resolvedLanguage)}
              </span>
            </dd>
          </>
        )}
      </dl>
      {canReveal && file.decryptable && (
        <div className="flex flex-wrap items-center gap-2">
          {olderOpen && (
            <Select
              value={commit}
              onValueChange={(value) => value !== "" && setCommit(value)}
            >
              <SelectTrigger
                className="min-w-56"
                aria-label={t("secrets.commit")}
              >
                <SelectValue />
              </SelectTrigger>
              <SelectContent>
                <SelectItem value="head">{t("secrets.head")}</SelectItem>
                {history.data?.map((entry) => (
                  <SelectItem key={entry.commit} value={entry.commit}>
                    {shortCommit(entry.commit)} ·{" "}
                    {formatDateTime(entry.when, i18n.resolvedLanguage)} ·{" "}
                    {entry.subject}
                  </SelectItem>
                ))}
              </SelectContent>
            </Select>
          )}
          <Button
            variant="outline"
            disabled={busy}
            onClick={() => onReveal(commit === "head" ? undefined : commit)}
          >
            {busy ? (
              <Loader2Icon data-icon="inline-start" className="animate-spin" />
            ) : (
              <LockOpenIcon data-icon="inline-start" />
            )}
            {t("secrets.reveal")}
          </Button>
          {!olderOpen && (
            <Button variant="ghost" onClick={() => setOlderOpen(true)}>
              {t("secrets.older")}
            </Button>
          )}
        </div>
      )}
    </section>
  );
}


import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useCallback, useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { hasStatus } from "@/api/client";
import { stackSecretHistoryQuery, stackSecretsQuery } from "@/api/queries";
import { useEditSecretMutation, useRevealSecretMutation } from "@/api/secrets";
import { ConfirmIdentityDialog } from "@/components/confirm-identity-dialog";
import { CopyButton } from "@/components/copy-button";
import { ErrorText } from "@/components/form-messages";
import {
  DownloadIcon,
  KeyIcon,
  Loader2Icon,
  LockIcon,
  LockOpenIcon,
  PencilIcon,
} from "@/components/icons";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import {
  Card,
  CardContent,
  CardDescription,
  CardHeader,
  CardTitle,
} from "@/components/ui/card";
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
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@/components/ui/select";
import {
  CONFIRMATION_REUSE_MS,
  REVEAL_IDLE_MS,
  type RevealedSecret,
  type SecretEditResult,
  type StackSecretFile,
  decodeContent,
  encodeContent,
  fileName,
  isEditable,
  lineDiff,
  mask,
  segments,
  shortRecipient,
} from "@/features/secrets/model";
import {
  type Stack,
  describeError,
  shortCommit,
} from "@/features/stacks/model";
import { formatDateTime } from "@/lib/format";
import { cn } from "@/lib/utils";
import { deploymentLink } from "@/features/navigation/paths";
import { useEnvironmentSlug } from "@/components/navigation/use-environment-slug";

const textAreaClass =
  "border-input bg-background focus-visible:border-ring focus-visible:ring-ring/50 min-h-64 w-full rounded-md border px-3 py-2 font-mono text-sm shadow-xs outline-none focus-visible:ring-[3px]";

/** What is on screen: one file's plain text, and whether it is being edited. Plain text lives only here. */
interface Opened {
  file: StackSecretFile;
  revealed: RevealedSecret;
  text: string;
  editing: boolean;
}

/**
 * The stack's sops files (ADR-0020): who each is encrypted for, and for those who may deploy the stack, reveal at any
 * commit of its history, download, and edit, which the aggregator encrypts, commits and deploys. Revealing and editing
 * ask for a fresh identity confirmation, reused for a few minutes.
 */
export function StackSecretsCard({ stack }: { stack: Stack }) {
  const { t } = useTranslation();
  const secrets = useQuery(stackSecretsQuery(stack.id));
  const reveal = useRevealSecretMutation(stack.id);
  const confirmation = useRef<{ token: string; at: number }>(undefined);
  const [pending, setPending] = useState<(token: string) => void>();
  const [opened, setOpened] = useState<Opened>();

  /** Runs `action` with a valid confirmation, asking for one first when there is none or it is about to expire. */
  const withConfirmation = useCallback((action: (token: string) => void) => {
    const current = confirmation.current;
    if (current && Date.now() - current.at < CONFIRMATION_REUSE_MS) {
      action(current.token);
    } else {
      setPending(() => action);
    }
  }, []);

  const open = (
    file: StackSecretFile,
    commit: string | undefined,
    ignoreMac: boolean,
  ) =>
    withConfirmation((token) =>
      reveal.mutate(
        { path: file.path, commit, ignoreMac, confirmation: token },
        {
          onSuccess: (revealed) =>
            setOpened({
              file,
              revealed,
              text: decodeContent(revealed.content),
              editing: false,
            }),
        },
      ),
    );

  const close = useCallback(() => {
    setOpened(undefined);
    reveal.reset();
  }, [reveal]);

  const list = secrets.data;
  const files = list?.files ?? [];
  const revealError = reveal.error ? describeError(reveal.error) : undefined;
  const macMismatch =
    hasStatus(reveal.error, 422) && reveal.variables?.ignoreMac === false;

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("secrets.title")}</CardTitle>
        <CardDescription>{t("secrets.description")}</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4">
        {secrets.isPending && (
          <p className="text-muted-foreground text-sm">
            {t("secrets.loading")}
          </p>
        )}
        {secrets.isError && <ErrorText>{t("secrets.loadFailed")}</ErrorText>}
        {list && files.length === 0 && (
          <p className="text-muted-foreground text-sm">{t("secrets.empty")}</p>
        )}
        {files.map((file) => (
          <SecretFileItem
            key={file.path}
            stackId={stack.id}
            file={file}
            canReveal={list?.canReveal ?? false}
            busy={reveal.isPending && reveal.variables?.path === file.path}
            onReveal={(commit) => open(file, commit, false)}
          />
        ))}
        {revealError && (
          <div className="grid gap-2">
            <ErrorText>
              {t(revealError.key)}
              {revealError.detail ? ` ${revealError.detail}` : ""}
            </ErrorText>
            {macMismatch && reveal.variables && (
              <div>
                <Button
                  variant="outline"
                  size="sm"
                  onClick={() => {
                    const file = files.find(
                      (f) => f.path === reveal.variables?.path,
                    );
                    if (file)
                      open(file, reveal.variables?.commit ?? undefined, true);
                  }}
                >
                  {t("secrets.revealUnverified")}
                </Button>
              </div>
            )}
          </div>
        )}
        {list && list.canReveal && !list.canEdit && list.editUnavailable && (
          <p className="text-muted-foreground text-sm">
            {list.editUnavailable}
          </p>
        )}
      </CardContent>

      <ConfirmIdentityDialog
        open={pending !== undefined}
        description={t("secrets.confirm")}
        onOpenChange={(next) => !next && setPending(undefined)}
        onConfirmed={(token) => {
          confirmation.current = { token, at: Date.now() };
          const action = pending;
          setPending(undefined);
          action?.(token);
        }}
      />

      {opened && !opened.editing && (
        <SecretViewerDialog
          opened={opened}
          canEdit={
            (list?.canEdit ?? false) &&
            isEditable(opened.file.format, opened.text) &&
            opened.revealed.commit === list?.head
          }
          onEdit={() => setOpened({ ...opened, editing: true })}
          onClose={close}
        />
      )}
      {opened?.editing && (
        <SecretEditorDialog
          stackId={stack.id}
          stackName={stack.name}
          opened={opened}
          withConfirmation={withConfirmation}
          onClose={close}
        />
      )}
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

/** Hides the plain text after a while without input on the page, and when the browser tab is left. */
function useIdleClose(onClose: () => void) {
  useEffect(() => {
    let timer = setTimeout(onClose, REVEAL_IDLE_MS);
    const restart = () => {
      clearTimeout(timer);
      timer = setTimeout(onClose, REVEAL_IDLE_MS);
    };
    const hidden = () => document.visibilityState === "hidden" && onClose();
    window.addEventListener("keydown", restart);
    window.addEventListener("pointerdown", restart);
    window.addEventListener("pointermove", restart);
    document.addEventListener("visibilitychange", hidden);
    return () => {
      clearTimeout(timer);
      window.removeEventListener("keydown", restart);
      window.removeEventListener("pointerdown", restart);
      window.removeEventListener("pointermove", restart);
      document.removeEventListener("visibilitychange", hidden);
    };
  }, [onClose]);
}

function SecretViewerDialog({
  opened,
  canEdit,
  onEdit,
  onClose,
}: {
  opened: Opened;
  canEdit: boolean;
  onEdit: () => void;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const [shown, setShown] = useState(false);
  const { file, revealed, text } = opened;
  useIdleClose(onClose);
  const parts = segments(text, revealed.encryptedValues);
  const plainInGit = file.partiallyEncrypted;

  const download = () => {
    const url = URL.createObjectURL(
      new Blob([text], { type: "application/octet-stream" }),
    );
    const link = document.createElement("a");
    link.href = url;
    link.download = fileName(file.path);
    link.click();
    URL.revokeObjectURL(url);
  };

  return (
    <Dialog open onOpenChange={(next) => !next && onClose()}>
      <DialogContent className="sm:max-w-3xl">
        <DialogHeader>
          <DialogTitle className="font-mono break-all">{file.path}</DialogTitle>
          <DialogDescription>
            {t("secrets.viewer.at", { commit: shortCommit(revealed.commit) })}
            {plainInGit ? ` ${t("secrets.viewer.plainInGit")}` : ""}
          </DialogDescription>
        </DialogHeader>
        {revealed.unverified && (
          <ErrorText>{t("secrets.viewer.unverified")}</ErrorText>
        )}
        <pre className="bg-muted max-h-[60vh] overflow-auto rounded-md p-3 font-mono text-sm whitespace-pre-wrap break-all">
          {parts.map((part, index) =>
            part.secret ? (
              <span key={index} className="rounded bg-amber-500/15">
                {shown ? part.text : mask(part.text)}
              </span>
            ) : (
              <span key={index}>{part.text}</span>
            ),
          )}
        </pre>
        <DialogFooter className="flex-wrap gap-2">
          <Button variant="outline" onClick={() => setShown(!shown)}>
            {shown ? (
              <LockIcon data-icon="inline-start" />
            ) : (
              <LockOpenIcon data-icon="inline-start" />
            )}
            {shown ? t("secrets.viewer.hide") : t("secrets.viewer.show")}
          </Button>
          <CopyButton
            text={text}
            label={t("secrets.viewer.copy")}
            size="default"
          />
          <Button variant="outline" onClick={download}>
            <DownloadIcon data-icon="inline-start" />
            {t("secrets.viewer.download")}
          </Button>
          {canEdit && (
            <Button onClick={onEdit}>
              <PencilIcon data-icon="inline-start" />
              {t("secrets.viewer.edit")}
            </Button>
          )}
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

function SecretEditorDialog({
  stackId,
  stackName,
  opened,
  withConfirmation,
  onClose,
}: {
  stackId: string;
  stackName: string;
  opened: Opened;
  withConfirmation: (action: (token: string) => void) => void;
  onClose: () => void;
}) {
  const { t } = useTranslation();
  const edit = useEditSecretMutation(stackId);
  const { file, revealed } = opened;
  const [text, setText] = useState(opened.text);
  const [message, setMessage] = useState("");
  const [review, setReview] = useState<SecretEditResult>();
  const [allowPlain, setAllowPlain] = useState(false);
  const [shown, setShown] = useState(false);
  const env = useEnvironmentSlug();
  const [done, setDone] = useState<SecretEditResult>();
  useIdleClose(onClose);
  const error = edit.error ? describeError(edit.error) : undefined;
  const plainValues = review
    ? [...review.becomingPlain, ...review.newPlain]
    : [];

  const send = (dryRun: boolean) =>
    withConfirmation((token) =>
      edit.mutate(
        {
          path: file.path,
          baseCommit: revealed.commit,
          content: encodeContent(text),
          message: message.trim() || null,
          allowPlainValues: allowPlain,
          ignoreMac: revealed.unverified,
          dryRun,
          confirmation: token,
        },
        {
          onSuccess: (result) => (dryRun ? setReview(result) : setDone(result)),
        },
      ),
    );

  const change = (next: string) => {
    setText(next);
    setReview(undefined);
    setAllowPlain(false);
  };

  return (
    <Dialog open onOpenChange={(next) => !next && onClose()}>
      <DialogContent className="sm:max-w-3xl">
        <DialogHeader>
          <DialogTitle className="font-mono break-all">
            {t("secrets.editor.title", { path: file.path })}
          </DialogTitle>
          <DialogDescription>
            {t("secrets.editor.description")}
          </DialogDescription>
        </DialogHeader>

        {done ? (
          <div className="grid gap-2 text-sm">
            <p>
              {t("secrets.editor.committed", {
                commit: shortCommit(done.commit ?? ""),
              })}
            </p>
            {done.deploymentNumber != null && (
              <Link {...deploymentLink(env, stackName, done.deploymentNumber)} className="underline">
                {t("secrets.editor.deployment")}
              </Link>
            )}
          </div>
        ) : review ? (
          <div className="grid gap-3">
            <div className="flex items-center justify-between gap-2">
              <h3 className="text-sm font-medium">
                {t("secrets.editor.review")}
              </h3>
              <Button
                variant="ghost"
                size="sm"
                onClick={() => setShown(!shown)}
              >
                {shown ? t("secrets.viewer.hide") : t("secrets.viewer.show")}
              </Button>
            </div>
            <pre className="bg-muted max-h-[45vh] overflow-auto rounded-md p-3 font-mono text-sm whitespace-pre-wrap break-all">
              {lineDiff(
                { text: opened.text, ranges: revealed.encryptedValues },
                { text, ranges: review.encryptedValues },
              ).map((line, index) => (
                <div
                  key={index}
                  className={cn(
                    line.kind === "added" && "bg-emerald-500/15",
                    line.kind === "removed" && "bg-red-500/15",
                  )}
                >
                  {line.kind === "added"
                    ? "+ "
                    : line.kind === "removed"
                      ? "- "
                      : "  "}
                  {line.parts.map((part, at) =>
                    part.secret ? (
                      <span key={at} className="rounded bg-amber-500/15">
                        {shown ? part.text : mask(part.text)}
                      </span>
                    ) : (
                      <span key={at}>{part.text}</span>
                    ),
                  )}
                </div>
              ))}
            </pre>
            {review.recipientsBefore.join() !==
              review.recipientsAfter.join() && (
              <p className="text-sm">
                {t("secrets.editor.recipients", {
                  before:
                    review.recipientsBefore.map(shortRecipient).join(", ") ||
                    "—",
                  after:
                    review.recipientsAfter.map(shortRecipient).join(", ") ||
                    "—",
                })}
              </p>
            )}
            {plainValues.length > 0 && (
              <div className="grid gap-2 rounded-md border border-amber-500/50 p-3 text-sm">
                {review.becomingPlain.length > 0 && (
                  <p>
                    {t("secrets.editor.becomingPlain", {
                      values: review.becomingPlain.join(", "),
                    })}
                  </p>
                )}
                {review.newPlain.length > 0 && (
                  <p>
                    {t("secrets.editor.newPlain", {
                      values: review.newPlain.join(", "),
                    })}
                  </p>
                )}
                <Label className="flex items-center gap-2 font-normal">
                  <Checkbox
                    checked={allowPlain}
                    onCheckedChange={(checked) =>
                      setAllowPlain(checked === true)
                    }
                  />
                  {t("secrets.editor.allowPlain")}
                </Label>
              </div>
            )}
          </div>
        ) : (
          <div className="grid gap-3">
            {revealed.unverified && (
              <ErrorText>{t("secrets.editor.unverified")}</ErrorText>
            )}
            <textarea
              aria-label={file.path}
              className={textAreaClass}
              spellCheck={false}
              autoComplete="off"
              value={text}
              onChange={(event) => change(event.target.value)}
            />
            <div className="grid gap-2">
              <Label htmlFor="secret-commit-message">
                {t("secrets.editor.message")}
              </Label>
              <Input
                id="secret-commit-message"
                placeholder={`secrets: edit ${file.path}`}
                maxLength={1000}
                value={message}
                onChange={(event) => setMessage(event.target.value)}
              />
            </div>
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
            <Button onClick={onClose}>{t("secrets.editor.close")}</Button>
          ) : review ? (
            <>
              <Button variant="outline" onClick={() => setReview(undefined)}>
                {t("secrets.editor.back")}
              </Button>
              <Button
                disabled={
                  edit.isPending || (plainValues.length > 0 && !allowPlain)
                }
                onClick={() => send(false)}
              >
                {edit.isPending && (
                  <Loader2Icon
                    data-icon="inline-start"
                    className="animate-spin"
                  />
                )}
                {t("secrets.editor.commit")}
              </Button>
            </>
          ) : (
            <>
              <Button variant="outline" onClick={onClose}>
                {t("secrets.editor.cancel")}
              </Button>
              <Button
                disabled={edit.isPending || text === opened.text}
                onClick={() => send(true)}
              >
                {edit.isPending && (
                  <Loader2Icon
                    data-icon="inline-start"
                    className="animate-spin"
                  />
                )}
                {t("secrets.editor.toReview")}
              </Button>
            </>
          )}
        </DialogFooter>
      </DialogContent>
    </Dialog>
  );
}

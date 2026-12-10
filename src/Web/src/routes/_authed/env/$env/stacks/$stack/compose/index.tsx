import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { Link, createFileRoute } from "@tanstack/react-router";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { stackFileContentQuery, stackFilesQuery, stackQuery } from "@/api/queries";
import { CodeView, type FileLink, FileKindPill, type FileMark, FileTree, formatSize } from "@/components/compose/compose-files";
import { useComposeDraft } from "@/components/compose/draft-context";
import { LazyCodeEditor } from "@/components/compose/lazy-code-editor";
import { NewFileDialog } from "@/components/compose/new-file-dialog";
import { ReviewEditDialog } from "@/components/compose/review-edit-dialog";
import { ErrorText } from "@/components/form-messages";
import {
  ArrowRightIcon,
  FilePlusIcon,
  Loader2Icon,
  LockOpenIcon,
  PencilIcon,
  ReviewIcon,
  TrashIcon,
  UndoIcon,
  WarningIcon,
} from "@/components/icons";
import { StatePill } from "@/components/layout/state-pill";
import { useSecretReveal } from "@/components/secrets/secret-reveal";
import { Button } from "@/components/ui/button";
import { Card } from "@/components/ui/card";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { type Draft, draftChanges, draftState, filesWithDraft } from "@/features/compose/draft";
import {
  type LineNote,
  type StackFile,
  type StackFileTree,
  codeLanguage,
  composeLineNotes,
  defaultFile,
  fileTree,
  filesUnder,
} from "@/features/compose/model";
import { describeError, shortCommit } from "@/features/stacks/model";
import { formatDateTime } from "@/lib/format";

const searchSchema = z.object({
  path: z.string().optional().catch(undefined),
  commit: z
    .string()
    .regex(/^[0-9a-f]{7,64}$/)
    .optional()
    .catch(undefined),
});

export const Route = createFileRoute("/_authed/env/$env/stacks/$stack/compose/")({
  validateSearch: searchSchema,
  component: ComposeFiles,
});

/**
 * The stack directory's files in git at the deployed commit (or the branch head), as the agent writes them on the
 * host: a tree on the left, the open file on the right; one column on phones. Sops files open through the secrets'
 * reveal; files the forest filter should have encrypted are not shown. At the branch head, those who may deploy the
 * stack edit, create and delete text files in a draft, review it and commit it (ADR-0028).
 */
function ComposeFiles() {
  const { t } = useTranslation();
  const { stackId } = Route.useRouteContext();
  const { env, stack: name } = Route.useParams();
  const search = Route.useSearch();
  const navigate = Route.useNavigate();
  const { data: stack } = useSuspenseQuery(stackQuery(stackId));
  const tree = useQuery(stackFilesQuery(stackId, search.commit));
  const { draft, set } = useComposeDraft();
  const [creating, setCreating] = useState(false);
  const [reviewing, setReviewing] = useState<Draft>();

  if (tree.isPending) return <p className="text-muted-foreground text-sm">{t("compose.files.loading")}</p>;
  if (tree.isError) {
    const error = describeError(tree.error);
    return (
      <ErrorText>
        {t("compose.files.loadFailed")}
        {error.detail ? ` ${error.detail}` : ""}
      </ErrorText>
    );
  }

  const data = tree.data;
  // Edits are made on the branch head, the commit they will go on.
  const editable = data.editing.canEdit && data.commit === data.head;
  const files = editable ? filesWithDraft(data.files, data.directory, draft) : data.files;
  const selected = search.path && files.some((f) => f.path === search.path) ? search.path : defaultFile(data);
  const file = files.find((f) => f.path === selected);
  const changes = draftChanges(draft);
  const mark: FileMark | undefined = editable ? (path) => draftState(draft, path) : undefined;
  const base = draft?.base ?? data.head;
  const pinned = search.commit !== undefined;
  const link: FileLink = (path) => ({
    to: "/env/$env/stacks/$stack/compose",
    params: { env, stack: name },
    search: { path, ...(pinned ? { commit: data.commit } : {}) },
  });
  const choices = commitChoices(data);

  return (
    <div className="grid min-w-0 gap-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <p className="text-muted-foreground min-w-0 text-[13px]">
          {t(data.commit === data.deployedCommit ? "compose.files.atDeployed" : data.commit === data.head ? "compose.files.atHead" : "compose.files.atCommit", {
            commit: shortCommit(data.commit),
          })}
          {data.subject ? <span className="text-foreground"> · {data.subject}</span> : null}
          <span> · {t("compose.files.directory")} </span>
          <span className="font-mono">{data.directory ? `${data.directory}/` : "./"}</span>
        </p>
        {choices.length > 1 && (
          <Select
            value={data.commit}
            onValueChange={(value) => {
              if (value === "" || value === data.commit) return;
              void navigate({ search: { path: selected, commit: value === data.deployedCommit ? undefined : value } });
            }}
          >
            <SelectTrigger className="min-w-52" aria-label={t("compose.files.commit")}>
              <SelectValue />
            </SelectTrigger>
            <SelectContent>
              {choices.map((choice) => (
                <SelectItem key={choice.commit} value={choice.commit}>
                  {t(`compose.files.choice.${choice.label}`, { commit: shortCommit(choice.commit) })}
                </SelectItem>
              ))}
            </SelectContent>
          </Select>
        )}
      </div>

      {data.deployedCommit === null && (
        <p className="text-muted-foreground rounded-md border border-dashed p-3 text-sm">{t("compose.files.neverDeployed")}</p>
      )}
      {Number(data.commitsAhead ?? 0) > 0 && data.commit === data.deployedCommit && (
        <div className="border-warn/50 bg-warn/[0.07] flex flex-wrap items-center gap-x-3 gap-y-2 rounded-md border p-3 text-sm">
          <WarningIcon className="text-warn size-4 shrink-0" />
          <span className="min-w-0 flex-1">
            {t("compose.files.ahead", { count: Number(data.commitsAhead ?? 0), more: data.moreAhead ? "+" : "" })}
          </span>
          <Link to="/env/$env/stacks/$stack/compose/changes" params={{ env, stack: name }} className="text-primary inline-flex items-center gap-1 font-semibold">
            {t("compose.files.seeChanges")}
            <ArrowRightIcon className="size-4" />
          </Link>
        </div>
      )}
      {data.editing.canEdit && !editable && (
        <div className="bg-card flex flex-wrap items-center gap-x-3 gap-y-2 rounded-md border p-3 text-sm">
          <PencilIcon className="text-muted-foreground size-4 shrink-0" />
          <span className="min-w-0 flex-1">{t("compose.edit.atHeadOnly")}</span>
          <Link
            to="/env/$env/stacks/$stack/compose"
            params={{ env, stack: name }}
            search={{ path: selected, commit: data.head }}
            className="text-primary inline-flex items-center gap-1 font-semibold"
          >
            {t("compose.edit.openHead")}
            <ArrowRightIcon className="size-4" />
          </Link>
        </div>
      )}
      {!data.editing.canEdit && data.editing.unavailable && (
        <p className="text-muted-foreground text-sm">{t("compose.edit.unavailable", { reason: data.editing.unavailable })}</p>
      )}
      {editable && changes.length > 0 && (
        <div className="border-primary/45 bg-primary/[0.07] flex flex-wrap items-center gap-x-3 gap-y-2 rounded-md border p-3 text-sm">
          <PencilIcon className="text-primary size-4 shrink-0" />
          <span className="min-w-0 flex-1">
            {t("compose.edit.draft", { count: changes.length })}
            {draft && draft.base !== data.head && (
              <span className="text-muted-foreground"> {t("compose.edit.moved", { base: shortCommit(draft.base), head: shortCommit(data.head) })}</span>
            )}
          </span>
          <Button size="sm" onClick={() => setReviewing(draft)}>
            <ReviewIcon data-icon="inline-start" />
            {t("compose.edit.review.open")}
          </Button>
        </div>
      )}
      {data.skipped.length > 0 && (
        <p className="text-muted-foreground text-sm">{t("compose.files.skipped", { paths: data.skipped.join(", ") })}</p>
      )}

      <div className="@container grid min-w-0">
        <div className="grid min-w-0 items-start gap-4 @3xl:grid-cols-[15rem_minmax(0,1fr)]">
          <Card className="min-w-0 gap-1 p-2 @max-3xl:hidden">
            <FileTree root={fileTree(files)} selected={selected} link={link} mark={mark} />
            {editable && <NewFileButton onClick={() => setCreating(true)} />}
          </Card>
          <details className="bg-card rounded-[14px] border p-2 @3xl:hidden">
            <summary className="cursor-pointer px-2 py-1 text-sm font-semibold">
              {t("compose.files.tree", { count: files.length })}
            </summary>
            <div className="grid gap-1 pt-2">
              <FileTree root={fileTree(files)} selected={selected} link={link} mark={mark} />
              {editable && <NewFileButton onClick={() => setCreating(true)} />}
            </div>
          </details>
          {file ? (
            <FileViewer
              key={`${data.commit}:${file.path}`}
              stack={stack}
              tree={data}
              file={file}
              link={link}
              editable={editable}
              base={base}
            />
          ) : (
            <p className="text-muted-foreground text-sm">{t("compose.files.empty")}</p>
          )}
        </div>
      </div>
      {creating && (
        <NewFileDialog
          open
          onOpenChange={setCreating}
          files={files}
          directory={data.directory}
          initial={selected?.includes("/") ? `${selected.slice(0, selected.lastIndexOf("/"))}/` : ""}
          onCreate={(path) => {
            set(base, path, null, "");
            setCreating(false);
            void navigate({ search: { path, commit: search.commit } });
          }}
        />
      )}
      {reviewing && (
        <ReviewEditDialog
          stack={stack}
          env={env}
          draft={reviewing}
          needsConfirmation={data.editing.needsConfirmation}
          onClose={() => setReviewing(undefined)}
        />
      )}
    </div>
  );
}

function NewFileButton({ onClick }: { onClick: () => void }) {
  const { t } = useTranslation();
  return (
    <Button variant="ghost" size="sm" className="justify-start" onClick={onClick}>
      <FilePlusIcon data-icon="inline-start" />
      {t("compose.edit.newFile.open")}
    </Button>
  );
}

/** The commits the picker offers: the deployed one, the branch head, and the shown one if it is neither. */
function commitChoices(tree: StackFileTree): { commit: string; label: "deployed" | "head" | "other" }[] {
  const choices: { commit: string; label: "deployed" | "head" | "other" }[] = [];
  if (tree.deployedCommit) choices.push({ commit: tree.deployedCommit, label: "deployed" });
  if (tree.head !== tree.deployedCommit) choices.push({ commit: tree.head, label: "head" });
  if (!choices.some((c) => c.commit === tree.commit)) choices.push({ commit: tree.commit, label: "other" });
  return choices;
}

function FileViewer({
  stack,
  tree,
  file,
  link,
  editable,
  base,
}: {
  stack: { id: string; name: string };
  tree: StackFileTree;
  file: StackFile;
  link: FileLink;
  /** The file may be edited here: the tree is at the branch head and the user may edit. */
  editable: boolean;
  /** The commit the draft's edits go on. */
  base: string;
}) {
  const { t, i18n } = useTranslation();
  const { draft, set, discard } = useComposeDraft();
  const inGit = tree.files.some((f) => f.path === file.path);
  const text = file.kind === "Text";
  const content = useQuery({ ...stackFileContentQuery(stack.id, file.path, tree.commit), enabled: text && inGit });
  const drafted = editable ? draft?.files[file.path] : undefined;
  const state = editable ? draftState(draft, file.path) : undefined;
  const [editing, setEditing] = useState(drafted !== undefined && drafted.content !== null);
  const isCompose = file.path === tree.composeFile;
  const notes = isCompose ? composeLineNotes(tree.compose) : undefined;
  const last = content.data?.lastCommit;

  const noteLink = (note: LineNote) => {
    if (!note.path) return undefined;
    const target = filesUnder(tree.files, note.path)[0];
    return target ? link(target.path) : undefined;
  };

  return (
    <section aria-label={file.path} className="grid min-w-0 gap-3">
      <div className="flex flex-wrap items-center gap-2">
        <code className="font-mono text-sm font-semibold wrap-anywhere">{file.path}</code>
        <FileKindPill kind={file.kind} />
        {isCompose && <StatePill tone="primary">{t("compose.files.composeFile")}</StatePill>}
        {file.isExecutable && <StatePill tone="idle">{t("compose.files.executable")}</StatePill>}
        {state && <StatePill tone={state === "deleted" ? "bad" : state === "added" ? "ok" : "warn"}>{t(`compose.edit.state.${state}`)}</StatePill>}
        <span className="text-muted-foreground text-xs">{formatSize(Number(file.size))}</span>
        {editable && text && (
          <div className="ml-auto flex flex-wrap gap-2">
            {state === undefined && !editing && (
              <Button variant="outline" size="sm" disabled={inGit && content.data?.text == null} onClick={() => setEditing(true)}>
                <PencilIcon data-icon="inline-start" />
                {t("compose.edit.edit")}
              </Button>
            )}
            {state !== undefined && (
              <Button
                variant="outline"
                size="sm"
                onClick={() => {
                  discard(file.path);
                  setEditing(false);
                }}
              >
                <UndoIcon data-icon="inline-start" />
                {t(state === "added" ? "compose.edit.discardNew" : state === "deleted" ? "compose.edit.restore" : "compose.edit.discard")}
              </Button>
            )}
            {inGit && state !== "deleted" && file.path !== tree.composeFile && content.data?.text != null && (
              <Button
                variant="outline"
                size="sm"
                onClick={() => {
                  set(base, file.path, content.data?.text ?? null, null);
                  setEditing(false);
                }}
              >
                <TrashIcon data-icon="inline-start" />
                {t("compose.edit.delete")}
              </Button>
            )}
          </div>
        )}
      </div>
      {last && (
        <p className="text-muted-foreground text-xs">
          {t("compose.files.lastChanged", {
            commit: shortCommit(last.commit),
            author: last.authorName,
            when: formatDateTime(last.when, i18n.resolvedLanguage),
          })}{" "}
          <span className="text-foreground">{last.subject}</span>
        </p>
      )}
      {isCompose && tree.compose?.merged && <p className="text-muted-foreground text-xs">{t("compose.files.merged")}</p>}

      {text && inGit && content.isPending && <p className="text-muted-foreground text-sm">{t("compose.files.loadingFile")}</p>}
      {text && inGit && content.isError && <ErrorText>{t("compose.files.fileFailed")}</ErrorText>}
      {state === "deleted" && (
        <p className="border-bad/50 bg-bad/[0.07] rounded-md border p-3 text-sm">{t("compose.edit.deleted")}</p>
      )}
      {text && state !== "deleted" && editing && (inGit ? content.data?.text != null : true) ? (
        <LazyCodeEditor
          ariaLabel={file.path}
          language={codeLanguage(file.path)}
          autoFocus
          value={drafted?.content ?? content.data?.text ?? ""}
          onChange={(next) => set(base, file.path, inGit ? (content.data?.text ?? "") : null, next)}
        />
      ) : (
        text &&
        state !== "deleted" &&
        content.data?.text != null && <CodeView text={content.data.text} language={codeLanguage(file.path)} notes={notes} noteLink={noteLink} />
      )}
      {file.kind === "Encrypted" && <EncryptedFile stack={stack} tree={tree} file={file} />}
      {file.kind === "Unencrypted" && (
        <p className="border-bad/50 bg-bad/[0.07] rounded-md border p-3 text-sm">{t("compose.files.unencrypted")}</p>
      )}
      {file.kind === "Binary" && <p className="text-muted-foreground rounded-md border border-dashed p-3 text-sm">{t("compose.files.binary")}</p>}
      {file.kind === "TooLarge" && <p className="text-muted-foreground rounded-md border border-dashed p-3 text-sm">{t("compose.files.tooLarge")}</p>}
    </section>
  );
}

/** A sops file: who may reveal it does so here, through the same flow as on the Secrets tab. */
function EncryptedFile({ stack, tree, file }: { stack: { id: string; name: string }; tree: StackFileTree; file: StackFile }) {
  const { t } = useTranslation();
  const secrets = useSecretReveal(stack);
  const secret = secrets.list?.files.find((f) => f.path === file.repositoryPath);
  const canReveal = (secrets.list?.canReveal ?? false) && secret !== undefined && secret.decryptable;
  const busy = secrets.busyPath === file.repositoryPath;

  return (
    <div className="grid gap-3 rounded-md border border-dashed p-4 text-sm">
      <p>{t("compose.files.encrypted")}</p>
      {secrets.list && secret && !secret.decryptable && <p className="text-muted-foreground">{t("compose.files.notDecryptable")}</p>}
      {canReveal && secret && (
        <div>
          <Button variant="outline" disabled={busy} onClick={() => secrets.open(secret, tree.commit === secrets.list?.head ? undefined : tree.commit)}>
            {busy ? <Loader2Icon data-icon="inline-start" className="animate-spin" /> : <LockOpenIcon data-icon="inline-start" />}
            {t("compose.files.reveal")}
          </Button>
        </div>
      )}
      {secrets.list && !secrets.list.canReveal && <p className="text-muted-foreground">{t("compose.files.cannotReveal")}</p>}
      {secrets.error}
      {secrets.dialogs}
    </div>
  );
}

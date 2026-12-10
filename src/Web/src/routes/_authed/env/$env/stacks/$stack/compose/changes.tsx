import { useQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { stackFileChangesQuery } from "@/api/queries";
import { EffectsCard, FileDiff } from "@/components/compose/compose-diff";
import { ErrorText } from "@/components/form-messages";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import type { StackChanges } from "@/features/compose/model";
import { describeError, shortCommit } from "@/features/stacks/model";
import { formatDateTime } from "@/lib/format";

export const Route = createFileRoute("/_authed/env/$env/stacks/$stack/compose/changes")({
  component: ComposeChanges,
});


/**
 * What deploying the branch head would change: the commits since the deployed one, what compose would do to each
 * service (an estimate from the files as written), and the diff of every changed file in the stack directory.
 */
function ComposeChanges() {
  const { t } = useTranslation();
  const { stackId } = Route.useRouteContext();
  const changes = useQuery(stackFileChangesQuery(stackId));

  if (changes.isPending) return <p className="text-muted-foreground text-sm">{t("compose.changes.loading")}</p>;
  if (changes.isError) {
    const error = describeError(changes.error);
    return (
      <ErrorText>
        {t("compose.changes.loadFailed")}
        {error.detail ? ` ${error.detail}` : ""}
      </ErrorText>
    );
  }

  const data = changes.data;
  if (data.files.length === 0 && data.commits.length === 0) {
    return (
      <p className="text-muted-foreground rounded-md border border-dashed p-4 text-sm">
        {data.from ? t("compose.changes.none", { commit: shortCommit(data.from) }) : t("compose.changes.neverDeployed")}
      </p>
    );
  }

  return (
    <div className="grid min-w-0 gap-4">
      <p className="text-muted-foreground text-[13px]">
        {data.from
          ? t("compose.changes.range", { from: shortCommit(data.from), to: shortCommit(data.to) })
          : t("compose.changes.firstDeployment", { to: shortCommit(data.to) })}
      </p>
      <div className="grid min-w-0 items-start gap-4 lg:grid-cols-[minmax(0,1fr)_minmax(0,1fr)]">
        <CommitsCard changes={data} />
        <EffectsCard changes={data} />
      </div>
      <div className="grid min-w-0 gap-3">
        <h2 className="text-sm font-semibold">{t("compose.changes.files", { count: data.files.length })}</h2>
        {data.files.length === 0 && <p className="text-muted-foreground text-sm">{t("compose.changes.noFiles")}</p>}
        {data.files.map((file) => (
          <FileDiff key={file.path} file={file} />
        ))}
      </div>
    </div>
  );
}

function CommitsCard({ changes }: { changes: StackChanges }) {
  const { t, i18n } = useTranslation();
  return (
    <Card className="min-w-0">
      <CardHeader>
        <CardTitle>{t("compose.changes.commits", { count: changes.commits.length, more: changes.moreCommits ? "+" : "" })}</CardTitle>
      </CardHeader>
      <CardContent>
        <ul className="grid gap-2 text-sm">
          {changes.commits.map((commit) => (
            <li key={commit.commit} className="grid min-w-0 gap-0.5">
              <span className="wrap-break-word">{commit.subject}</span>
              <span className="text-muted-foreground text-xs">
                <code className="font-mono">{shortCommit(commit.commit)}</code> · {commit.authorName} · {formatDateTime(commit.when, i18n.resolvedLanguage)}
              </span>
            </li>
          ))}
        </ul>
        {changes.moreCommits && <p className="text-muted-foreground mt-2 text-xs">{t("compose.changes.moreCommits")}</p>}
      </CardContent>
    </Card>
  );
}


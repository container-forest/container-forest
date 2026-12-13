import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { type ErrorComponentProps, Link, createFileRoute, notFound, useNavigate } from "@tanstack/react-router";
import { useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { hasStatus } from "@/api/client";
import { deploymentIdByNumberQuery, deploymentQuery, environmentsQuery, stackQuery } from "@/api/queries";
import { useApproveCommitMutation, useRollbackStackMutation } from "@/api/stacks";
import { ConfirmAction } from "@/components/confirm-action";
import { ErrorText } from "@/components/form-messages";
import { Loader2Icon, PlayIcon, UndoIcon } from "@/components/icons";
import { DocumentTitle } from "@/components/layout/document-title";
import { PageHeader } from "@/components/layout/page-header";
import { useOriginBack } from "@/components/navigation/back-link";
import { Breadcrumbs } from "@/components/layout/breadcrumbs";
import { StatePill } from "@/components/layout/state-pill";
import { Switch } from "@/components/ui/switch";
import { DeploymentStatusBadge } from "@/components/stacks/deployment-status-badge";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Label } from "@/components/ui/label";
import { fromSearchSchema } from "@/features/navigation/back";
import { deploymentLink, environmentLink, stackDeploymentsLink, stackLink } from "@/features/navigation/paths";
import { useEnvironmentSlug } from "@/components/navigation/use-environment-slug";
import {
  DEPLOYMENT_POLL_MS,
  type DeploymentDetails,
  type DeploymentLogLine,
  type Stack,
  canApproveCommit,
  canRollbackTo,
  deploymentStarter,
  describeError,
  durationSeconds,
  isFinished,
  shortCommit,
  splitDuration,
} from "@/features/stacks/model";
import { formatDateTime, formatShortDateTime } from "@/lib/format";
import { cn } from "@/lib/utils";
import { useLiveStatus } from "@/components/live/hub-provider";
import { pollingInterval } from "@/features/live/model";
import { deploymentTitleMark } from "@/features/navigation/document-title";

export const Route = createFileRoute("/_authed/env/$env/stacks/$stack/deployments/$number")({
  validateSearch: z.object({ from: fromSearchSchema }),
  loader: async ({ context, params }) => {
    const number = Number(params.number);
    if (!Number.isSafeInteger(number) || number <= 0) {
      throw notFound();
    }

    const deploymentId = await context.queryClient.ensureQueryData(deploymentIdByNumberQuery(context.stackId, number));
    await context.queryClient.ensureQueryData(deploymentQuery(deploymentId));
    return { deploymentId };
  },
  notFoundComponent: DeploymentNotFound,
  component: DeploymentScreen,
  errorComponent: DeploymentLoadError,
});

/** One deployment: its outcome and log, followed until it finishes. */
function DeploymentScreen() {
  const { t, i18n } = useTranslation();
  const { deploymentId } = Route.useLoaderData();
  const { env, stack: stackName } = Route.useParams();
  const live = useLiveStatus();
  const { data: deployment } = useSuspenseQuery({
    ...deploymentQuery(deploymentId),
    // Live updates report every step; polling only stands in while the connection is down.
    refetchInterval: (query) =>
      query.state.data && !isFinished(query.state.data.status) ? pollingInterval(live, DEPLOYMENT_POLL_MS) : false,
  });
  const stack = useQuery(stackQuery(deployment.stackId));
  const { from } = Route.useSearch();
  const back = useOriginBack(from, { env, stack: stackName });
  const environment = useQuery(environmentsQuery).data?.find((e) => e.slug === env);
  const language = i18n.resolvedLanguage;
  const seconds = durationSeconds(deployment, new Date());
  const starter = deploymentStarter(deployment.trigger, deployment.requestedBy, deployment.endorsement.signedBy);

  const actions = stack.data && (
    <>
      {canApproveCommit(deployment, stack.data) && <ApproveCommit deployment={deployment} stack={stack.data} />}
      {canRollbackTo(deployment, stack.data) && <Rollback deployment={deployment} stack={stack.data} />}
    </>
  );

  return (
    <div className="grid grid-cols-1 gap-6">
      <DocumentTitle parts={[`#${deployment.number}`]} mark={deploymentTitleMark(deployment.status)} />
      <PageHeader
        back={
          <Breadcrumbs
            back={back}
            items={[
              { label: environment?.name ?? env, link: environmentLink(env) },
              { label: stackName, link: stackLink(env, stackName) },
              { label: t("stack.tabs.deployments"), link: stackDeploymentsLink(env, stackName) },
              { label: formatShortDateTime(deployment.queuedAt, language) },
            ]}
          />
        }
        title={deployment.commitSubject ?? t("deployment.title", { date: formatDateTime(deployment.queuedAt, language) })}
        badges={<DeploymentStatusBadge status={deployment.status} />}
        meta={
          <>
            <span className="font-mono" title={deployment.commit ?? undefined}>
              {shortCommit(deployment.commit) ?? "—"}
            </span>
            {stack.data && <span>{stack.data.branch}</span>}
            <span>
              {[t(`stack.header.by.${deployment.trigger}`), deployment.requestedBy, seconds !== null && t("deployments.duration", splitDuration(seconds))]
                .filter(Boolean)
                .join(" · ")}
            </span>
            <span>#{deployment.number}</span>
          </>
        }
        actions={actions}
      />

      {deployment.error && (
        <p role="alert" className="text-destructive border-destructive/40 bg-destructive/5 rounded-lg border p-3 text-sm" lang="en">
          {deployment.error}
        </p>
      )}

      <div className="grid grid-cols-1 items-start gap-4 lg:grid-cols-[17.5rem_minmax(0,1fr)]">
        <Card>
          <CardContent>
            <dl className="grid grid-cols-[auto_minmax(0,1fr)] items-center gap-x-6 gap-y-2.5 text-[13px] [&>dd]:font-semibold">
              <dt className="text-muted-foreground">{t("deployment.facts.trigger")}</dt>
              <dd>
                {t(`deployments.trigger.${deployment.trigger}`)}
                {deployment.pullPolicy === "Always" && `, ${t("deployments.withPull")}`}
                {deployment.unchanged && `, ${t("deployments.unchanged")}`}
              </dd>
              {starter && (
                <>
                  <dt className="text-muted-foreground">{t("deployment.facts.startedBy")}</dt>
                  <dd title={starter.kind === "signer" ? t("deployments.who.signer") : undefined}>
                    {starter.kind === "aggregator" ? t("deployments.who.aggregator") : starter.name}
                  </dd>
                </>
              )}
              <dt className="text-muted-foreground">{t("deployments.columns.commit")}</dt>
              <dd className="font-mono break-all" title={deployment.commit ?? undefined}>
                {shortCommit(deployment.commit) ?? "—"}
              </dd>
              <dt className="text-muted-foreground">{t("deployment.queuedAt")}</dt>
              <dd title={formatDateTime(deployment.queuedAt, language)}>{formatShortDateTime(deployment.queuedAt, language)}</dd>
              <dt className="text-muted-foreground">{t("deployment.startedAt")}</dt>
              <dd>{deployment.startedAt ? formatShortDateTime(deployment.startedAt, language) : "—"}</dd>
              <dt className="text-muted-foreground">{t("deployment.finishedAt")}</dt>
              <dd>{deployment.finishedAt ? formatShortDateTime(deployment.finishedAt, language) : "—"}</dd>
              <dt className="text-muted-foreground">{t("deployments.columns.duration")}</dt>
              <dd>{seconds === null ? "—" : t("deployments.duration", splitDuration(seconds))}</dd>
              {deployment.endorsement.status !== "NotChecked" && <EndorsementRows deployment={deployment} />}
              {Number(deployment.number) > 1 && (
                <>
                  <dt className="text-muted-foreground">{t("deployment.facts.previous")}</dt>
                  <dd>
                    <Link {...deploymentLink(env, stackName, Number(deployment.number) - 1)} search={{ from }} className="text-primary hover:underline">
                      #{Number(deployment.number) - 1}
                    </Link>
                  </dd>
                </>
              )}
            </dl>
          </CardContent>
        </Card>

        <LogCard deployment={deployment} />
      </div>
    </div>
  );
}

/** Who endorsed the commit, with which key, or why nobody did (ADR-0011). */
function EndorsementRows({ deployment }: { deployment: DeploymentDetails }) {
  const { t } = useTranslation();
  const { status, problem, signedBy, keyFingerprint } = deployment.endorsement;

  return (
    <>
      <dt className="text-muted-foreground">{t("deployment.endorsement.label")}</dt>
      <dd>
        <StatePill tone={status === "Rejected" ? "bad" : status === "ApprovedUnsigned" ? "warn" : status === "AlreadyDeployed" ? "idle" : "ok"}>
          {t(`deployments.endorsementShort.${status}`)}
        </StatePill>
      </dd>
      {signedBy && (
        <>
          <dt className="text-muted-foreground">{t("deployment.endorsement.signer")}</dt>
          <dd>{signedBy}</dd>
        </>
      )}
      {keyFingerprint && (
        <>
          <dt className="text-muted-foreground">{t("deployment.endorsement.key")}</dt>
          <dd className="font-mono text-xs break-all">{keyFingerprint}</dd>
        </>
      )}
      {problem && (
        <>
          <dt className="text-muted-foreground">{t("deployment.endorsement.problem")}</dt>
          <dd>{t(`deployment.endorsement.problems.${problem}`)}</dd>
        </>
      )}
    </>
  );
}

/**
 * Deploys the commit of an earlier successful deployment again, as a rollback: the stack is then held at it, so automatic
 * deployments do not bring back what was rolled back.
 */
function Rollback({ deployment, stack }: { deployment: DeploymentDetails; stack: Stack }) {
  const env = useEnvironmentSlug();
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { from } = Route.useSearch();
  const rollback = useRollbackStackMutation(stack.id);
  const commit = deployment.commit ?? "";
  const error = rollback.error ? describeError(rollback.error) : undefined;

  return (
    <div className="grid justify-items-end gap-2">
      <div>
        <ConfirmAction
          variant="outline"
          title={t("deployment.rollback.title", { name: stack.name, commit: shortCommit(commit) })}
          description={t("deployment.rollback.description", { commit: shortCommit(commit) })}
          confirmLabel={t("deployment.rollback.action")}
          disabled={rollback.isPending}
          onConfirm={() =>
            rollback.mutate(
              { commit },
              { onSuccess: (next) => void navigate({ ...deploymentLink(env, stack.name, next.number), search: { from } }) },
            )
          }
        >
          {rollback.isPending ? <Loader2Icon data-icon="inline-start" className="animate-spin" /> : <UndoIcon data-icon="inline-start" />}
          {t("deployment.rollback.action")}
        </ConfirmAction>
      </div>
      <div aria-live="polite">
        {error && (
          <ErrorText>
            {t("deployment.rollback.failed")} {t(error.key)} {error.detail}
          </ErrorText>
        )}
      </div>
    </div>
  );
}

/**
 * Deploys the rejected commit unsigned, approved by its full SHA: the person vouches for the content instead of a
 * signature. If the branch has moved on, the new deployment fails rather than deploying something else. A rejected
 * rollback is retried as a rollback with the approval.
 */
function ApproveCommit({ deployment, stack }: { deployment: DeploymentDetails; stack: Stack }) {
  const env = useEnvironmentSlug();
  const { t } = useTranslation();
  const navigate = useNavigate();
  // The new deployment keeps this one's back link.
  const { from } = Route.useSearch();
  const approve = useApproveCommitMutation(stack.id);
  const rollback = useRollbackStackMutation(stack.id);
  const isRollback = deployment.trigger === "Rollback";
  const commit = deployment.commit ?? "";
  const failure = approve.error ?? rollback.error;
  const error = failure ? describeError(failure) : undefined;
  const pending = approve.isPending || rollback.isPending;
  const onSuccess = (next: DeploymentDetails) =>
    void navigate({ ...deploymentLink(env, stack.name, next.number), search: { from } });

  return (
    <div className="grid justify-items-end gap-2">
      <div>
        <ConfirmAction
          variant="outline"
          title={
            isRollback
              ? t("deployment.endorsement.approve.rollbackTitle", { commit: shortCommit(commit) })
              : t("deployment.endorsement.approve.title", { commit: shortCommit(commit) })
          }
          description={
            isRollback
              ? t("deployment.endorsement.approve.rollbackDescription", { sha: commit })
              : t("deployment.endorsement.approve.description", { sha: commit })
          }
          confirmLabel={t("deployment.endorsement.approve.action")}
          disabled={pending}
          onConfirm={() =>
            isRollback
              ? rollback.mutate({ commit, approve: true }, { onSuccess })
              : approve.mutate({ commit, pull: deployment.pullPolicy === "Always" }, { onSuccess })
          }
        >
          {pending ? <Loader2Icon data-icon="inline-start" className="animate-spin" /> : <PlayIcon data-icon="inline-start" />}
          {t("deployment.endorsement.approve.action")}
        </ConfirmAction>
      </div>
      <div aria-live="polite">
        {error && (
          <ErrorText>
            {t("deployment.endorsement.approve.failed")} {t(error.key)} {error.detail}
          </ErrorText>
        )}
      </div>
    </div>
  );
}

const levelClasses: Record<DeploymentLogLine["level"], string> = {
  Info: "",
  Warning: "text-warn",
  Error: "text-destructive",
};

/** The pipeline's and compose's lines; while the deployment runs, the view keeps to the newest line unless told not to. */
function LogCard({ deployment }: { deployment: DeploymentDetails }) {
  const { t, i18n } = useTranslation();
  const [problemsOnly, setProblemsOnly] = useState(false);
  const [follow, setFollow] = useState(true);
  const end = useRef<HTMLDivElement>(null);
  const lines = problemsOnly ? deployment.log.filter((line) => line.level !== "Info") : deployment.log;
  const timeFormat = new Intl.DateTimeFormat(i18n.resolvedLanguage, { timeStyle: "medium" });

  useEffect(() => {
    if (follow && !isFinished(deployment.status)) {
      end.current?.scrollIntoView({ block: "nearest" });
    }
  }, [follow, deployment.status, deployment.log.length]);

  return (
    <Card>
      <CardHeader className="flex flex-wrap items-center justify-between gap-3 border-b pb-3">
        <CardTitle>{t("deployment.log.title")}</CardTitle>
        <div className="flex flex-wrap gap-4">
          <div className="flex items-center gap-2">
            <Switch id="log-problems" size="sm" checked={problemsOnly} onCheckedChange={setProblemsOnly} />
            <Label htmlFor="log-problems" className="text-muted-foreground text-[13px] font-medium">
              {t("deployment.log.problemsOnly")}
            </Label>
          </div>
          {!isFinished(deployment.status) && (
            <div className="flex items-center gap-2">
              <Switch id="log-follow" size="sm" checked={follow} onCheckedChange={setFollow} />
              <Label htmlFor="log-follow" className="text-muted-foreground text-[13px] font-medium">
                {t("deployment.log.follow")}
              </Label>
            </div>
          )}
        </div>
      </CardHeader>
      <CardContent className="px-0">
        {lines.length === 0 ? (
          <p className="text-muted-foreground px-4 text-sm">{deployment.log.length === 0 ? t("deployment.log.empty") : t("deployment.log.noProblems")}</p>
        ) : (
          <div className="max-h-[32rem] overflow-auto px-4 py-1 font-mono text-xs leading-relaxed lg:max-h-[calc(100vh-16rem)]" lang="en">
            {lines.map((line, index) => (
              <div key={index} className={cn("grid grid-cols-[auto_1fr] gap-3", levelClasses[line.level])}>
                <span className="text-muted-foreground">{timeFormat.format(new Date(line.at))}</span>
                <span className="whitespace-pre-wrap break-all">{line.text}</span>
              </div>
            ))}
            <div ref={end} />
          </div>
        )}
      </CardContent>
    </Card>
  );
}

function DeploymentLoadError({ error }: ErrorComponentProps) {
  const { t } = useTranslation();

  return <ErrorText>{hasStatus(error, 404) ? t("deployment.notFound") : t("deployment.loadFailed")}</ErrorText>;
}

function DeploymentNotFound() {
  const { t } = useTranslation();
  return (
    <p role="alert" className="text-destructive">
      {t("navigation.deploymentNotFound")}
    </p>
  );
}

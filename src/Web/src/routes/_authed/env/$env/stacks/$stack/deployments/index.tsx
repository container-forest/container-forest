import { useSuspenseQuery } from "@tanstack/react-query";
import { type ErrorComponentProps, Link, createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { hasStatus } from "@/api/client";
import { deploymentsQuery, stackQuery } from "@/api/queries";
import { ErrorText } from "@/components/form-messages";
import { useNow } from "@/components/home/home-cards";
import { FilterChips } from "@/components/layout/filter-chips";
import { type PillTone, StatePill } from "@/components/layout/state-pill";
import { DeploymentDot } from "@/components/stacks/stack-cards";
import { Card } from "@/components/ui/card";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import {
  DEPLOYMENT_POLL_MS,
  type Deployment,
  deploymentStarter,
  durationSeconds,
  hasUnfinished,
  isFinished,
  shortCommit,
  splitDuration,
} from "@/features/stacks/model";
import { deploymentLink } from "@/features/navigation/paths";
import { formatAgo, formatDateTime } from "@/lib/format";
import { rowClass, rowLinkClass } from "@/lib/row-link";
import { useLiveStatus } from "@/components/live/hub-provider";
import { pollingInterval } from "@/features/live/model";

/** The chips over the history: by outcome, or by what started the deployment. */
const filters = ["all", "unfinished", "Failed", "Rollback", "Webhook", "ImageUpdate", "DeployHook", "Manual", "SecretEdit", "FileEdit", "Rehydrate"] as const;
type Filter = (typeof filters)[number];

const searchSchema = z.object({
  show: z.enum(filters).optional().catch(undefined),
});

export const Route = createFileRoute("/_authed/env/$env/stacks/$stack/deployments/")({
  validateSearch: searchSchema,
  loader: ({ context }) =>
    Promise.all([
      context.queryClient.ensureQueryData(stackQuery(context.stackId)),
      context.queryClient.ensureQueryData(deploymentsQuery(context.stackId)),
    ]),
  component: DeploymentHistoryScreen,
  errorComponent: HistoryLoadError,
});

function matches(deployment: Deployment, filter: Filter): boolean {
  switch (filter) {
    case "all":
      return true;
    case "unfinished":
      return !isFinished(deployment.status);
    case "Failed":
      return deployment.status === "Failed";
    default:
      return deployment.trigger === filter;
  }
}

const endorsementTone: Record<Deployment["endorsement"], PillTone> = {
  NotChecked: "idle",
  Signed: "ok",
  ApprovedUnsigned: "warn",
  ImageUpdate: "ok",
  SecretEdit: "ok",
  FileEdit: "ok",
  Reencryption: "ok",
  AlreadyDeployed: "idle",
  Rejected: "bad",
};

/** Every recent deployment of one stack, newest first, with chips by outcome and trigger kept in the URL. */
function DeploymentHistoryScreen() {
  const { t, i18n } = useTranslation();
  const { stackId } = Route.useRouteContext();
  const { env } = Route.useParams();
  const { show = "all" } = Route.useSearch();
  const navigate = Route.useNavigate();
  const { data: stack } = useSuspenseQuery(stackQuery(stackId));
  const live = useLiveStatus();
  const now = useNow();
  const { data: deployments } = useSuspenseQuery({
    ...deploymentsQuery(stackId),
    refetchInterval: (query) =>
      query.state.data && hasUnfinished(query.state.data) ? pollingInterval(live, DEPLOYMENT_POLL_MS) : false,
  });
  const shown = deployments.filter((d) => matches(d, show));
  const shortDuration = (seconds: number) => {
    const { minutes, seconds: rest } = splitDuration(seconds);
    return minutes > 0 ? t("deployments.durationMinutes", { minutes, seconds: rest }) : t("deployments.durationSeconds", { seconds: rest });
  };
  const longest = Math.max(1, ...deployments.map((d) => durationSeconds(d, now) ?? 0));
  const chips = filters
    .map((key) => ({ key, count: deployments.filter((d) => matches(d, key)).length }))
    .filter((chip) => chip.key === "all" || chip.key === show || chip.count > 0)
    .map((chip) => ({
      ...chip,
      label: t(`deployments.chips.${chip.key}`),
      tone: chip.key === "Failed" ? ("bad" as const) : chip.key === "unfinished" ? ("warn" as const) : undefined,
    }));

  return (
    <div className="grid gap-4">
      <FilterChips
        label={t("deployments.filter")}
        chips={chips}
        value={show}
        onChange={(key) => void navigate({ search: { show: key === "all" ? undefined : (key as Filter) }, replace: true })}
      />

      {deployments.length === 0 ? (
        <p className="text-muted-foreground">{t("deployments.empty")}</p>
      ) : shown.length === 0 ? (
        <p className="text-muted-foreground">{t("deployments.noMatches")}</p>
      ) : (
        <Card className="px-4 py-2">
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead className="w-4">
                  <span className="sr-only">{t("deployments.columns.status")}</span>
                </TableHead>
                <TableHead>{t("deployments.columns.commit")}</TableHead>
                <TableHead className="hidden @2xl:table-cell">{t("deployments.columns.kind")}</TableHead>
                <TableHead className="hidden @4xl:table-cell">{t("deployments.columns.who")}</TableHead>
                <TableHead className="hidden @4xl:table-cell">{t("deployments.columns.duration")}</TableHead>
                <TableHead className="hidden @2xl:table-cell">{t("deployments.columns.endorsement")}</TableHead>
                <TableHead className="text-right">{t("deployments.columns.when")}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {shown.map((deployment) => {
                const seconds = durationSeconds(deployment, now);
                const running = !isFinished(deployment.status);
                const starter = deploymentStarter(deployment.trigger, deployment.requestedBy, deployment.signedBy);
                return (
                  <TableRow key={deployment.id} className={rowClass}>
                    <TableCell>
                      <DeploymentDot status={deployment.status} />
                    </TableCell>
                    <TableCell className="max-w-0 min-w-56 whitespace-normal">
                      <div className="flex min-w-0 flex-wrap items-center gap-x-2 gap-y-0.5">
                        <Link
                          {...deploymentLink(env, stack.name, deployment.number)}
                          className={`truncate font-semibold ${rowLinkClass}`}
                          title={deployment.commitSubject ?? undefined}
                        >
                          {deployment.commitSubject ?? t("deployment.title", { date: formatDateTime(deployment.queuedAt, i18n.resolvedLanguage) })}
                        </Link>
                        <span className="text-muted-foreground font-mono text-xs">{shortCommit(deployment.commit) ?? "—"}</span>
                        {running && <StatePill tone="idle">{t("deployments.runningNow")}</StatePill>}
                      </div>
                      {deployment.status === "Failed" && deployment.error && (
                        <div className="text-bad truncate text-xs" lang="en" title={deployment.error}>
                          {deployment.error}
                        </div>
                      )}
                    </TableCell>
                    <TableCell className="hidden @2xl:table-cell">
                      {t(`stack.header.by.${deployment.trigger}`)}
                      {deployment.pullPolicy === "Always" && <div className="text-muted-foreground text-xs">{t("deployments.withPull")}</div>}
                    </TableCell>
                    <TableCell className="hidden @4xl:table-cell">
                      {starter === null ? (
                        <span className="text-muted-foreground">—</span>
                      ) : starter.kind === "aggregator" ? (
                        <span className="text-muted-foreground">{t("deployments.who.aggregator")}</span>
                      ) : (
                        <span title={starter.kind === "signer" ? t("deployments.who.signer") : undefined}>{starter.name}</span>
                      )}
                    </TableCell>
                    <TableCell className="hidden @4xl:table-cell">
                      {seconds === null ? (
                        <span className="text-muted-foreground">—</span>
                      ) : (
                        <span className="grid grid-cols-[3.5rem_5rem] items-center gap-2.5">
                          <span className="tabular-nums">{shortDuration(seconds)}</span>
                          <span aria-hidden className="bg-muted h-1 overflow-hidden rounded-full">
                            <span
                              className={`block h-full rounded-full ${deployment.status === "Failed" ? "bg-bad" : "bg-primary"}`}
                              style={{ width: `${Math.max(2, (seconds / longest) * 100)}%` }}
                            />
                          </span>
                        </span>
                      )}
                    </TableCell>
                    <TableCell className="hidden @2xl:table-cell">
                      {deployment.endorsement === "NotChecked" ? (
                        <span className="text-muted-foreground">—</span>
                      ) : (
                        <StatePill
                          tone={endorsementTone[deployment.endorsement]}
                          title={t(`deployment.endorsement.status.${deployment.endorsement}`, { name: deployment.signedBy ?? "—" })}
                        >
                          {t(`deployments.endorsementShort.${deployment.endorsement}`)}
                        </StatePill>
                      )}
                    </TableCell>
                    <TableCell className="text-muted-foreground text-right text-[13px]">
                      <time dateTime={deployment.queuedAt} title={formatDateTime(deployment.queuedAt, i18n.resolvedLanguage)}>
                        {formatAgo(deployment.queuedAt, now, i18n.resolvedLanguage)}
                      </time>
                    </TableCell>
                  </TableRow>
                );
              })}
            </TableBody>
          </Table>
        </Card>
      )}
    </div>
  );
}

function HistoryLoadError({ error }: ErrorComponentProps) {
  const { t } = useTranslation();

  return <ErrorText>{hasStatus(error, 404) ? t("stack.notFound") : t("deployments.loadFailed")}</ErrorText>;
}

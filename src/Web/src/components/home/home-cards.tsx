import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { type ReactNode, useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { auditQuery, environmentsQuery } from "@/api/queries";
import { AuditTarget } from "@/components/audit/audit-target";
import { ErrorText } from "@/components/form-messages";
import { ChevronRightIcon } from "@/components/icons";
import { DeploymentDot } from "@/components/stacks/stack-cards";
import { Button } from "@/components/ui/button";
import { Card, CardAction, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { isKnownAction } from "@/features/audit/model";
import {
  type AttentionItem,
  type EnvironmentData,
  type EnvironmentSummary,
  type Health,
  type PlacedDeployment,
  containerHealth,
  environmentSummary,
  stackHealths,
} from "@/features/home/model";
import { expectedStackContainers } from "@/features/stacks/model";
import { pinnedStacksState, useStoredState } from "@/features/navigation/sidebar";
import {
  containerLogsLink,
  deploymentLink,
  environmentLink,
  slugOf,
  stackLink,
  stacksLink,
} from "@/features/navigation/paths";
import { shortCommit } from "@/features/stacks/model";
import { formatAgo } from "@/lib/format";
import { rowClass, rowLinkClass } from "@/lib/row-link";
import { cn } from "@/lib/utils";

export const healthColor: Record<Health, string> = {
  ok: "bg-ok",
  warn: "bg-warn",
  bad: "bg-bad",
  idle: "bg-muted-foreground/40",
  unknown: "bg-muted-foreground/20",
};

/** A coloured dot; its meaning is in the label for screen readers. */
export function HealthDot({ health, className }: { health: Health; className?: string }) {
  const { t } = useTranslation();
  return <span role="img" aria-label={t(`home.health.${health}`)} className={cn("inline-block size-2 shrink-0 rounded-full", healthColor[health], className)} />;
}

/** The time now, ticking every minute, for "5 minutes ago". */
export function useNow(): Date {
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const timer = window.setInterval(() => setNow(new Date()), 60_000);
    return () => window.clearInterval(timer);
  }, []);
  return now;
}

/** One card per environment: its stacks as coloured squares, worst first, and a line on what is wrong. */
export function EnvironmentCards({ data, latest }: { data: readonly EnvironmentData[]; latest: readonly PlacedDeployment[] | undefined }) {
  const { t } = useTranslation();

  return (
    <ul className="grid grid-cols-[repeat(auto-fit,minmax(10.5rem,1fr))] gap-3">
      {data.map((d) => {
        const stacks = stackHealths(d, latest);
        const summary = environmentSummary(stacks?.map((s) => s.health), d.environment);
        return (
          <li key={d.environment.id} className={cn("bg-card grid content-start gap-2 rounded-[14px] border p-3.5", rowClass)}>
            <div className="flex items-center gap-2">
              <HealthDot health={d.environment.isOnline ? "ok" : d.environment.isEnrolled ? "bad" : "idle"} />
              <Link {...stacksLink(d.environment.slug)} className={cn("truncate font-semibold", rowLinkClass)}>
                {d.environment.name}
              </Link>
              {d.stacks && (
                <span className="text-muted-foreground ml-auto shrink-0 text-xs">{t("home.environment.stacks", { count: d.stacks.length })}</span>
              )}
            </div>
            <StackSquares stacks={stacks} />
            <SummaryText summary={summary} />
          </li>
        );
      })}
    </ul>
  );
}

/** A square per managed stack, coloured by its health, worst first. */
export function StackSquares({ stacks }: { stacks: ReturnType<typeof stackHealths> }) {
  const { t } = useTranslation();
  return (
    <div className="flex min-h-3.5 flex-wrap gap-[3px]" aria-hidden>
      {stacks?.map(({ stack, health }) => (
        <span key={stack.id} title={`${stack.name}: ${t(`home.health.${health}`)}`} className={cn("h-3.5 w-2.5 rounded-[2px]", healthColor[health])} />
      ))}
    </div>
  );
}

/** One line about an environment's stacks: all running, how many fail, or why nothing is known. */
export function SummaryText({ summary }: { summary: EnvironmentSummary }) {
  const { t } = useTranslation();
  return (
    <p
      className={cn(
        "text-xs",
        summary.kind === "offline" || (summary.kind === "problems" && summary.failing > 0)
          ? "text-bad"
          : summary.kind === "problems"
            ? "text-warn"
            : "text-muted-foreground",
      )}
    >
      {summary.kind === "problems"
        ? [
            summary.failing > 0 && t("home.environment.failing", { count: summary.failing }),
            summary.warnings > 0 && t("home.environment.warnings", { count: summary.warnings }),
          ]
            .filter(Boolean)
            .join(" · ")
        : t(`home.environment.${summary.kind}`)}
    </p>
  );
}

/** The things to look at, worst first; each with the one link that helps. */
export function AttentionCard({
  items,
  action,
  scoped = false,
}: {
  items: readonly AttentionItem[];
  /** Replaces the count in the header, e.g. a link to the whole list. */
  action?: ReactNode;
  /** On one environment's page: the rows leave out its name. */
  scoped?: boolean;
}) {
  const { t } = useTranslation();
  const shown = items.slice(0, 8);

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("home.attention.title")}</CardTitle>
        {action ? (
          <CardAction>{action}</CardAction>
        ) : (
          items.length > 0 && (
            <CardAction>
              <span className="rounded-full bg-bad/15 px-2 py-0.5 text-xs font-semibold text-bad">{items.length}</span>
            </CardAction>
          )
        )}
      </CardHeader>
      <CardContent>
        {items.length === 0 ? (
          <p className="text-muted-foreground text-sm">{t("home.attention.empty")}</p>
        ) : (
          <ul className="divide-border -my-2 grid divide-y">
            {shown.map((item) => (
              <AttentionRow key={attentionKey(item)} item={item} scoped={scoped} />
            ))}
          </ul>
        )}
        {items.length > shown.length && (
          <p className="text-muted-foreground mt-3 text-sm">{t("home.attention.more", { count: items.length - shown.length })}</p>
        )}
      </CardContent>
    </Card>
  );
}

function attentionKey(item: AttentionItem): string {
  switch (item.kind) {
    case "agentOffline":
      return `a:${item.environment.id}`;
    case "agentBehind":
      return `v:${item.environment.id}`;
    case "deploymentFailed":
      return `d:${item.deployment.id}`;
    case "containerCrashed":
    case "containerUnhealthy":
      return `c:${item.environment.id}:${item.container.name}`;
    case "held":
      return `h:${item.stack.id}`;
    case "neverDeployed":
      return `n:${item.stack.id}`;
    case "diskFull":
      return `f:${item.environment.id}`;
  }
}

function AttentionRow({ item, scoped }: { item: AttentionItem; scoped: boolean }) {
  const { t, i18n } = useTranslation();
  const now = useNow();
  const env = item.environment.slug;
  const ago = (value: string) => formatAgo(value, now, i18n.resolvedLanguage);
  const place = scoped ? undefined : item.environment.name;

  const [title, details, action] = (() => {
    switch (item.kind) {
      case "agentOffline":
        return [
          t("home.attention.agentOffline", { name: item.environment.name }),
          [item.environment.lastSeenAt && t("home.attention.lastSeen", { when: ago(item.environment.lastSeenAt) })],
          <Link {...environmentLink(env)}>{t("home.attention.open")}</Link>,
        ] as const;
      case "agentBehind":
        return [
          t("home.attention.agentBehind", { name: item.environment.name }),
          [t("home.attention.versions", { agent: item.environment.agentVersion, aggregator: item.version })],
          <Link to="/env/$env/agent" params={{ env }}>
            {t("home.attention.upgrade")}
          </Link>,
        ] as const;
      case "deploymentFailed":
        return [
          t("home.attention.deploymentFailed", { stack: item.deployment.stackName, number: item.deployment.number }),
          [place, shortCommit(item.deployment.commit), item.deployment.error, ago(item.deployment.finishedAt ?? item.deployment.queuedAt)],
          <Link {...deploymentLink(env, item.deployment.stackName, item.deployment.number)}>{t("home.attention.open")}</Link>,
        ] as const;
      case "containerCrashed":
      case "containerUnhealthy":
        return [
          t(`home.attention.${item.kind}`, { name: item.container.name }),
          [place, item.container.stackName, item.container.statusText],
          <Link {...containerLogsLink(env, item.container.name)}>{t("home.attention.logs")}</Link>,
        ] as const;
      case "held":
        return [
          t("home.attention.held", { stack: item.stack.name, commit: shortCommit(item.stack.heldCommit) }),
          [place, item.stack.heldSince && t("home.attention.heldSince", { when: ago(item.stack.heldSince) })],
          <Link {...stackLink(env, item.stack.name)}>{t("home.attention.open")}</Link>,
        ] as const;
      case "neverDeployed":
        return [
          t("home.attention.neverDeployed", { stack: item.stack.name }),
          [place, item.stack.branch],
          <Link {...stackLink(env, item.stack.name)}>{t("home.attention.deploy")}</Link>,
        ] as const;
      case "diskFull":
        return [
          t("home.attention.diskFull", { percent: Math.round(item.ratio * 100) }),
          [place, t("home.attention.diskHint")],
          <Link {...environmentLink(env)} hash="metrics">
            {t("home.attention.metrics")}
          </Link>,
        ] as const;
    }
  })();

  return (
    <li className="flex items-center gap-3 py-2.5">
      <HealthDot health={item.health} className="mt-0.5 self-start" />
      <div className="grid min-w-0 flex-1 gap-0.5">
        <span className="text-sm font-semibold break-words">{title}</span>
        <span className="text-muted-foreground truncate text-xs">{details.filter(Boolean).join(" · ")}</span>
      </div>
      <Button asChild variant="outline" size="sm">
        {action}
      </Button>
    </li>
  );
}

/** The stacks pinned in this browser, with their health; ones the user can no longer see are left out. */
export function PinnedCard({ data, latest }: { data: readonly EnvironmentData[]; latest: readonly PlacedDeployment[] | undefined }) {
  const { t } = useTranslation();
  const [pinned] = useStoredState(pinnedStacksState);
  const rows = pinned.flatMap((p) => {
    const d = data.find((e) => e.environment.id === p.environmentId);
    const entry = d && stackHealths(d, latest)?.find((s) => s.stack.name === p.name);
    return d && entry ? [{ d, ...entry }] : [];
  });

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("home.pinned.title")}</CardTitle>
      </CardHeader>
      <CardContent>
        {rows.length === 0 ? (
          <p className="text-muted-foreground text-sm">{t("home.pinned.empty")}</p>
        ) : (
          <ul className="divide-border/60 -my-2.5 grid divide-y">
            {rows.map(({ d, stack, health }) => {
              const own = d.containers && expectedStackContainers(d.containers.filter((c) => c.stackName === stack.name));
              const running = own?.filter((c) => c.state === "Running").length;
              return (
                <li key={stack.id} className={cn("flex items-center gap-3 py-2.5", rowClass)}>
                  <HealthDot health={health} />
                  <div className="grid min-w-0 flex-1 gap-0.5">
                    <Link {...stackLink(d.environment.slug, stack.name)} className={cn("truncate text-sm font-semibold", rowLinkClass)}>
                      {stack.name}
                    </Link>
                    <span className="text-muted-foreground truncate text-xs">
                      {[
                        d.environment.name,
                        stack.heldCommit ? t("home.pinned.held") : own && own.length > 0 && t("home.pinned.running", { running, total: own.length }),
                      ]
                        .filter(Boolean)
                        .join(" · ")}
                    </span>
                  </div>
                  {own && own.length > 0 && (
                    <span className="flex shrink-0 gap-[3px]" aria-hidden>
                      {own.map((c) => (
                        <span key={c.id} title={c.name} className={cn("h-3.5 w-2.5 rounded-[2px]", healthColor[containerHealth(c)])} />
                      ))}
                    </span>
                  )}
                </li>
              );
            })}
          </ul>
        )}
      </CardContent>
    </Card>
  );
}

/** The newest deployments of every stack the user sees. */
export function RecentDeploymentsCard({ recent, error }: { recent: readonly PlacedDeployment[] | undefined; error: unknown }) {
  const { t, i18n } = useTranslation();
  const { data: environments } = useQuery(environmentsQuery);
  const now = useNow();

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("home.recent.title")}</CardTitle>
      </CardHeader>
      <CardContent>
        {error ? (
          <ErrorText>{t("home.recent.loadFailed")}</ErrorText>
        ) : recent === undefined ? null : recent.length === 0 ? (
          <p className="text-muted-foreground text-sm">{t("home.recent.empty")}</p>
        ) : (
          <ul className="-my-1 grid">
            {recent.map((deployment) => {
              const env = slugOf(environments, deployment.environmentId);
              const environment = environments?.find((e) => e.id === deployment.environmentId);
              return (
                <li key={deployment.id} className={cn("flex items-center gap-3 py-2", rowClass)}>
                  <DeploymentDot status={deployment.status} />
                  <div className="grid min-w-0 flex-1 gap-0.5">
                    {env === undefined ? (
                      <span className="truncate text-sm">{deployment.stackName}</span>
                    ) : (
                      <Link {...deploymentLink(env, deployment.stackName, deployment.number)} className={cn("truncate text-sm", rowLinkClass)}>
                        <span className="font-semibold">{deployment.stackName}</span>
                        {deployment.commitSubject && <span className="text-muted-foreground"> · {deployment.commitSubject}</span>}
                      </Link>
                    )}
                    <span className="text-muted-foreground truncate font-mono text-xs">
                      {[
                        environment?.name,
                        shortCommit(deployment.commit),
                        t(`deployments.trigger.${deployment.trigger}`).toLowerCase(),
                        deployment.status !== "Succeeded" && t(`deployments.status.${deployment.status}`).toLowerCase(),
                      ]
                        .filter(Boolean)
                        .join(" · ")}
                    </span>
                  </div>
                  <span className="text-muted-foreground hidden w-24 shrink-0 text-right text-xs sm:block">
                    {formatAgo(deployment.queuedAt, now, i18n.resolvedLanguage)}
                  </span>
                </li>
              );
            })}
          </ul>
        )}
      </CardContent>
    </Card>
  );
}

/** The newest entries of the audit log; administrators only, like the log itself. */
export function ActivityCard() {
  const { t, i18n } = useTranslation();
  const now = useNow();
  const audit = useQuery(auditQuery({ page: 1, pageSize: 5 }));

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("home.activity.title")}</CardTitle>
        <CardAction>
          <Link to="/audit" className="text-primary inline-flex items-center text-[13px] font-semibold hover:underline">
            {t("home.activity.all")}
            <ChevronRightIcon className="size-4" />
          </Link>
        </CardAction>
      </CardHeader>
      <CardContent>
        {audit.isError ? (
          <ErrorText>{t("audit.loadFailed")}</ErrorText>
        ) : audit.data?.entries.length === 0 ? (
          <p className="text-muted-foreground text-sm">{t("home.activity.empty")}</p>
        ) : (
          <ul className="grid gap-3">
            {audit.data?.entries.map((entry) => (
              <li key={entry.id} className="flex items-start gap-3">
                <HealthDot health={entry.outcome === "Succeeded" ? "idle" : "bad"} className="mt-1.5" />
                <div className="grid min-w-0 flex-1 gap-0.5 text-sm">
                  <span className="break-words">
                    <span className="font-medium">{entry.actorName ?? t("audit.unknownActor")}</span>{" "}
                    <span className="text-muted-foreground">·</span> {isKnownAction(entry.action) ? t(`audit.actions.${entry.action}`) : entry.action}
                  </span>
                  <span className="text-muted-foreground text-xs">
                    <AuditTarget entry={entry} />
                  </span>
                </div>
                <span className="text-muted-foreground shrink-0 text-xs">{formatAgo(entry.occurredAt, now, i18n.resolvedLanguage)}</span>
              </li>
            ))}
          </ul>
        )}
      </CardContent>
    </Card>
  );
}

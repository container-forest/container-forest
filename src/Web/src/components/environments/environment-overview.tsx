import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import type { ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { currentMetricsQuery, environmentRolesQuery } from "@/api/queries";
import type { components } from "@/api/schema.gen";
import { ChevronRightIcon } from "@/components/icons";
import { AttentionCard } from "@/components/home/home-cards";
import { useHomeData } from "@/components/home/use-home-data";
import { Card, CardAction, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { DISK_FULL_RATIO, type Environment, type HostUsage, hostUsageOf } from "@/features/environments/model";
import { environmentAttentionOf, stackHealths } from "@/features/home/model";
import { formatBytes } from "@/features/metrics/model";
import { stacksLink } from "@/features/navigation/paths";
import { cn } from "@/lib/utils";

/** The overview tab: the host's usage now, what needs a look here, and counts of stacks and roles. */
export function EnvironmentOverview({ environment }: { environment: Environment }) {
  const { t } = useTranslation();
  const env = environment.slug;
  const current = useQuery({ ...currentMetricsQuery(environment.id), enabled: environment.isOnline });
  const host = current.data?.host ?? undefined;
  const usage = hostUsageOf(current.data);
  const { data, latest } = useHomeData({ fetchAgents: true });
  const own = data.find((d) => d.environment.id === environment.id);
  const attention = own ? environmentAttentionOf(own, latest, usage?.disk) : [];

  return (
    <div className="grid gap-4">
      <HostMeters host={host} usage={usage} />
      <div className="grid items-start gap-4 lg:grid-cols-[1.65fr_1fr]">
        <AttentionCard
          items={attention}
          scoped
          action={
            <Link {...stacksLink(env)} className="text-primary inline-flex items-center text-[13px] font-semibold hover:underline">
              {t("environment.overview.allStacks")}
              <ChevronRightIcon className="size-4" />
            </Link>
          }
        />
        <div className="grid gap-4">
          {own && <StackCountsCard stacks={stackHealths(own, latest)} unmanaged={own.unmanaged?.length} />}
          {environment.canAdminister && <AccessCountsCard environment={environment} />}
        </div>
      </div>
    </div>
  );
}

type Host = components["schemas"]["CurrentHostResponse"];

function HostMeters({ host, usage }: { host: Host | undefined; usage: HostUsage | undefined }) {
  const { t } = useTranslation();
  const fullest = host?.filesystems.reduce<(typeof host.filesystems)[number] | undefined>(
    (worst, f) => (worst === undefined || Number(f.usedRatio) > Number(worst.usedRatio) ? f : worst),
    undefined,
  );
  const percent = (ratio: number | null | undefined) => (ratio == null ? "–" : `${Math.round(ratio * 100)}%`);

  return (
    <div className="grid gap-4 sm:grid-cols-3">
      <MeterCard
        label={t("environment.overview.cpu")}
        aside={host && t("environment.overview.cores", { count: Number(host.cpuCount) })}
        value={percent(usage?.cpu)}
        ratio={usage?.cpu}
      />
      <MeterCard
        label={t("environment.overview.memory")}
        aside={host && formatBytes(host.memoryTotalBytes)}
        value={host ? formatBytes(host.memoryUsedBytes) : "–"}
        hint={usage?.memory != null ? percent(usage.memory) : undefined}
        ratio={usage?.memory}
      />
      <MeterCard
        label={fullest ? t("environment.overview.disk", { mount: fullest.mountPoint }) : t("environment.overview.diskNone")}
        aside={fullest && formatBytes(fullest.totalBytes)}
        value={fullest ? formatBytes(fullest.usedBytes) : "–"}
        hint={usage?.disk != null ? percent(usage.disk) : undefined}
        ratio={usage?.disk}
        warnAt={DISK_FULL_RATIO * 0.9}
      />
    </div>
  );
}

function MeterCard({
  label,
  aside,
  value,
  hint,
  ratio,
  warnAt = 0.9,
}: {
  label: string;
  aside?: ReactNode;
  value: string;
  hint?: string;
  ratio: number | null | undefined;
  warnAt?: number;
}) {
  const warn = ratio != null && ratio >= warnAt;
  return (
    <Card className="gap-2 px-4 py-3.5">
      <div className="text-muted-foreground flex items-baseline justify-between text-[13px]">
        <span>{label}</span>
        {aside && <span>{aside}</span>}
      </div>
      <div className="flex items-baseline gap-2">
        <span className="text-[26px] leading-none font-bold tracking-tight tabular-nums">{value}</span>
        {hint && <span className="text-muted-foreground text-[13px] font-semibold">{hint}</span>}
      </div>
      <span className="bg-muted mt-1 h-1.5 overflow-hidden rounded-full" aria-hidden>
        <span
          className={cn("block h-full rounded-full", warn ? "bg-warn" : "bg-primary")}
          style={{ width: `${Math.min(100, Math.max(ratio == null ? 0 : 2, (ratio ?? 0) * 100))}%` }}
        />
      </span>
    </Card>
  );
}

const toneClass = { ok: "text-ok", bad: "text-bad" } as const;

function CountRow({ label, value, tone }: { label: string; value: number | undefined; tone?: "ok" | "bad" }) {
  return (
    <li className="flex items-center justify-between py-2.5 text-sm">
      <span className="text-muted-foreground">{label}</span>
      <span className={cn("font-bold tabular-nums", value ? tone && toneClass[tone] : "text-muted-foreground")}>{value ?? "–"}</span>
    </li>
  );
}

function StackCountsCard({ stacks, unmanaged }: { stacks: ReturnType<typeof stackHealths>; unmanaged: number | undefined }) {
  const { t } = useTranslation();
  const count = (test: (s: NonNullable<typeof stacks>[number]) => boolean) => stacks?.filter(test).length;
  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("environment.overview.stacks")}</CardTitle>
      </CardHeader>
      <CardContent>
        <ul className="divide-border/60 -my-2.5 grid divide-y">
          <CountRow label={t("environment.overview.running")} value={count((s) => s.health === "ok")} tone="ok" />
          <CountRow label={t("environment.overview.needsAttention")} value={count((s) => s.health === "bad" || s.health === "warn")} tone="bad" />
          <CountRow label={t("environment.overview.notDeployed")} value={count((s) => s.stack.deployedCommit === null)} />
          <CountRow label={t("environment.overview.unmanaged")} value={unmanaged} />
        </ul>
      </CardContent>
    </Card>
  );
}

function AccessCountsCard({ environment }: { environment: Environment }) {
  const { t } = useTranslation();
  const roles = useQuery(environmentRolesQuery(environment.id)).data;
  const count = (test: (role: string) => boolean) => roles && new Set(roles.filter((r) => test(r.role)).map((r) => r.userId)).size;
  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("environment.overview.access")}</CardTitle>
        <CardAction>
          <Link
            to="/env/$env/access"
            params={{ env: environment.slug }}
            className="text-primary inline-flex items-center text-[13px] font-semibold hover:underline"
          >
            {t("environment.overview.manage")}
            <ChevronRightIcon className="size-4" />
          </Link>
        </CardAction>
      </CardHeader>
      <CardContent>
        <ul className="divide-border/60 -my-2.5 grid divide-y">
          <CountRow label={t("environment.overview.admins")} value={count((r) => r === "EnvironmentAdmin")} />
          <CountRow label={t("environment.overview.editors")} value={count((r) => r === "Editor")} />
          <CountRow label={t("environment.overview.operators")} value={count((r) => r === "Operator" || r === "Viewer")} />
        </ul>
      </CardContent>
    </Card>
  );
}

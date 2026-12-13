import { useQuery } from "@tanstack/react-query";
import { Outlet, createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { currentMetricsQuery, environmentRolesQuery, environmentsQuery, registryCredentialsQuery } from "@/api/queries";
import { EditEnvironmentDialog } from "@/components/environments/environment-dialogs";
import { ErrorText } from "@/components/form-messages";
import { LockIcon } from "@/components/icons";
import { PageHeader } from "@/components/layout/page-header";
import { type RouteTab, RouteTabs } from "@/components/layout/route-tabs";
import { useLiveStatus } from "@/components/live/hub-provider";
import { StatePill } from "@/components/layout/state-pill";
import { STATUS_REFRESH_MS, agentStatusOf } from "@/features/environments/model";
import { formatBytes } from "@/features/metrics/model";
import { pollingInterval } from "@/features/live/model";
import { fromSearchSchema } from "@/features/navigation/back";
import { formatDateTime } from "@/lib/format";

/**
 * One environment's own page (`/env/<slug>`): a header with its agent's state, and tabs. Administrators and the
 * environment's administrators (ADR-0012) see the tabs that change it; removing it is for administrators only.
 */
export const Route = createFileRoute("/_authed/env/$env/_settings")({
  validateSearch: z.object({ from: fromSearchSchema }),
  component: EnvironmentLayout,
});

function EnvironmentLayout() {
  const { t, i18n } = useTranslation();
  const { me, environmentId } = Route.useRouteContext();
  const { env } = Route.useParams();
  const live = useLiveStatus();
  const environments = useQuery({ ...environmentsQuery, refetchInterval: pollingInterval(live, STATUS_REFRESH_MS) });
  const environment = environments.data?.find((e) => e.id === environmentId);
  const administers = environments.data?.find((e) => e.id === environmentId)?.canAdminister === true;
  const online = environments.data?.find((e) => e.id === environmentId)?.isOnline === true;
  const host = useQuery({ ...currentMetricsQuery(environmentId), enabled: online }).data?.host ?? undefined;
  const roles = useQuery({ ...environmentRolesQuery(environmentId), enabled: administers }).data;
  const registries = useQuery({ ...registryCredentialsQuery(environmentId), enabled: administers }).data;

  if (environment === undefined) {
    // A missing environment and one the user may not see look the same, as in the aggregator.
    return <ErrorText>{t("environments.errors.notFound")}</ErrorText>;
  }

  const status = agentStatusOf(environment);
  const tabs: RouteTab[] = [
    { key: "overview", label: t("environment.tabs.overview"), link: { to: "/env/$env", params: { env } }, exact: true },
    ...(environment.canAdminister
      ? ([
          { key: "access", label: t("environment.tabs.access"), link: { to: "/env/$env/access", params: { env } }, count: roles?.length },
          { key: "policy", label: t("environment.tabs.policy"), link: { to: "/env/$env/policy", params: { env } } },
          {
            key: "registries",
            label: t("environment.tabs.registries"),
            link: { to: "/env/$env/registries", params: { env } },
            count: registries?.length,
          },
          { key: "agent", label: t("environment.tabs.agent"), link: { to: "/env/$env/agent", params: { env } } },
        ] satisfies RouteTab[])
      : me.isAdmin
        ? ([
            { key: "policy", label: t("environment.tabs.policy"), link: { to: "/env/$env/policy", params: { env } } },
            { key: "agent", label: t("environment.tabs.agent"), link: { to: "/env/$env/agent", params: { env } } },
          ] satisfies RouteTab[])
        : ([{ key: "policy", label: t("environment.tabs.policy"), link: { to: "/env/$env/policy", params: { env } } }] satisfies RouteTab[])),
  ];

  return (
    <div className="mx-auto grid w-full max-w-5xl gap-6">
      <PageHeader
        title={
          <span className="flex items-center gap-2">
            {environment.name}
            {environment.isPrivate && <LockIcon className="text-muted-foreground size-5" aria-label={t("environments.private")} />}
          </span>
        }
        badges={
          <StatePill tone={status === "online" ? "ok" : status === "offline" ? "bad" : "idle"} dot>
            {status === "online" ? t("environment.header.agentOnline") : t(`environments.status.${status}`)}
          </StatePill>
        }
        meta={
          <>
            {environment.agentHostname && <span>{environment.agentHostname}</span>}
            {host && (
              <span>
                {[t("environment.header.cpus", { count: Number(host.cpuCount) }), formatBytes(host.memoryTotalBytes)].join(" · ")}
              </span>
            )}
            {environment.agentVersion && <span>{t("environment.header.version", { version: environment.agentVersion })}</span>}
            {host && status === "online" && (
              <span>
                {t("environment.header.hostUp", {
                  days: Math.floor(Number(host.uptimeSeconds) / 86_400),
                  hours: Math.floor((Number(host.uptimeSeconds) % 86_400) / 3600),
                })}
              </span>
            )}
            {status !== "online" && environment.lastSeenAt && (
              <span>{t("environment.header.lastSeen", { date: formatDateTime(environment.lastSeenAt, i18n.resolvedLanguage) })}</span>
            )}
          </>
        }
        actions={environment.canAdminister && <EditEnvironmentDialog environment={environment} labelled />}
      />
      <RouteTabs label={t("environment.tabs.label")} tabs={tabs} />
      <Outlet />
    </div>
  );
}

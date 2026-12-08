import { useQuery } from "@tanstack/react-query";
import { Outlet, createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { environmentsQuery } from "@/api/queries";
import { EditEnvironmentDialog } from "@/components/environments/environment-dialogs";
import { ErrorText } from "@/components/form-messages";
import { LockIcon } from "@/components/icons";
import { PageHeader } from "@/components/layout/page-header";
import { type RouteTab, RouteTabs } from "@/components/layout/route-tabs";
import { useLiveStatus } from "@/components/live/hub-provider";
import { BackLink, useBack } from "@/components/navigation/back-link";
import { Badge } from "@/components/ui/badge";
import { STATUS_REFRESH_MS, agentStatusOf, statusVariant } from "@/features/environments/model";
import { pollingInterval } from "@/features/live/model";
import { fromSearchSchema, rememberedListSearch } from "@/features/navigation/back";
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
  const back = useBack(Route.useSearch().from, { env }, {
    link: { to: "/environments", search: rememberedListSearch("environments") ?? {} },
    label: t("environment.back"),
  });

  if (environment === undefined) {
    // A missing environment and one the user may not see look the same, as in the aggregator.
    return <ErrorText>{t("environments.errors.notFound")}</ErrorText>;
  }

  const status = agentStatusOf(environment);
  const tabs: RouteTab[] = [
    { key: "overview", label: t("environment.tabs.overview"), link: { to: "/env/$env", params: { env } }, exact: true },
    { key: "policy", label: t("environment.tabs.policy"), link: { to: "/env/$env/policy", params: { env } } },
    ...(environment.canAdminister
      ? ([
          { key: "access", label: t("environment.tabs.access"), link: { to: "/env/$env/access", params: { env } } },
          { key: "registries", label: t("environment.tabs.registries"), link: { to: "/env/$env/registries", params: { env } } },
          { key: "agent", label: t("environment.tabs.agent"), link: { to: "/env/$env/agent", params: { env } } },
        ] satisfies RouteTab[])
      : me.isAdmin
        ? ([{ key: "agent", label: t("environment.tabs.agent"), link: { to: "/env/$env/agent", params: { env } } }] satisfies RouteTab[])
        : []),
  ];

  return (
    <div className="mx-auto grid w-full max-w-5xl gap-6">
      <PageHeader
        back={<BackLink {...back} />}
        title={
          <span className="flex items-center gap-2">
            {environment.name}
            {environment.isPrivate && <LockIcon className="text-muted-foreground size-5" aria-label={t("environments.private")} />}
          </span>
        }
        badges={<Badge variant={statusVariant(status)}>{t(`environments.status.${status}`)}</Badge>}
        meta={
          <>
            <span className="font-mono">/env/{environment.slug}</span>
            {environment.agentHostname && <span className="font-mono">{environment.agentHostname}</span>}
            {environment.agentVersion && <span>{t("environment.header.version", { version: environment.agentVersion })}</span>}
            {status !== "online" && environment.lastSeenAt && (
              <span>{t("environment.header.lastSeen", { date: formatDateTime(environment.lastSeenAt, i18n.resolvedLanguage) })}</span>
            )}
          </>
        }
        actions={environment.canAdminister && <EditEnvironmentDialog environment={environment} />}
      />
      <RouteTabs label={t("environment.tabs.label")} tabs={tabs} />
      <Outlet />
    </div>
  );
}

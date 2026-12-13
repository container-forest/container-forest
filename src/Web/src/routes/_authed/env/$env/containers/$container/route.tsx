import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { Outlet, createFileRoute, useSearch } from "@tanstack/react-router";
import { z } from "zod";
import { useTranslation } from "react-i18next";
import { containersQuery, environmentsQuery, stacksQuery } from "@/api/queries";
import { Breadcrumbs, type Crumb } from "@/components/layout/breadcrumbs";
import { DocumentTitle } from "@/components/layout/document-title";
import { StatePill } from "@/components/layout/state-pill";
import { ContainerHeaderActions } from "@/components/containers/container-header-actions";
import { PageHeader } from "@/components/layout/page-header";
import { ContainerTabs } from "@/components/metrics/container-tabs";
import { useOriginBack } from "@/components/navigation/back-link";
import { Badge } from "@/components/ui/badge";
import { containerStateLabel, uptimeOf } from "@/features/containers/model";
import { listSearchFor } from "@/features/navigation/back";
import { containersLink, environmentLink, stackLink, stacksLink, unmanagedStackLink } from "@/features/navigation/paths";
import { findContainer } from "@/features/terminal/model";

/**
 * One container's pages (`/env/<slug>/containers/<name>/…`): a header with its state, image, stack and actions, and the Logs,
 * Metrics and Terminal tabs. The name, not the id, is the address: compose recreates containers with new ids.
 */
export const Route = createFileRoute("/_authed/env/$env/containers/$container")({
  validateSearch: z.object({ do: z.enum(["start", "stop", "restart"]).optional().catch(undefined) }),
  loader: ({ context }) => context.queryClient.ensureQueryData(environmentsQuery),
  component: ContainerLayout,
});

function ContainerLayout() {
  const { t } = useTranslation();
  const { env, container: name } = Route.useParams();
  const { environmentId } = Route.useRouteContext();
  const { from } = useSearch({ strict: false }) as { from?: string };
  const environment = useSuspenseQuery(environmentsQuery).data.find((e) => e.id === environmentId);
  const containers = useQuery({ ...containersQuery(environmentId), enabled: environment?.isOnline === true });
  const container = findContainer(containers.data ?? [], name);
  const back = useOriginBack(from, { env });
  const stacks = useQuery(stacksQuery(environmentId));
  const stackName = container?.stackName ?? null;
  const managed = stackName !== null && stacks.data?.some((s) => s.name === stackName);
  const state = container && containerStateLabel(container);
  const uptime = container && uptimeOf(container);
  // Under its stack when it has one (managed or a compose project started by hand), else under the containers list.
  const crumbs: Crumb[] = [
    { label: environment?.name ?? env, link: environmentLink(env) },
    ...(stackName !== null && !container?.isSystem
      ? [
          { label: t("layout.nav.stacks"), link: { ...stacksLink(env), search: listSearchFor("stacks", environmentId) } },
          { label: stackName, link: managed ? stackLink(env, stackName) : unmanagedStackLink(env, stackName) },
        ]
      : [{ label: t("layout.nav.containers"), link: { ...containersLink(env), search: listSearchFor("containers", environmentId) } }]),
    { label: name },
  ];

  return (
    <DocumentTitle parts={[name]} mark={state?.tone === "bad" ? "●" : undefined}>
      <div className="grid gap-6 max-md:pb-20">
        <PageHeader
          back={<Breadcrumbs items={crumbs} back={back} />}
          title={name}
          badges={
            container &&
            state && (
              <>
                <StatePill tone={state.tone} dot title={container.statusText}>
                  {state.label === "healthy" || state.label === "unhealthy" || state.label === "starting"
                    ? t(`containers.health.${state.label}`)
                    : t(`containers.states.${state.label}`)}
                </StatePill>
                {container.isSystem && <Badge variant="outline">{t("containers.system")}</Badge>}
              </>
            )
          }
          meta={
            container && (
              <>
                <span className="font-mono">{container.image}</span>
                {stackName !== null && <span>{t("containerLogs.stackOf", { name: stackName })}</span>}
                <span>{uptime ? t("containerLogs.up", { time: uptime }) : container.statusText}</span>
                <span className="font-mono">{t("containerLogs.id", { id: container.id.slice(0, 12) })}</span>
              </>
            )
          }
          actions={container && <ContainerHeaderActions key={container.id} environmentId={environmentId} container={container} />}
          stickyActions
        />
        <ContainerTabs environmentId={environmentId} containerId={name} from={from} />
        <Outlet />
      </div>
    </DocumentTitle>
  );
}

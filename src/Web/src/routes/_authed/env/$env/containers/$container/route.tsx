import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { Link, Outlet, createFileRoute, useSearch } from "@tanstack/react-router";
import { z } from "zod";
import { useTranslation } from "react-i18next";
import { containersQuery, environmentsQuery } from "@/api/queries";
import { ContainerHeaderActions } from "@/components/containers/container-header-actions";
import { PageHeader } from "@/components/layout/page-header";
import { ContainerTabs } from "@/components/metrics/container-tabs";
import { BackLink, useBack } from "@/components/navigation/back-link";
import { Badge } from "@/components/ui/badge";
import { stateFilterOf } from "@/features/containers/model";
import { listSearchFor } from "@/features/navigation/back";
import { containersLink, stackLink } from "@/features/navigation/paths";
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

const stateVariant = { running: "default", stopped: "secondary", other: "outline" } as const;

function ContainerLayout() {
  const { t } = useTranslation();
  const { env, container: name } = Route.useParams();
  const { environmentId } = Route.useRouteContext();
  const { from } = useSearch({ strict: false }) as { from?: string };
  const environment = useSuspenseQuery(environmentsQuery).data.find((e) => e.id === environmentId);
  const containers = useQuery({ ...containersQuery(environmentId), enabled: environment?.isOnline === true });
  const container = findContainer(containers.data ?? [], name);
  const back = useBack(from, { env }, {
    link: { ...containersLink(env), search: listSearchFor("containers", environmentId) },
    label: t("containerLogs.back"),
  });

  return (
    <div className="grid gap-6">
      <PageHeader
        back={<BackLink {...back} />}
        title={name}
        badges={
          container && (
            <>
              <Badge variant={stateVariant[stateFilterOf(container.state)]}>{t(container.completed ? "containers.states.Completed" : `containers.states.${container.state}`)}</Badge>
              {container.isSystem && <Badge variant="outline">{t("containers.system")}</Badge>}
            </>
          )
        }
        meta={
          <>
            {environment && <span>{environment.name}</span>}
            {container && <span className="font-mono">{container.image}</span>}
            {container?.stackName &&
              (container.isSystem ? (
                <span>{container.stackName}</span>
              ) : (
                <Link {...stackLink(env, container.stackName)} className="hover:text-foreground underline underline-offset-4">
                  {container.stackName}
                </Link>
              ))}
            {container && <span>{container.statusText}</span>}
          </>
        }
        actions={container && <ContainerHeaderActions key={container.id} environmentId={environmentId} container={container} />}
      />
      <ContainerTabs environmentId={environmentId} containerId={name} from={from} />
      <Outlet />
    </div>
  );
}

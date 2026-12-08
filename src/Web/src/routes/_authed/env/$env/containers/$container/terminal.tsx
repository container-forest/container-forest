import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { containersQuery, environmentsQuery } from "@/api/queries";
import { ContainerTabs } from "@/components/metrics/container-tabs";
import { BackLink, useBack } from "@/components/navigation/back-link";
import { containersLink } from "@/features/navigation/paths";
import { ContainerTerminal } from "@/components/terminal/container-terminal";
import { fromSearchSchema, listSearchFor } from "@/features/navigation/back";
import { availableModes, findContainer } from "@/features/terminal/model";

const searchSchema = z.object({ from: fromSearchSchema });

export const Route = createFileRoute("/_authed/env/$env/containers/$container/terminal")({
  validateSearch: searchSchema,
  loader: ({ context }) => context.queryClient.ensureQueryData(environmentsQuery),
  component: ContainerTerminalScreen,
});

/** A shell in one container (ADR-0022); the aggregator checks every permission again when the session opens. */
function ContainerTerminalScreen() {
  const { t } = useTranslation();
  const { env, container: containerId } = Route.useParams();
  const { environmentId } = Route.useRouteContext();
  const search = Route.useSearch();
  const { data: environments } = useSuspenseQuery(environmentsQuery);
  const environment = environments.find((e) => e.id === environmentId);
  const containers = useQuery({ ...containersQuery(environmentId), enabled: environment?.isOnline === true });
  const container = findContainer(containers.data ?? [], containerId);
  const back = useBack(search.from, { env }, {
    link: { ...containersLink(env), search: listSearchFor("containers", environmentId) },
    label: t("containerLogs.back"),
  });

  return (
    <div className="grid gap-6">
      <div>
        <BackLink {...back} variant="button" />
        <h1 className="font-heading mt-2 text-2xl font-semibold break-all">{t("terminal.title", { name: containerId })}</h1>
        {environment && <p className="text-muted-foreground mt-1">{t("terminal.description", { environment: environment.name })}</p>}
      </div>
      <ContainerTabs environmentId={environmentId} containerId={containerId} active="terminal" from={search.from} />
      {environment === undefined ? (
        <p role="alert" className="text-destructive">
          {t("containerLogs.errors.environmentNotFound")}
        </p>
      ) : !environment.isOnline ? (
        <p role="status" className="text-muted-foreground">
          {t("terminal.agentOffline", { name: environment.name })}
        </p>
      ) : container !== undefined && availableModes(container).length === 0 ? (
        <p role="status" className="text-muted-foreground">
          {t("terminal.notAllowed")}
        </p>
      ) : (
        // While the list loads, or for a container it no longer has, the aggregator's answer explains itself.
        <ContainerTerminal
          environmentId={environmentId}
          containerId={container?.name ?? containerId}
          modes={container ? availableModes(container) : ["exec", "attach"]}
          canType={container?.canExec ?? true}
        />
      )}
    </div>
  );
}

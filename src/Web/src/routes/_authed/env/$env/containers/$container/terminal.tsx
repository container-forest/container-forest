import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { containersQuery, environmentsQuery } from "@/api/queries";
import { ContainerTerminal } from "@/components/terminal/container-terminal";
import { fromSearchSchema } from "@/features/navigation/back";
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
  const { container: containerId } = Route.useParams();
  const { environmentId } = Route.useRouteContext();
  const { data: environments } = useSuspenseQuery(environmentsQuery);
  const environment = environments.find((e) => e.id === environmentId);
  const containers = useQuery({ ...containersQuery(environmentId), enabled: environment?.isOnline === true });
  const container = findContainer(containers.data ?? [], containerId);

  return (
    <div className="grid gap-6">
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

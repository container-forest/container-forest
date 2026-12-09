import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { containersQuery, environmentsQuery } from "@/api/queries";
import { ContainerDetailsView } from "@/components/containers/container-details";
import { ErrorText } from "@/components/form-messages";
import { detailsVersion } from "@/features/containers/model";
import { fromSearchSchema } from "@/features/navigation/back";
import { findContainer } from "@/features/terminal/model";

export const Route = createFileRoute("/_authed/env/$env/containers/$container/details")({
  validateSearch: z.object({ from: fromSearchSchema }),
  loader: ({ context }) => context.queryClient.ensureQueryData(environmentsQuery),
  component: ContainerDetailsScreen,
});

/** docker inspect of the container: ports, mounts, networks, labels, health and environment variable names. */
function ContainerDetailsScreen() {
  const { t } = useTranslation();
  const { container: name } = Route.useParams();
  const { environmentId } = Route.useRouteContext();
  const environment = useSuspenseQuery(environmentsQuery).data.find((e) => e.id === environmentId);
  const containers = useQuery({ ...containersQuery(environmentId), enabled: environment?.isOnline === true });
  const container = findContainer(containers.data ?? [], name);

  if (environment === undefined) {
    return <ErrorText>{t("containerLogs.errors.environmentNotFound")}</ErrorText>;
  }

  if (!environment.isOnline) {
    return <ErrorText>{t("containerDetails.errors.agentOffline")}</ErrorText>;
  }

  return <ContainerDetailsView environmentId={environmentId} container={name} version={detailsVersion(container)} />;
}

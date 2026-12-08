import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { environmentsQuery } from "@/api/queries";
import { ContainerMetricsView, RangePicker } from "@/components/metrics/metrics-views";
import { metricsRanges } from "@/features/metrics/model";
import { fromSearchSchema } from "@/features/navigation/back";

const searchSchema = z.object({ range: z.enum(metricsRanges).optional().catch(undefined), from: fromSearchSchema });

export const Route = createFileRoute("/_authed/env/$env/containers/$container/metrics")({
  validateSearch: searchSchema,
  loader: ({ context }) => context.queryClient.ensureQueryData(environmentsQuery),
  component: ContainerMetricsScreen,
});

/** One container's resource usage over a range; history stays readable after the container is gone. */
function ContainerMetricsScreen() {
  const { t } = useTranslation();
  const { container: containerId } = Route.useParams();
  const { environmentId } = Route.useRouteContext();
  const search = Route.useSearch();
  const range = search.range ?? "1h";
  const navigate = Route.useNavigate();
  const { data: environments } = useSuspenseQuery(environmentsQuery);
  const environment = environments.find((e) => e.id === environmentId);

  return (
    <div className="grid gap-6">
      {environment === undefined ? (
        <p role="alert" className="text-destructive">
          {t("containerLogs.errors.environmentNotFound")}
        </p>
      ) : (
        <>
          <RangePicker value={range} onChange={(next) => void navigate({ search: { range: next }, replace: true })} />
          <ContainerMetricsView environmentId={environmentId} container={containerId} range={range} />
        </>
      )}
    </div>
  );
}

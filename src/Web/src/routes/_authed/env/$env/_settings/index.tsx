import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { environmentsQuery } from "@/api/queries";
import { EnvironmentOverview } from "@/components/environments/environment-overview";
import { EnvironmentMetricsCard } from "@/components/metrics/metrics-card";

export const Route = createFileRoute("/_authed/env/$env/_settings/")({
  component: EnvironmentOverviewTab,
});

/** The host's usage, what needs a look, counts of stacks and roles; the host's charts below. */
function EnvironmentOverviewTab() {
  const { t } = useTranslation();
  const { environmentId } = Route.useRouteContext();
  const environment = useSuspenseQuery(environmentsQuery).data.find((e) => e.id === environmentId);
  if (environment === undefined) {
    return null;
  }

  return (
    <div className="grid gap-6">
      <EnvironmentOverview environment={environment} />
      <section id="metrics" aria-label={t("environment.overview.charts")} className="scroll-mt-4">
        <EnvironmentMetricsCard environmentId={environment.id} />
      </section>
    </div>
  );
}

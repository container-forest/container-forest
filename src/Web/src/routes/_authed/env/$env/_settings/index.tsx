import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { environmentsQuery } from "@/api/queries";
import { AgentStatusCard } from "@/components/environments/environment-cards";
import { EnvironmentMetricsCard } from "@/components/metrics/metrics-card";

export const Route = createFileRoute("/_authed/env/$env/_settings/")({
  component: EnvironmentOverview,
});

/** The agent and the host's resource usage. */
function EnvironmentOverview() {
  const { environmentId } = Route.useRouteContext();
  const environment = useSuspenseQuery(environmentsQuery).data.find((e) => e.id === environmentId);
  if (environment === undefined) {
    return null;
  }

  return (
    <div className="grid gap-6">
      <AgentStatusCard environment={environment} />
      <EnvironmentMetricsCard environmentId={environment.id} />
    </div>
  );
}

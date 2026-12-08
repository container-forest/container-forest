import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { stackQuery } from "@/api/queries";
import { StackMetricsCard } from "@/components/metrics/metrics-card";
import { RecentDeploymentsCard } from "@/components/stacks/stack-cards";
import { StackContainersCard } from "@/components/stacks/stack-containers-card";
import { fromSearchSchema, originParam } from "@/features/navigation/back";

export const Route = createFileRoute("/_authed/env/$env/stacks/$stack/")({
  validateSearch: z.object({ from: fromSearchSchema }),
  component: StackOverview,
});

/** Is the stack fine: its containers, their resource usage and the latest deployments. */
function StackOverview() {
  const { t } = useTranslation();
  const { stackId } = Route.useRouteContext();
  const { data: stack } = useSuspenseQuery(stackQuery(stackId));

  return (
    <div className="grid gap-6">
      <StackContainersCard
        environmentId={stack.environmentId}
        stackName={stack.name}
        emptyText={t("stack.containers.empty")}
        from={originParam({ kind: "stack", stackName: stack.name })}
      />
      <StackMetricsCard stackId={stack.id} />
      <RecentDeploymentsCard stack={stack} />
    </div>
  );
}

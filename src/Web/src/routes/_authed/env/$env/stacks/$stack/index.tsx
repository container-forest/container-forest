import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { stackQuery } from "@/api/queries";
import { StackUsageCard } from "@/components/metrics/stack-usage-card";
import { RecentDeploymentsCard } from "@/components/stacks/stack-cards";
import { StackContainersCard } from "@/components/stacks/stack-containers-card";
import { StackSummaryCard } from "@/components/stacks/stack-summary-card";
import { fromSearchSchema, originParam } from "@/features/navigation/back";

export const Route = createFileRoute("/_authed/env/$env/stacks/$stack/")({
  validateSearch: z.object({ from: fromSearchSchema }),
  component: StackOverview,
});

/**
 * Is the stack fine: its containers and their resource usage on the left; the latest deployments and how it deploys
 * on the right (one column on narrow screens).
 */
function StackOverview() {
  const { t } = useTranslation();
  const { stackId } = Route.useRouteContext();
  const { data: stack } = useSuspenseQuery(stackQuery(stackId));

  return (
    <div className="grid items-start gap-4 lg:grid-cols-[1.65fr_1fr]">
      <div className="grid min-w-0 gap-4">
        <StackContainersCard
          environmentId={stack.environmentId}
          stackName={stack.name}
          emptyText={t("stack.containers.empty")}
          from={originParam({ kind: "stack", stackName: stack.name })}
        />
        <StackUsageCard stackId={stack.id} />
      </div>
      <div className="grid min-w-0 gap-4">
        <RecentDeploymentsCard stack={stack} />
        <StackSummaryCard stack={stack} />
      </div>
    </div>
  );
}

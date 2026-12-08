import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { environmentsQuery } from "@/api/queries";
import { ComposePolicySection } from "@/components/environments/compose-policy-section";

export const Route = createFileRoute("/_authed/env/$env/_settings/policy")({
  component: EnvironmentPolicyTab,
});

/** What the compose files of the environment may do (ADR-0012). */
function EnvironmentPolicyTab() {
  const { environmentId } = Route.useRouteContext();
  const environment = useSuspenseQuery(environmentsQuery).data.find((e) => e.id === environmentId);
  if (environment === undefined) {
    return null;
  }

  return <ComposePolicySection environmentId={environment.id} />;
}

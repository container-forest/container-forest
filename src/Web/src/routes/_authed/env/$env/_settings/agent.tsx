import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { environmentsQuery } from "@/api/queries";
import { EnrollmentSection, RemoveEnvironmentSection } from "@/components/environments/environment-cards";

export const Route = createFileRoute("/_authed/env/$env/_settings/agent")({
  component: EnvironmentAgentTab,
});

/** Enrolling, re-enrolling and revoking the agent; removing the environment (administrators only). */
function EnvironmentAgentTab() {
  const { me, environmentId } = Route.useRouteContext();
  const environment = useSuspenseQuery(environmentsQuery).data.find((e) => e.id === environmentId);
  if (environment === undefined) {
    return null;
  }

  return (
    <div className="grid gap-6">
      {/* A new key per environment drops a token shown for another one. */}
      {environment.canAdminister && <EnrollmentSection key={environment.id} environment={environment} />}
      {me.isAdmin && <RemoveEnvironmentSection environment={environment} />}
    </div>
  );
}

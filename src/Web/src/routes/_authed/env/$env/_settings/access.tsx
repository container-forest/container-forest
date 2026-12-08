import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { environmentsQuery } from "@/api/queries";
import { EnvironmentRolesSection } from "@/components/environments/environment-roles";

export const Route = createFileRoute("/_authed/env/$env/_settings/access")({
  component: EnvironmentAccessTab,
});

/** Who has which role on the environment; its administrators manage it (ADR-0012). */
function EnvironmentAccessTab() {
  const { me, environmentId } = Route.useRouteContext();
  const environment = useSuspenseQuery(environmentsQuery).data.find((e) => e.id === environmentId);
  if (environment === undefined) {
    return null;
  }

  return (environment.canAdminister && <EnvironmentRolesSection environmentId={environment.id} isAdmin={me.isAdmin} />) || null;
}

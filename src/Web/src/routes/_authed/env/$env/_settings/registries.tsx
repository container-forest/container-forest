import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { environmentsQuery } from "@/api/queries";
import { RegistryCredentialsSection } from "@/components/environments/environment-cards";

export const Route = createFileRoute("/_authed/env/$env/_settings/registries")({
  component: EnvironmentRegistriesTab,
});

/** Logins for private registries the stacks pull from. */
function EnvironmentRegistriesTab() {
  const { environmentId } = Route.useRouteContext();
  const environment = useSuspenseQuery(environmentsQuery).data.find((e) => e.id === environmentId);
  if (environment === undefined) {
    return null;
  }

  return (environment.canAdminister && <RegistryCredentialsSection environmentId={environment.id} />) || null;
}

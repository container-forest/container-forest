import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { environmentsQuery, meQuery } from "@/api/queries";
import { RecoveryKeysSection } from "@/components/keys/recovery-keys-section";

/** The recovery keys that read this environment's secrets, registering and removing them, and re-encrypting. */
export const Route = createFileRoute("/_authed/env/$env/keys/recovery")({
  component: RecoveryKeysTab,
});

function RecoveryKeysTab() {
  const { environmentId } = Route.useRouteContext();
  const { data: environments } = useSuspenseQuery(environmentsQuery);
  const me = useQuery(meQuery);
  const environment = environments.find((e) => e.id === environmentId);

  return environment && <RecoveryKeysSection environment={environment} isAdmin={me.data?.isAdmin === true} />;
}

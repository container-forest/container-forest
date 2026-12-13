import { createFileRoute, redirect } from "@tanstack/react-router";
import { environmentsQuery } from "@/api/queries";

/** The old `/environments/<id>`: the environment's page under its slug. */
export const Route = createFileRoute("/_authed/environments/$environmentId")({
  beforeLoad: async ({ context, params }) => {
    const environments = await context.queryClient.ensureQueryData(environmentsQuery);
    const environment = environments.find((e) => e.id === params.environmentId);
    throw environment === undefined
      ? redirect({ to: "/environments", replace: true })
      : redirect({ to: "/env/$env", params: { env: environment.slug }, replace: true });
  },
});

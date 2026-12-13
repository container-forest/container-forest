import { createFileRoute, redirect } from "@tanstack/react-router";
import { deploymentQuery } from "@/api/queries";
import { stackPathFor } from "@/features/navigation/legacy";
import { deploymentLink } from "@/features/navigation/paths";

/** The old `/deployments/<id>`: the deployment by its stack and number. */
export const Route = createFileRoute("/_authed/deployments/$deploymentId")({
  beforeLoad: async ({ context, params }) => {
    const deployment = await context.queryClient.ensureQueryData(deploymentQuery(params.deploymentId)).catch(() => undefined);
    if (deployment === undefined) {
      throw redirect({ to: "/", replace: true });
    }

    const { env, stack } = await stackPathFor(context.queryClient, deployment.stackId);
    throw redirect({ ...deploymentLink(env, stack, deployment.number), replace: true });
  },
});

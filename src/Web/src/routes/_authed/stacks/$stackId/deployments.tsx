import { createFileRoute, redirect } from "@tanstack/react-router";
import { stackPathFor } from "@/features/navigation/legacy";

/** The old `/stacks/<id>/deployments`: the stack's deployment history by name. */
export const Route = createFileRoute("/_authed/stacks/$stackId/deployments")({
  beforeLoad: async ({ context, params }) => {
    const { env, stack } = await stackPathFor(context.queryClient, params.stackId);
    throw redirect({ to: "/env/$env/stacks/$stack/deployments", params: { env, stack }, replace: true });
  },
});

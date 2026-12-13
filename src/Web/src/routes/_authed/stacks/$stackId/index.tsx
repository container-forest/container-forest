import { createFileRoute, redirect } from "@tanstack/react-router";
import { stackPathFor } from "@/features/navigation/legacy";

/** The old `/stacks/<id>`: the stack's page by name. */
export const Route = createFileRoute("/_authed/stacks/$stackId/")({
  beforeLoad: async ({ context, params }) => {
    const { env, stack } = await stackPathFor(context.queryClient, params.stackId);
    throw redirect({ to: "/env/$env/stacks/$stack", params: { env, stack }, replace: true });
  },
});

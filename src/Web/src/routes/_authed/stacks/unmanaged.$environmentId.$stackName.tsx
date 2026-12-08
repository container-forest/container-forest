import { createFileRoute, redirect } from "@tanstack/react-router";
import { environmentSlugFor } from "@/features/navigation/legacy";

/** The old `/stacks/unmanaged/<environment id>/<name>`: the unmanaged stack under its environment's path. */
export const Route = createFileRoute("/_authed/stacks/unmanaged/$environmentId/$stackName")({
  beforeLoad: async ({ context, params }) => {
    const env = await environmentSlugFor(context.queryClient, params.environmentId);
    throw env === undefined
      ? redirect({ to: "/", replace: true })
      : redirect({ to: "/env/$env/unmanaged/$stackName", params: { env, stackName: params.stackName }, replace: true });
  },
});

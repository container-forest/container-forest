import { createFileRoute, redirect } from "@tanstack/react-router";
import { z } from "zod";
import { environmentSlugFor } from "@/features/navigation/legacy";

/** The old `/containers/<environment id>/<name>/metrics`: the same tab under the environment's path. */
export const Route = createFileRoute("/_authed/containers_/$environmentId/$containerId/metrics")({
  validateSearch: z.object({}).passthrough(),
  beforeLoad: async ({ context, params, search }) => {
    const env = await environmentSlugFor(context.queryClient, params.environmentId);
    throw env === undefined
      ? redirect({ to: "/", replace: true })
      : redirect({ to: "/env/$env/containers/$container/metrics", params: { env, container: params.containerId }, search, replace: true });
  },
});

import { createFileRoute, redirect } from "@tanstack/react-router";
import { legacyContainersSearchSchema } from "@/features/containers/model";
import { environmentSlugFor } from "@/features/navigation/legacy";

/** The old `/containers?environment=<id>`: the environment's containers, with the same filters. */
export const Route = createFileRoute("/_authed/containers")({
  validateSearch: legacyContainersSearchSchema,
  beforeLoad: async ({ context, search: { environment, ...filters } }) => {
    const env = await environmentSlugFor(context.queryClient, environment);
    throw env === undefined
      ? redirect({ to: "/", replace: true })
      : redirect({ to: "/env/$env/containers", params: { env }, search: filters, replace: true });
  },
});

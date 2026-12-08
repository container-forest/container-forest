import { createFileRoute, redirect } from "@tanstack/react-router";
import { environmentSlugFor } from "@/features/navigation/legacy";
import { legacyStacksSearchSchema } from "@/features/stacks/model";

/** The old `/stacks?environment=<id>`: the environment's stacks, with the same filters. */
export const Route = createFileRoute("/_authed/stacks/")({
  validateSearch: legacyStacksSearchSchema,
  beforeLoad: async ({ context, search: { environment, ...filters } }) => {
    const env = await environmentSlugFor(context.queryClient, environment);
    throw env === undefined
      ? redirect({ to: "/", replace: true })
      : redirect({ to: "/env/$env/stacks", params: { env }, search: filters, replace: true });
  },
});

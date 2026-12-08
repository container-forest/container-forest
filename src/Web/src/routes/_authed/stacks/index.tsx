import { createFileRoute, redirect } from "@tanstack/react-router";
import { environmentSlugFor } from "@/features/navigation/legacy";
import { legacyStacksSearchSchema, stacksSearchOfLegacy } from "@/features/stacks/model";

/** The old `/stacks?environment=<id>`: the environment's stacks, with the same filters. */
export const Route = createFileRoute("/_authed/stacks/")({
  validateSearch: legacyStacksSearchSchema,
  beforeLoad: async ({ context, search }) => {
    const env = await environmentSlugFor(context.queryClient, search.environment);
    throw env === undefined
      ? redirect({ to: "/", replace: true })
      : redirect({ to: "/env/$env/stacks", params: { env }, search: stacksSearchOfLegacy(search), replace: true });
  },
});

import { createFileRoute, redirect } from "@tanstack/react-router";
import { z } from "zod";
import { environmentSlugFor } from "@/features/navigation/legacy";

/** The old `/keys?environment=<id>`: the environment's keys. */
export const Route = createFileRoute("/_authed/keys")({
  validateSearch: z.object({ environment: z.string().optional().catch(undefined) }),
  beforeLoad: async ({ context, search }) => {
    const env = await environmentSlugFor(context.queryClient, search.environment);
    throw env === undefined
      ? redirect({ to: "/", replace: true })
      : redirect({ to: "/env/$env/keys", params: { env }, replace: true });
  },
});

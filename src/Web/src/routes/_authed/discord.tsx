import { createFileRoute, redirect } from "@tanstack/react-router";
import { z } from "zod";

/**
 * The old `/discord`, which moved to `/me/discord`. The aggregator still sends Discord's sign-in back here with
 * `linked` or `error`, so the search goes along.
 */
export const Route = createFileRoute("/_authed/discord")({
  validateSearch: z.object({}).passthrough(),
  beforeLoad: ({ search }) => {
    throw redirect({ to: "/me/discord", search, replace: true });
  },
});

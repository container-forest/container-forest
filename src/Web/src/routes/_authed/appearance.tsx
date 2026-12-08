import { createFileRoute, redirect } from "@tanstack/react-router";

/** The old `/appearance`, which moved to `/me/appearance`. */
export const Route = createFileRoute("/_authed/appearance")({
  beforeLoad: () => {
    throw redirect({ to: "/me/appearance", replace: true });
  },
});

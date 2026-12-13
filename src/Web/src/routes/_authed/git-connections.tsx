import { createFileRoute, redirect } from "@tanstack/react-router";

/** The old `/git-connections`, which moved to `/repositories/connections`. */
export const Route = createFileRoute("/_authed/git-connections")({
  beforeLoad: () => {
    throw redirect({ to: "/repositories/connections", replace: true });
  },
});

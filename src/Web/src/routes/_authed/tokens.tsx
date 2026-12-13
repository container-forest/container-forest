import { createFileRoute, redirect } from "@tanstack/react-router";

/** The old `/tokens`, which moved to `/me/tokens`. */
export const Route = createFileRoute("/_authed/tokens")({
  beforeLoad: () => {
    throw redirect({ to: "/me/tokens", replace: true });
  },
});

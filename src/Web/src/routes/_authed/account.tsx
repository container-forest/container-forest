import { createFileRoute, redirect } from "@tanstack/react-router";

/** The old `/account`, which moved to `/me`. */
export const Route = createFileRoute("/_authed/account")({
  beforeLoad: () => {
    throw redirect({ to: "/me", replace: true });
  },
});

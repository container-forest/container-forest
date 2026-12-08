import { createFileRoute, redirect } from "@tanstack/react-router";

/** The old `/terminals`, which moved to `/audit/terminals`. */
export const Route = createFileRoute("/_authed/terminals")({
  beforeLoad: () => {
    throw redirect({ to: "/audit/terminals", replace: true });
  },
});

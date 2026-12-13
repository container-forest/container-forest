import { createFileRoute, redirect } from "@tanstack/react-router";

/** The system settings open on their first section. */
export const Route = createFileRoute("/_authed/admin/settings/")({
  beforeLoad: () => {
    throw redirect({ to: "/admin/settings/sign-in", replace: true });
  },
});

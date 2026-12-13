import { createFileRoute, redirect } from "@tanstack/react-router";

/** The old `/backup`: backup is a section of the system settings now. */
export const Route = createFileRoute("/_authed/backup")({
  beforeLoad: () => {
    throw redirect({ to: "/admin/settings/backup", replace: true });
  },
});

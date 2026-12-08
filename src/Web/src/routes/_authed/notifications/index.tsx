import { createFileRoute, redirect } from "@tanstack/react-router";

/** The sidebar links to /notifications; the rules grid answers "who hears about what" first. */
export const Route = createFileRoute("/_authed/notifications/")({
  beforeLoad: () => {
    throw redirect({ to: "/notifications/rules", replace: true });
  },
});

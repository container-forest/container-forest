import { createFileRoute, redirect } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { environmentSlugFor } from "@/features/navigation/legacy";

/** The start page is the stacks of the environment the user worked with last, or of the first one. */
export const Route = createFileRoute("/_authed/")({
  beforeLoad: async ({ context }) => {
    const env = await environmentSlugFor(context.queryClient, undefined);
    if (env !== undefined) {
      throw redirect({ to: "/env/$env/stacks", params: { env }, replace: true });
    }
  },
  component: NoEnvironments,
});

/** A user who sees no environment yet: an administrator has to add one or give them a role. */
function NoEnvironments() {
  const { t } = useTranslation();
  return <p className="text-muted-foreground">{t("stacks.noEnvironments")}</p>;
}

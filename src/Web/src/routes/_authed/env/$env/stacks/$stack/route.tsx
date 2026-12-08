import { Outlet, createFileRoute, notFound } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { stacksQuery } from "@/api/queries";

/**
 * A managed stack's pages: `/env/<slug>/stacks/<name>/…`. Stack names are unique within an environment; the id the
 * API takes comes from the environment's stack list (`stackId` in the route context).
 */
export const Route = createFileRoute("/_authed/env/$env/stacks/$stack")({
  beforeLoad: async ({ context, params }) => {
    const find = (stacks: { id: string; name: string }[]) => stacks.find((s) => s.name === params.stack);
    // A stack created a moment ago may be missing from the cached list: ask once more before giving up.
    const stack =
      find(await context.queryClient.ensureQueryData(stacksQuery(context.environmentId))) ??
      find(await context.queryClient.fetchQuery(stacksQuery(context.environmentId)));
    if (stack === undefined) {
      throw notFound();
    }

    return { stackId: stack.id };
  },
  component: Outlet,
  notFoundComponent: StackNotFound,
});

function StackNotFound() {
  const { t } = useTranslation();
  return (
    <p role="alert" className="text-destructive">
      {t("navigation.stackNotFound")}
    </p>
  );
}

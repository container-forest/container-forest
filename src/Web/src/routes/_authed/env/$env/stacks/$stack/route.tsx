import { useSuspenseQuery } from "@tanstack/react-query";
import { Outlet, createFileRoute, notFound, useMatch, useSearch } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { stackQuery, stacksQuery } from "@/api/queries";
import { type RouteTab, RouteTabs } from "@/components/layout/route-tabs";
import { useBack } from "@/components/navigation/back-link";
import { StackHeader } from "@/components/stacks/stack-header";
import { StackLoadError } from "@/components/stacks/stack-cards";
import { listSearchFor } from "@/features/navigation/back";
import { stacksLink } from "@/features/navigation/paths";
import { type StackTab, visibleStackTabs } from "@/features/stacks/model";

/**
 * A managed stack's pages: `/env/<slug>/stacks/<name>/…`. Stack names are unique within an environment; the id the
 * API takes comes from the environment's stack list (`stackId` in the route context). Every tab shares the header;
 * a single deployment's page has its own.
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
  loader: ({ context }) => context.queryClient.ensureQueryData(stackQuery(context.stackId)),
  component: StackLayout,
  errorComponent: StackLoadError,
  notFoundComponent: StackNotFound,
});

const tabPaths = {
  overview: "/env/$env/stacks/$stack",
  deployments: "/env/$env/stacks/$stack/deployments",
  secrets: "/env/$env/stacks/$stack/secrets",
  automation: "/env/$env/stacks/$stack/automation",
  policy: "/env/$env/stacks/$stack/policy",
  settings: "/env/$env/stacks/$stack/settings",
} as const satisfies Record<StackTab, string>;

function StackLayout() {
  const { t } = useTranslation();
  const { stackId } = Route.useRouteContext();
  const { env, stack: name } = Route.useParams();
  const { data: stack } = useSuspenseQuery(stackQuery(stackId));
  const deployment = useMatch({ from: "/_authed/env/$env/stacks/$stack/deployments/$number", shouldThrow: false });
  const { from } = useSearch({ strict: false }) as { from?: string };
  const back = useBack(from, { env }, {
    link: { ...stacksLink(env), search: listSearchFor("stacks", stack.environmentId) },
    label: t("stack.back"),
  });

  if (deployment !== undefined) {
    return <Outlet />;
  }

  const tabs: RouteTab[] = visibleStackTabs(stack).map((tab) => ({
    key: tab,
    label: t(`stack.tabs.${tab}`),
    link: { to: tabPaths[tab], params: { env, stack: name } },
    exact: tab === "overview",
  }));

  return (
    <div className="mx-auto grid w-full max-w-5xl gap-6">
      <StackHeader stack={stack} back={back} />
      <RouteTabs label={t("stack.tabs.label")} tabs={tabs} />
      <Outlet />
    </div>
  );
}

function StackNotFound() {
  const { t } = useTranslation();
  return (
    <p role="alert" className="text-destructive">
      {t("navigation.stackNotFound")}
    </p>
  );
}

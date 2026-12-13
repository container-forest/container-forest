import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { Outlet, createFileRoute, notFound, useMatch, useSearch } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { containersQuery, deploymentsQuery, environmentsQuery, stackQuery, stackSecretsQuery, stacksQuery } from "@/api/queries";
import { Breadcrumbs } from "@/components/layout/breadcrumbs";
import { DocumentTitle } from "@/components/layout/document-title";
import { type RouteTab, RouteTabs } from "@/components/layout/route-tabs";
import { useOriginBack } from "@/components/navigation/back-link";
import { StackHeader } from "@/components/stacks/stack-header";
import { StackLoadError } from "@/components/stacks/stack-cards";
import { listSearchFor } from "@/features/navigation/back";
import { environmentLink, stacksLink } from "@/features/navigation/paths";
import { stackTitleMark } from "@/features/navigation/document-title";
import { type StackTab, stackStatusOf, visibleStackTabs } from "@/features/stacks/model";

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
  compose: "/env/$env/stacks/$stack/compose",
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
  const back = useOriginBack(from, { env });
  const environment = useSuspenseQuery(environmentsQuery).data.find((e) => e.id === stack.environmentId);
  const visible = visibleStackTabs(stack);
  const secrets = useQuery({ ...stackSecretsQuery(stack.id), enabled: visible.includes("secrets") && deployment === undefined });
  const deployments = useQuery(deploymentsQuery(stack.id));
  const containers = useQuery(containersQuery(stack.environmentId));
  const status = stackStatusOf(stack, deployments.data, containers.isSuccess ? containers.data : undefined);

  if (deployment !== undefined) {
    return (
      <DocumentTitle parts={[stack.name]}>
        <Outlet />
      </DocumentTitle>
    );
  }

  const tabs: RouteTab[] = visible.map((tab) => ({
    key: tab,
    label: t(`stack.tabs.${tab}`),
    link: { to: tabPaths[tab], params: { env, stack: name } },
    exact: tab === "overview",
    ...(tab === "secrets" && secrets.data ? { count: secrets.data.files.length } : {}),
    ...(tab === "automation" && stack.heldCommit ? { count: t("stack.tabs.paused"), tone: "warn" as const } : {}),
  }));
  const crumbs = (
    <Breadcrumbs
      back={back}
      items={[
        { label: environment?.name ?? env, link: environmentLink(env) },
        { label: t("layout.nav.stacks"), link: { ...stacksLink(env), search: listSearchFor("stacks", stack.environmentId) } },
        { label: stack.name },
      ]}
    />
  );

  return (
    <DocumentTitle parts={[stack.name]} mark={stackTitleMark(status.kind)}>
      <div className="mx-auto grid w-full max-w-5xl gap-6 max-md:pb-20">
        <StackHeader stack={stack} crumbs={crumbs} />
        <RouteTabs label={t("stack.tabs.label")} tabs={tabs} />
        <Outlet />
      </div>
    </DocumentTitle>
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

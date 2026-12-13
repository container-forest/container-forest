import { Outlet, createFileRoute } from "@tanstack/react-router";
import { useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { gitConnectionsQuery, repositoriesQuery } from "@/api/queries";
import { DocumentTitle } from "@/components/layout/document-title";
import { type RouteTab, RouteTabs } from "@/components/layout/route-tabs";

/** Repositories and, for administrators, the git connections they come through: one page with two tabs. */
export const Route = createFileRoute("/_authed/repositories")({
  component: RepositoriesLayout,
});

function RepositoriesLayout() {
  const { t } = useTranslation();
  const { me } = Route.useRouteContext();
  const repositories = useQuery(repositoriesQuery).data;
  const connections = useQuery({ ...gitConnectionsQuery, enabled: me.isAdmin }).data;
  const tabs: RouteTab[] = [
    { key: "repositories", label: t("repositories.title"), link: { to: "/repositories" }, exact: true, count: repositories?.length },
    // Only a convenience: the aggregator refuses non-administrators anyway.
    ...(me.isAdmin
      ? [{ key: "connections", label: t("repositories.connections"), link: { to: "/repositories/connections" }, count: connections?.length } as RouteTab]
      : []),
  ];

  return (
    <DocumentTitle parts={[t("repositories.title")]}>
      <div className="grid gap-6">
        <div className="grid gap-1">
          <h1 className="font-heading text-[26px] font-bold tracking-tight">{t("repositories.title")}</h1>
          <p className="text-muted-foreground text-[13px]">{t("repositories.subtitle")}</p>
        </div>
        {tabs.length > 1 && <RouteTabs label={t("repositories.tabs")} tabs={tabs} />}
        <Outlet />
      </div>
    </DocumentTitle>
  );
}

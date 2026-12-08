import { Outlet, createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { type RouteTab, RouteTabs } from "@/components/layout/route-tabs";

/** Repositories and, for administrators, the git connections they come through: one page with two tabs. */
export const Route = createFileRoute("/_authed/repositories")({
  component: RepositoriesLayout,
});

function RepositoriesLayout() {
  const { t } = useTranslation();
  const { me } = Route.useRouteContext();
  const tabs: RouteTab[] = [
    { key: "repositories", label: t("repositories.title"), link: { to: "/repositories" }, exact: true },
    // Only a convenience: the aggregator refuses non-administrators anyway.
    ...(me.isAdmin ? [{ key: "connections", label: t("gitConnections.title"), link: { to: "/repositories/connections" } } as RouteTab] : []),
  ];

  return (
    <div className="grid gap-6">
      <h1 className="font-heading text-2xl font-semibold">{t("repositories.title")}</h1>
      {tabs.length > 1 && <RouteTabs label={t("repositories.tabs")} tabs={tabs} />}
      <Outlet />
    </div>
  );
}

import { Outlet, createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { type RouteTab, RouteTabs } from "@/components/layout/route-tabs";

/** What happened (the log) and what is happening (open terminals), for administrators: one page with two tabs. */
export const Route = createFileRoute("/_authed/audit")({
  component: AuditLayout,
});

function AuditLayout() {
  const { t } = useTranslation();
  const tabs: RouteTab[] = [
    { key: "log", label: t("audit.tabs.log"), link: { to: "/audit" }, exact: true },
    { key: "terminals", label: t("openTerminals.title"), link: { to: "/audit/terminals" } },
  ];

  return (
    <div className="grid gap-6">
      <h1 className="font-heading text-2xl font-semibold">{t("audit.title")}</h1>
      <RouteTabs label={t("audit.tabs.label")} tabs={tabs} />
      <Outlet />
    </div>
  );
}

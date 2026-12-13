import { useQuery } from "@tanstack/react-query";
import { Outlet, createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { openTerminalsQuery } from "@/api/queries";
import { DocumentTitle } from "@/components/layout/document-title";
import { type RouteTab, RouteTabs } from "@/components/layout/route-tabs";

/** What happened (the log) and what is happening (open terminals), for administrators: one page with two tabs. */
export const Route = createFileRoute("/_authed/audit")({
  component: AuditLayout,
});

function AuditLayout() {
  const { t } = useTranslation();
  // Sessions open and close without an event: reading every few seconds is enough for a count.
  const terminals = useQuery({
    ...openTerminalsQuery,
    refetchInterval: 15_000,
  }).data;
  const tabs: RouteTab[] = [
    {
      key: "log",
      label: t("audit.tabs.log"),
      link: { to: "/audit" },
      exact: true,
    },
    {
      key: "terminals",
      label: t("audit.tabs.sessions"),
      link: { to: "/audit/terminals" },
      count: terminals?.length,
    },
  ];

  return (
    <DocumentTitle parts={[t("audit.title")]}>
      <div className="grid gap-5">
        <div className="grid gap-1">
          <h1 className="font-heading text-[26px] font-bold tracking-tight">{t("audit.title")}</h1>
          <p className="text-muted-foreground text-[13px]">{t("audit.subtitle")}</p>
        </div>
        <RouteTabs label={t("audit.tabs.label")} tabs={tabs} />
        <Outlet />
      </div>
    </DocumentTitle>
  );
}

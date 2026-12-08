import { useQueries, useQuery } from "@tanstack/react-query";
import { Outlet, createFileRoute, useMatchRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { notificationChannelsQuery, notificationRulesQuery, notificationsQuery } from "@/api/queries";
import { useNow } from "@/components/home/home-cards";
import { type RouteTab, RouteTabs } from "@/components/layout/route-tabs";
import { Badge } from "@/components/ui/badge";
import { formatAgo } from "@/lib/format";

export const Route = createFileRoute("/_authed/notifications")({
  component: NotificationsLayout,
});

/**
 * Who hears about what (the rules grid), the channels, and the history: tabs of one page. A channel's own page
 * keeps its header, without the tabs.
 */
function NotificationsLayout() {
  const { t, i18n } = useTranslation();
  const now = useNow();
  const matchRoute = useMatchRoute();
  // The newest notification, for "last sent"; notification events keep the list fresh.
  const latest = useQuery(notificationsQuery(1)).data?.[0];
  const channels = useQuery(notificationChannelsQuery);
  const rules = useQueries({ queries: (channels.data ?? []).map((c) => notificationRulesQuery(c.id)) });

  if (matchRoute({ to: "/notifications/channels/$channelId" })) {
    return <Outlet />;
  }

  const ruleCount = rules.every((r) => r.data) ? rules.reduce((sum, r) => sum + (r.data?.length ?? 0), 0) : undefined;
  const tabs: RouteTab[] = [
    { key: "rules", label: t("notifications.tabs.rules"), link: { to: "/notifications/rules" } },
    {
      key: "channels",
      label: (
        <>
          {t("notifications.tabs.channels")}
          {channels.data && (
            <Badge variant="secondary" className="h-5 min-w-5 px-1.5 tabular-nums">
              {channels.data.length}
            </Badge>
          )}
        </>
      ),
      link: { to: "/notifications/channels" },
    },
    { key: "history", label: t("notifications.tabs.history"), link: { to: "/notifications/history" } },
  ];

  return (
    <div className="grid grid-cols-1 gap-6">
      <div className="grid gap-1.5">
        <h1 className="font-heading text-2xl font-semibold">{t("notifications.title")}</h1>
        {channels.data && (
          <p className="text-muted-foreground flex flex-wrap gap-x-3 text-sm">
            <span>{t("notifications.summary.channels", { count: channels.data.length })}</span>
            {ruleCount !== undefined && <span>{t("notifications.summary.rules", { count: ruleCount })}</span>}
            {latest && (
              <span className={latest.status === "Failed" ? "text-destructive" : undefined}>
                {t(latest.status === "Failed" ? "notifications.summary.lastFailed" : "notifications.summary.last", {
                  when: formatAgo(latest.finishedAt ?? latest.occurredAt, now, i18n.resolvedLanguage),
                })}
              </span>
            )}
          </p>
        )}
      </div>
      <RouteTabs label={t("notifications.tabs.label")} tabs={tabs} />
      <Outlet />
    </div>
  );
}

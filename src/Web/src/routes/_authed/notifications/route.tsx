import { useQueries, useQuery } from "@tanstack/react-query";
import { Outlet, createFileRoute, useMatchRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { notificationChannelsQuery, notificationRulesQuery, notificationsQuery } from "@/api/queries";
import { useNow } from "@/components/home/home-cards";
import { DocumentTitle } from "@/components/layout/document-title";
import { type RouteTab, RouteTabs } from "@/components/layout/route-tabs";
import { CreateChannelDialog } from "@/components/notifications/channel-dialog";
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
    return (
      <DocumentTitle parts={[t("notifications.title")]}>
        <Outlet />
      </DocumentTitle>
    );
  }

  const ruleCount = rules.every((r) => r.data) ? rules.reduce((sum, r) => sum + (r.data?.length ?? 0), 0) : undefined;
  const tabs: RouteTab[] = [
    { key: "rules", label: t("notifications.tabs.rules"), link: { to: "/notifications/rules" } },
    {
      key: "channels",
      label: t("notifications.tabs.channels"),
      count: channels.data?.length,
      link: { to: "/notifications/channels" },
    },
    { key: "history", label: t("notifications.tabs.history"), link: { to: "/notifications/history" } },
  ];

  return (
    <DocumentTitle parts={[t("notifications.title")]}>
      <div className="grid grid-cols-1 gap-6">
        <div className="flex flex-wrap items-start justify-between gap-4">
        <div className="grid gap-1">
          <h1 className="font-heading text-[26px] font-bold tracking-tight">{t("notifications.title")}</h1>
          {channels.data && (
            <p className="text-muted-foreground flex flex-wrap gap-x-3.5 text-[13px]">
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
          <CreateChannelDialog />
        </div>
        <RouteTabs label={t("notifications.tabs.label")} tabs={tabs} />
        <Outlet />
      </div>
    </DocumentTitle>
  );
}

import { useSuspenseQuery } from "@tanstack/react-query";
import { Outlet, createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { userQuery } from "@/api/queries";
import { DocumentTitle } from "@/components/layout/document-title";
import { PageHeader } from "@/components/layout/page-header";
import { type RouteTab, RouteTabs } from "@/components/layout/route-tabs";
import { Breadcrumbs, type Crumb } from "@/components/layout/breadcrumbs";
import { useOriginBack } from "@/components/navigation/back-link";
import { UserLoadError } from "@/components/users/user-cards";
import { UserAvatar, UserKindBadge, UserStatusBadge } from "@/components/users/user-badges";
import { userStatus } from "@/lib/users";
import { fromSearchSchema, rememberedListSearch } from "@/features/navigation/back";
import { formatDate } from "@/lib/format";

export const Route = createFileRoute("/_authed/users/$userId")({
  validateSearch: z.object({ from: fromSearchSchema }),
  loader: ({ context, params }) => context.queryClient.ensureQueryData(userQuery(params.userId)),
  component: UserLayout,
  errorComponent: UserLoadError,
});

const tabs = [
  { key: "profile", to: "/users/$userId", exact: true },
  { key: "roles", to: "/users/$userId/roles" },
  { key: "security", to: "/users/$userId/security" },
  { key: "tokens", to: "/users/$userId/tokens" },
] as const;

/** One user, administrators only: a header with their state, and tabs for the profile, roles, security and tokens. */
function UserLayout() {
  const { t, i18n } = useTranslation();
  const { userId } = Route.useParams();
  const { data } = useSuspenseQuery(userQuery(userId));
  const { user } = data;
  const now = new Date();
  const back = useOriginBack(Route.useSearch().from, {});
  const routeTabs: RouteTab[] = tabs.map((tab) => ({
    key: tab.key,
    label: t(`user.tabs.${tab.key}`),
    link: { to: tab.to, params: { userId } },
    exact: "exact" in tab,
    count: tab.key === "roles" ? data.roleAssignments.length : undefined,
  }));
  const crumbs: Crumb[] = [
    { label: t("layout.nav.users"), link: { to: "/users", search: rememberedListSearch("users") ?? {} } },
    { label: user.userName },
  ];

  return (
    <DocumentTitle parts={[user.userName, t("layout.nav.users")]}>
      <div className="mx-auto grid w-full max-w-4xl gap-6">
        <PageHeader
          back={<Breadcrumbs items={crumbs} back={back} />}
          title={
            <span className="flex items-center gap-3">
              <UserAvatar name={user.userName} className="size-11 text-lg" />
              {user.userName}
            </span>
          }
          badges={
            <>
              <UserKindBadge user={user} />
              {userStatus(user, now) !== "active" && <UserStatusBadge user={user} now={now} />}
            </>
          }
          meta={
            <>
              <span>{t("user.createdAt", { date: formatDate(user.createdAt, i18n.resolvedLanguage) })}</span>
              {user.isActive && (
                <span className={user.twoFactorEnabled ? undefined : "text-warn"}>
                  {user.twoFactorEnabled ? t("myAccount.twoFactorOn") : t("myAccount.twoFactorOff")}
                </span>
              )}
            </>
          }
        />
        <RouteTabs label={t("user.tabs.label")} tabs={routeTabs} />
        <Outlet />
      </div>
    </DocumentTitle>
  );
}

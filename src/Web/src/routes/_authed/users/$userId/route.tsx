import { useSuspenseQuery } from "@tanstack/react-query";
import { Outlet, createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { userQuery } from "@/api/queries";
import { PageHeader } from "@/components/layout/page-header";
import { type RouteTab, RouteTabs } from "@/components/layout/route-tabs";
import { BackLink, useBack } from "@/components/navigation/back-link";
import { UserLoadError } from "@/components/users/user-cards";
import { UserKindBadge, UserStatusBadge, UserTwoFactorBadge } from "@/components/users/user-badges";
import { fromSearchSchema, rememberedListSearch } from "@/features/navigation/back";
import { formatDateTime } from "@/lib/format";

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
  const back = useBack(Route.useSearch().from, {}, { link: { to: "/users", search: rememberedListSearch("users") ?? {} }, label: t("user.back") });
  const routeTabs: RouteTab[] = tabs.map((tab) => ({
    key: tab.key,
    label: t(`user.tabs.${tab.key}`),
    link: { to: tab.to, params: { userId } },
    exact: "exact" in tab,
  }));

  return (
    <div className="mx-auto grid w-full max-w-4xl gap-6">
      <PageHeader
        back={<BackLink {...back} />}
        title={user.userName}
        badges={
          <>
            <UserKindBadge user={user} />
            <UserTwoFactorBadge user={user} />
            <UserStatusBadge user={user} now={now} />
          </>
        }
        meta={t("user.createdAt", { date: formatDateTime(user.createdAt, i18n.resolvedLanguage) })}
      />
      <RouteTabs label={t("user.tabs.label")} tabs={routeTabs} />
      <Outlet />
    </div>
  );
}

import { useSuspenseQuery } from "@tanstack/react-query";
import { Outlet, createFileRoute, notFound, redirect } from "@tanstack/react-router";
import { useEffect } from "react";
import { useTranslation } from "react-i18next";
import { environmentsQuery } from "@/api/queries";
import { DocumentTitle } from "@/components/layout/document-title";
import { matchEnvironmentSlug, withEnvironmentSlug } from "@/features/navigation/paths";
import { rememberEnvironment } from "@/features/navigation/model";

/**
 * Every page about one environment: `/env/<slug>/…`. The slug resolves to the environment's id here, once, for the
 * pages below (`environmentId` in the route context); a former slug redirects to the current one.
 */
export const Route = createFileRoute("/_authed/env/$env")({
  beforeLoad: async ({ context, params, location }) => {
    let match = matchEnvironmentSlug(await context.queryClient.ensureQueryData(environmentsQuery), params.env);
    if (match.kind !== "found") {
      // The cached list may predate the environment (just created) or its new slug: ask once more.
      match = matchEnvironmentSlug(await context.queryClient.fetchQuery(environmentsQuery), params.env);
    }
    if (match.kind === "moved") {
      throw redirect({ href: withEnvironmentSlug(location.href, params.env, match.slug), replace: true });
    }
    if (match.kind === "missing") {
      throw notFound();
    }

    return { environmentId: match.environment.id };
  },
  component: EnvironmentLayout,
  notFoundComponent: EnvironmentNotFound,
});

function EnvironmentLayout() {
  const { environmentId } = Route.useRouteContext();
  const environment = useSuspenseQuery(environmentsQuery).data.find((e) => e.id === environmentId);
  useEffect(() => rememberEnvironment(environmentId), [environmentId]);
  return (
    <DocumentTitle parts={[environment?.name]}>
      <Outlet />
    </DocumentTitle>
  );
}

function EnvironmentNotFound() {
  const { t } = useTranslation();
  return (
    <p role="alert" className="text-destructive">
      {t("navigation.environmentNotFound")}
    </p>
  );
}

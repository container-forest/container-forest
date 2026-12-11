import type { QueryClient } from "@tanstack/react-query";
import { ReactQueryDevtools } from "@tanstack/react-query-devtools";
import { Outlet, createRootRouteWithContext } from "@tanstack/react-router";
import { TanStackRouterDevtools } from "@tanstack/react-router-devtools";
import { useTranslation } from "react-i18next";
import { DocumentTitle } from "@/components/layout/document-title";
import { SeasonalBackdrop } from "@/components/seasons/seasonal-backdrop";

export interface RouterContext {
  queryClient: QueryClient;
}

export const Route = createRootRouteWithContext<RouterContext>()({
  component: Root,
  notFoundComponent: NotFound,
});

function NotFound() {
  const { t } = useTranslation();

  return (
    <p className="p-6">
      <DocumentTitle parts={[t("app.notFoundTitle")]} />
      {t("app.notFound")}
    </p>
  );
}

function Root() {
  return (
    <>
      <SeasonalBackdrop />
      <Outlet />
      {import.meta.env.DEV && (
        <>
          <TanStackRouterDevtools position="bottom-right" />
          <ReactQueryDevtools buttonPosition="bottom-left" />
        </>
      )}
    </>
  );
}

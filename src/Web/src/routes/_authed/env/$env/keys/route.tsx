import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { type ErrorComponentProps, Outlet, createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { ageKeysQuery, environmentsQuery, recoveryKeysQuery } from "@/api/queries";
import { ErrorText } from "@/components/form-messages";
import { type RouteTab, RouteTabs } from "@/components/layout/route-tabs";
import { Badge } from "@/components/ui/badge";
import { recoveryKeysFor } from "@/features/keys/model";
import { describeError } from "@/features/stacks/model";

/** An environment's age keys and the recovery keys that read its secrets, on two tabs. */
export const Route = createFileRoute("/_authed/env/$env/keys")({
  component: KeysLayout,
  errorComponent: KeysLoadError,
});

function KeysLayout() {
  const { t } = useTranslation();
  const { environmentId } = Route.useRouteContext();
  const { env } = Route.useParams();
  const { data: environments } = useSuspenseQuery(environmentsQuery);
  const environment = environments.find((e) => e.id === environmentId);
  const keys = useQuery(ageKeysQuery(environmentId));
  const recovery = useQuery(recoveryKeysQuery);
  const recoveryCount = recovery.data ? recoveryKeysFor(recovery.data, environmentId).filter((k) => k.removedAt == null).length : undefined;

  const count = (n: number | undefined) =>
    n !== undefined && (
      <Badge variant="secondary" className="h-5 min-w-5 px-1.5 tabular-nums">
        {n}
      </Badge>
    );
  const tabs: RouteTab[] = [
    {
      key: "keys",
      label: (
        <>
          {t("keys.tabs.keys")}
          {count(keys.data?.length)}
        </>
      ),
      link: { to: "/env/$env/keys", params: { env } },
      exact: true,
    },
    {
      key: "recovery",
      label: (
        <>
          {t("keys.tabs.recovery")}
          {count(recoveryCount)}
        </>
      ),
      link: { to: "/env/$env/keys/recovery", params: { env } },
    },
  ];

  return (
    <div className="grid grid-cols-1 gap-6">
      <div className="max-w-2xl">
        <h1 className="font-heading flex flex-wrap items-center gap-x-3 gap-y-1 text-2xl font-semibold">
          {t("keys.title")}
          {environment && <Badge variant="outline">{environment.name}</Badge>}
        </h1>
        <p className="text-muted-foreground mt-1">{t("keys.description")}</p>
      </div>
      {environment === undefined ? (
        <p className="text-muted-foreground">{t("keys.noEnvironments")}</p>
      ) : (
        <>
          <RouteTabs label={t("keys.tabs.label")} tabs={tabs} />
          <Outlet />
        </>
      )}
    </div>
  );
}

function KeysLoadError({ error }: ErrorComponentProps) {
  const { t } = useTranslation();
  const { key, detail } = describeError(error);

  return (
    <ErrorText>
      {t("keys.loadFailed")} {t(key)} {detail}
    </ErrorText>
  );
}

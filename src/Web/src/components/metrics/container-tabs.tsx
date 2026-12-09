import { useQuery } from "@tanstack/react-query";
import { useTranslation } from "react-i18next";
import { containersQuery } from "@/api/queries";
import { type RouteTab, RouteTabs } from "@/components/layout/route-tabs";
import { useEnvironmentSlug } from "@/components/navigation/use-environment-slug";
import { findContainer } from "@/features/terminal/model";

/** Logs, Metrics, Terminal and Details of one container; Terminal only where the user may exec or watch the console. */
export function ContainerTabs({
  environmentId,
  containerId,
  from,
}: {
  environmentId: string;
  containerId: string;
  /** The page the container was opened from: switching tabs keeps the back link. */
  from: string | undefined;
}) {
  const { t } = useTranslation();
  const env = useEnvironmentSlug();
  const containers = useQuery(containersQuery(environmentId));
  const container = findContainer(containers.data ?? [], containerId);
  const params = { env, container: containerId };
  const tabs: RouteTab[] = [
    { key: "logs", label: t("metrics.tabs.logs"), link: { to: "/env/$env/containers/$container/logs", params, search: { from } } },
    { key: "metrics", label: t("metrics.tabs.metrics"), link: { to: "/env/$env/containers/$container/metrics", params, search: { from } } },
  ];
  if (container?.canExec === true || container?.canAttach === true) {
    tabs.push({ key: "terminal", label: t("metrics.tabs.terminal"), link: { to: "/env/$env/containers/$container/terminal", params, search: { from } } });
  }
  tabs.push({ key: "details", label: t("metrics.tabs.details"), link: { to: "/env/$env/containers/$container/details", params, search: { from } } });

  return <RouteTabs label={t("metrics.tabs.label")} tabs={tabs} />;
}

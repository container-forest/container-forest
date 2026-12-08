import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { cn } from "cn";
import { useTranslation } from "react-i18next";
import { containersQuery } from "@/api/queries";
import { findContainer } from "@/features/terminal/model";
import { useEnvironmentSlug } from "@/components/navigation/use-environment-slug";

/** Logs, Metrics and Terminal of one container, as pages with the same header; Terminal only where the user may exec or watch the console. */
export function ContainerTabs({
  environmentId,
  containerId,
  active,
  from,
}: {
  environmentId: string;
  containerId: string;
  active: "logs" | "metrics" | "terminal";
  /** The page the container was opened from: switching tabs keeps the back link. */
  from: string | undefined;
}) {
  const { t } = useTranslation();
  const env = useEnvironmentSlug();
  const containers = useQuery(containersQuery(environmentId));
  const container = findContainer(containers.data ?? [], containerId);
  const hasTerminal = active === "terminal" || container?.canExec === true || container?.canAttach === true;
  const tab = (selected: boolean) =>
    cn(
      "border-b-2 px-1 pb-2 text-sm font-medium transition-colors",
      selected ? "border-primary text-foreground" : "text-muted-foreground hover:text-foreground border-transparent",
    );
  return (
    <nav aria-label={t("metrics.tabs.label")} className="border-border flex gap-4 border-b">
      <Link
        to="/env/$env/containers/$container/logs"
        params={{ env, container: containerId }}
        search={{ from }}
        className={tab(active === "logs")}
        aria-current={active === "logs" ? "page" : undefined}
      >
        {t("metrics.tabs.logs")}
      </Link>
      <Link
        to="/env/$env/containers/$container/metrics"
        params={{ env, container: containerId }}
        search={{ from }}
        className={tab(active === "metrics")}
        aria-current={active === "metrics" ? "page" : undefined}
      >
        {t("metrics.tabs.metrics")}
      </Link>
      {hasTerminal && (
        <Link
          to="/env/$env/containers/$container/terminal"
          params={{ env, container: containerId }}
          search={{ from }}
          className={tab(active === "terminal")}
          aria-current={active === "terminal" ? "page" : undefined}
        >
          {t("metrics.tabs.terminal")}
        </Link>
      )}
    </nav>
  );
}

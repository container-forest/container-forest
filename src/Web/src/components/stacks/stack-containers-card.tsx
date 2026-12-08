import { useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { containersQuery, currentMetricsQuery, environmentsQuery } from "@/api/queries";
import { type ContainerUsage, ContainerTable } from "@/components/containers/container-table";
import { ErrorText } from "@/components/form-messages";
import { ChevronRightIcon, Loader2Icon } from "@/components/icons";
import { useEnvironmentSlug } from "@/components/navigation/use-environment-slug";
import { useLiveStatus } from "@/components/live/hub-provider";
import { Card, CardAction, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { containersLink } from "@/features/navigation/paths";
import { pollingInterval } from "@/features/live/model";

/** How often the containers are reloaded without live updates, and with them (agents too old to send events). */
const CONTAINERS_REFRESH_MS = 15_000;
const CONTAINERS_REFRESH_WHILE_LIVE_MS = 60_000;

/**
 * A stack's containers as its environment's agent reports them, with the same quick actions and links as on the
 * containers screen. Compose labels say which stack a container belongs to, for managed and unmanaged stacks alike.
 */
export function StackContainersCard({
  environmentId,
  stackName,
  emptyText,
  from,
}: {
  environmentId: string;
  stackName: string;
  /** This page as the containers' origin (`originParam`), for their back link. */
  from: string;
  /** Why a stack of this kind has no containers. */
  emptyText: string;
}) {
  const { t } = useTranslation();
  const live = useLiveStatus();
  const environments = useQuery(environmentsQuery);
  const online = environments.data?.find((e) => e.id === environmentId)?.isOnline ?? false;
  const containers = useQuery({
    ...containersQuery(environmentId),
    // An offline agent answers 503 every time; there is nothing to load until it reconnects.
    enabled: online,
    refetchInterval: pollingInterval(live, CONTAINERS_REFRESH_MS, CONTAINERS_REFRESH_WHILE_LIVE_MS),
  });
  const own = (containers.data ?? []).filter((c) => c.stackName === stackName);
  const env = useEnvironmentSlug();
  // CPU and memory per container: the aggregator's latest sample.
  const current = useQuery({ ...currentMetricsQuery(environmentId), enabled: online });
  const metrics = current.data;
  const usage: ContainerUsage | undefined =
    metrics && metrics.at !== null
      ? {
          byName: new Map(metrics.containers.map((c) => [c.name, c])),
          cpuCount: Number(metrics.host?.cpuCount ?? 0),
          memoryBytes: Number(metrics.host?.memoryTotalBytes ?? 0),
        }
      : undefined;

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("stack.containers.title")}</CardTitle>
        <CardAction>
          <Link {...containersLink(env)} search={{ stack: stackName }} className="text-primary flex items-center gap-0.5 text-[13px] font-semibold">
            {t("stack.containers.all")}
            <ChevronRightIcon className="size-4" />
          </Link>
        </CardAction>
      </CardHeader>
      <CardContent>
        {!online ? (
          <p role="status" className="text-muted-foreground text-sm">
            {t("stack.containers.agentOffline")}
          </p>
        ) : containers.isPending ? (
          <p className="text-muted-foreground flex items-center gap-2 text-sm">
            <Loader2Icon className="animate-spin" />
            {t("stack.containers.loading")}
          </p>
        ) : containers.isError && own.length === 0 ? (
          <ErrorText>{t("stack.containers.loadFailed")}</ErrorText>
        ) : own.length === 0 ? (
          <p className="text-muted-foreground text-sm">{emptyText}</p>
        ) : (
          <ContainerTable environmentId={environmentId} containers={own} showStack={false} from={from} usage={usage} variant="compact" />
        )}
      </CardContent>
    </Card>
  );
}

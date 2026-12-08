import { useQueries, useQuery } from "@tanstack/react-query";
import { containersQuery, deploymentOverviewQuery, environmentsQuery, stacksQuery, unmanagedStacksQuery } from "@/api/queries";
import { useLiveStatus } from "@/components/live/hub-provider";
import type { EnvironmentData } from "@/features/home/model";
import { pollingInterval } from "@/features/live/model";

/**
 * Everything the home page shows, for every environment the user sees: stacks, unmanaged stacks and containers, plus
 * the deployment overview. With `fetchAgents: false` (the sidebar's count) nothing is asked of the agents: containers
 * and unmanaged stacks come only from the cache, as the last visited page left them.
 */
export function useHomeData({ fetchAgents }: { fetchAgents: boolean }) {
  const live = useLiveStatus();
  const environments = useQuery(environmentsQuery).data ?? [];
  const overview = useQuery(deploymentOverviewQuery);
  const stacks = useQueries({ queries: environments.map((e) => stacksQuery(e.id)) });
  // Older agents send no container events, so the page polls slowly even while live.
  const refetchInterval = fetchAgents ? pollingInterval(live, 15_000, 60_000) : false;
  const containers = useQueries({
    queries: environments.map((e) => ({ ...containersQuery(e.id), enabled: fetchAgents && e.isOnline, refetchInterval })),
  });
  const unmanaged = useQueries({
    queries: environments.map((e) => ({ ...unmanagedStacksQuery(e.id), enabled: fetchAgents && e.isOnline })),
  });

  const data: EnvironmentData[] = environments.map((environment, i) => ({
    environment,
    stacks: stacks[i]?.data,
    unmanaged: environment.isOnline ? unmanaged[i]?.data : undefined,
    containers: environment.isOnline ? containers[i]?.data : undefined,
  }));

  return { data, latest: overview.data?.latest, recent: overview.data?.recent, overviewError: overview.error };
}

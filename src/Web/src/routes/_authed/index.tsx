import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { aggregatorInfoQuery, environmentsQuery, meQuery } from "@/api/queries";
import {
  ActivityCard,
  AttentionCard,
  EnvironmentCards,
  PinnedCard,
  RecentDeploymentsCard,
} from "@/components/home/home-cards";
import { HomeSearch } from "@/components/home/home-search";
import { useHomeData } from "@/components/home/use-home-data";
import { attentionOf } from "@/features/home/model";

/**
 * The start page across every environment the user sees: a search that starts as you type, each environment's stacks
 * at a glance, what needs attention, pinned stacks, recent deployments and, for administrators, the audit log's latest.
 */
export const Route = createFileRoute("/_authed/")({
  loader: ({ context }) => context.queryClient.ensureQueryData(environmentsQuery),
  component: HomeScreen,
});

function HomeScreen() {
  const { t } = useTranslation();
  const { data: me } = useQuery(meQuery);
  const { data: environments } = useSuspenseQuery(environmentsQuery);
  const { data, latest, recent, overviewError } = useHomeData({ fetchAgents: true });
  const { data: info } = useQuery(aggregatorInfoQuery);
  const attention = attentionOf(data, latest, info?.version);
  const isAdmin = me?.isAdmin ?? false;

  if (environments.length === 0) {
    return (
      <div className="grid gap-4">
        <h1 className="font-heading text-2xl font-semibold">{t("home.title")}</h1>
        <p className="text-muted-foreground">{t("stacks.noEnvironments")}</p>
      </div>
    );
  }

  const stackCount = data.reduce((sum, d) => sum + (d.stacks?.length ?? 0), 0);
  const containerCount = data.reduce((sum, d) => sum + (d.containers?.length ?? 0), 0);
  const offline = environments.filter((e) => e.isEnrolled && !e.isOnline).length;

  return (
    <div className="grid gap-4">
      <div className="mb-2 grid gap-1.5">
        <h1 className="font-heading text-[26px] font-bold tracking-tight">{t("home.title")}</h1>
        <p className="text-muted-foreground flex flex-wrap gap-x-3.5 gap-y-1 text-[13px]">
          <span>{t("home.counts.environments", { count: environments.length })}</span>
          <span>{t("home.counts.stacks", { count: stackCount })}</span>
          <span>{t("home.counts.containers", { count: containerCount })}</span>
          {attention.length > 0 && (
            <span className="text-bad">{t("home.counts.attention", { count: attention.length })}</span>
          )}
          <span>{offline === 0 ? t("home.counts.agentsOnline") : t("home.counts.agentsOffline", { count: offline })}</span>
        </p>
      </div>

      <HomeSearch data={data} latest={latest} isAdmin={isAdmin} />
      <EnvironmentCards data={data} latest={latest} />

      <div className="grid items-start gap-4 lg:grid-cols-[minmax(0,1.65fr)_minmax(0,1fr)]">
        <div className="grid gap-4">
          <AttentionCard items={attention} />
          <RecentDeploymentsCard recent={recent} error={overviewError} />
        </div>
        <div className="grid gap-4">
          <PinnedCard data={data} latest={latest} />
          {isAdmin && <ActivityCard />}
        </div>
      </div>
    </div>
  );
}

import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { SettingRow, SettingsGroup } from "@/components/layout/setting-rows";
import { useTranslation } from "react-i18next";
import { aggregatorInfoQuery, environmentsQuery } from "@/api/queries";
import { CopyButton } from "@/components/copy-button";
import { EnrollmentSection, RemoveEnvironmentSection } from "@/components/environments/environment-cards";
import { type Environment, isAgentBehind } from "@/features/environments/model";

const upgradeCommand = "docker compose pull && docker compose up -d";

export const Route = createFileRoute("/_authed/env/$env/_settings/agent")({
  component: EnvironmentAgentTab,
});

/** The agent's version against the aggregator's version and, when it is older, how to upgrade it. */
function AgentVersionSection({ environment }: { environment: Environment }) {
  const { t } = useTranslation();
  const { data: info } = useQuery(aggregatorInfoQuery);
  if (!environment.agentVersion) {
    return null;
  }

  const behind = info !== undefined && isAgentBehind(environment, info.version);
  return (
    <SettingRow
      title={t("environment.agentVersion.title")}
      description={
        info
          ? t("environment.agentVersion.versions", { agent: environment.agentVersion, aggregator: info.version })
          : t("environment.agentVersion.agentOnly", { agent: environment.agentVersion })
      }
    >
      {behind ? (
        <div className="grid gap-2">
          <p className="text-sm text-amber-700 dark:text-amber-300">{t("environment.agentVersion.behind")}</p>
          <p className="text-sm">{t("environment.agentVersion.howTo")}</p>
          <div className="flex flex-wrap items-center gap-2">
            <code className="bg-muted rounded px-2 py-1 font-mono text-sm break-all">{upgradeCommand}</code>
            <CopyButton text={upgradeCommand} label={t("environment.agentVersion.copy")} />
          </div>
        </div>
      ) : (
        info && <p className="text-sm">{t("environment.agentVersion.upToDate")}</p>
      )}
    </SettingRow>
  );
}

/** The agent's version; enrolling, re-enrolling and revoking the agent; removing the environment (administrators only). */
function EnvironmentAgentTab() {
  const { t } = useTranslation();
  const { me, environmentId } = Route.useRouteContext();
  const environment = useSuspenseQuery(environmentsQuery).data.find((e) => e.id === environmentId);
  if (environment === undefined || (!environment.agentVersion && !environment.canAdminister && !me.isAdmin)) {
    return null;
  }

  return (
    <SettingsGroup title={t("environment.agent")}>
      {/* A new key per environment drops a token shown for another one. */}
      <AgentVersionSection environment={environment} />
      {environment.canAdminister && <EnrollmentSection key={environment.id} environment={environment} />}
      {me.isAdmin && <RemoveEnvironmentSection environment={environment} />}
    </SettingsGroup>
  );
}

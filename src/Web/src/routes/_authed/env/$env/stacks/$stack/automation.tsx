import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { stackQuery } from "@/api/queries";
import { ImageHookRows } from "@/components/images/image-hook-card";
import { ImagePoliciesCard } from "@/components/images/image-policies-card";
import { SettingsGroup } from "@/components/layout/setting-rows";
import { DeployHookRow } from "@/components/stacks/deploy-hook-card";
import { DeployOnPushRow, RestartOnFileChangeRow } from "@/components/stacks/stack-cards";

export const Route = createFileRoute("/_authed/env/$env/stacks/$stack/automation")({
  component: StackAutomationTab,
});

/** What deploys the stack without a person: pushes, the CI hook, image updates; and the restart after file changes. */
function StackAutomationTab() {
  const { t } = useTranslation();
  const { stackId } = Route.useRouteContext();
  const { data: stack } = useSuspenseQuery(stackQuery(stackId));
  if (stack.isSystem) {
    return null;
  }

  return (
    <div className="grid max-w-4xl gap-6">
      {stack.canDeploy && (
        <SettingsGroup title={t("stack.groups.deployments")}>
          <DeployOnPushRow stack={stack} />
          <RestartOnFileChangeRow stack={stack} />
          <DeployHookRow stack={stack} />
        </SettingsGroup>
      )}
      <ImagePoliciesCard stack={stack} />
      {stack.canDeploy && (
        <SettingsGroup title={t("stack.groups.imageHook")}>
          <ImageHookRows stack={stack} />
        </SettingsGroup>
      )}
    </div>
  );
}

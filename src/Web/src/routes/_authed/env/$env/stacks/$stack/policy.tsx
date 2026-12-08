import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { stackQuery } from "@/api/queries";
import { PolicyAllowancesCard } from "@/components/stacks/policy-allowances-card";
import { EndorsementRows } from "@/components/stacks/stack-cards";
import { SettingsGroup } from "@/components/layout/setting-rows";

export const Route = createFileRoute("/_authed/env/$env/stacks/$stack/policy")({
  component: StackPolicyTab,
});

/** What a deployment must satisfy: signed commits and image digests, and the compose policy's allowances. */
function StackPolicyTab() {
  const { t } = useTranslation();
  const { stackId } = Route.useRouteContext();
  const { data: stack } = useSuspenseQuery(stackQuery(stackId));
  if (stack.isSystem) {
    return null;
  }

  return (
    <div className="grid max-w-4xl gap-6">
      {stack.canDeploy && (
        <SettingsGroup title={t("stack.endorsement.title")} description={t("stack.endorsement.description")}>
          <EndorsementRows stack={stack} />
        </SettingsGroup>
      )}
      {(stack.canAdministerEnvironment || stack.policyAllowances.length > 0 || stack.policyUnrestricted) && (
        <PolicyAllowancesCard stack={stack} />
      )}
    </div>
  );
}

import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { stackQuery } from "@/api/queries";
import { PolicyAllowancesCard } from "@/components/stacks/policy-allowances-card";
import { EndorsementCard } from "@/components/stacks/stack-cards";

export const Route = createFileRoute("/_authed/env/$env/stacks/$stack/policy")({
  component: StackPolicyTab,
});

/** What a deployment must satisfy: signed commits and image digests, and the compose policy's allowances. */
function StackPolicyTab() {
  const { stackId } = Route.useRouteContext();
  const { data: stack } = useSuspenseQuery(stackQuery(stackId));
  if (stack.isSystem) {
    return null;
  }

  return (
    <div className="grid gap-6">
      {stack.canDeploy && <EndorsementCard stack={stack} />}
      {(stack.canAdministerEnvironment || stack.policyAllowances.length > 0 || stack.policyUnrestricted) && (
        <PolicyAllowancesCard stack={stack} />
      )}
    </div>
  );
}

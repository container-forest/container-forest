import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { stackQuery } from "@/api/queries";
import { ImageHookCard } from "@/components/images/image-hook-card";
import { ImagePoliciesCard } from "@/components/images/image-policies-card";
import { DeployHookCard } from "@/components/stacks/deploy-hook-card";
import { DeployOnPushCard, RestartOnFileChangeCard } from "@/components/stacks/stack-cards";

export const Route = createFileRoute("/_authed/env/$env/stacks/$stack/automation")({
  component: StackAutomationTab,
});

/** What deploys the stack without a person: pushes, the CI hook, image updates; and the restart after file changes. */
function StackAutomationTab() {
  const { stackId } = Route.useRouteContext();
  const { data: stack } = useSuspenseQuery(stackQuery(stackId));
  if (stack.isSystem) {
    return null;
  }

  return (
    <div className="grid gap-6">
      {stack.canDeploy && <DeployOnPushCard stack={stack} />}
      {stack.canDeploy && <RestartOnFileChangeCard stack={stack} />}
      {stack.canDeploy && <DeployHookCard stack={stack} />}
      <ImagePoliciesCard stack={stack} />
      {stack.canDeploy && <ImageHookCard stack={stack} />}
    </div>
  );
}

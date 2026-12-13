import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { stackQuery } from "@/api/queries";
import { RemoveStackCard, SourceCard } from "@/components/stacks/stack-cards";

export const Route = createFileRoute("/_authed/env/$env/stacks/$stack/settings")({
  component: StackSettingsTab,
});

/** Where the stack deploys from, and removing it. */
function StackSettingsTab() {
  const { stackId } = Route.useRouteContext();
  const { data: stack } = useSuspenseQuery(stackQuery(stackId));

  return (
    <div className="grid gap-6">
      <SourceCard key={`${stack.repositoryId}/${stack.branch}/${stack.composePath}`} stack={stack} />
      {stack.canRemove && <RemoveStackCard stack={stack} />}
    </div>
  );
}

import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { stackQuery } from "@/api/queries";
import { StackSecretsCard } from "@/components/secrets/stack-secrets-card";

export const Route = createFileRoute("/_authed/env/$env/stacks/$stack/secrets")({
  component: StackSecretsTab,
});

/** The stack's SOPS files (ADR-0020). */
function StackSecretsTab() {
  const { stackId } = Route.useRouteContext();
  const { data: stack } = useSuspenseQuery(stackQuery(stackId));
  return stack.isSystem ? null : <StackSecretsCard stack={stack} />;
}

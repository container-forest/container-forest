import { createFileRoute } from "@tanstack/react-router";
import { UserTokensCard } from "@/components/tokens/user-tokens-card";

export const Route = createFileRoute("/_authed/users/$userId/tokens")({
  component: UserTokensTab,
});

/** The user's API tokens and CLI sign-ins. */
function UserTokensTab() {
  const { userId } = Route.useParams();
  return <UserTokensCard userId={userId} />;
}

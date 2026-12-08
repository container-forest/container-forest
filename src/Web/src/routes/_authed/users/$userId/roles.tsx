import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { userQuery } from "@/api/queries";
import { RolesCard } from "@/components/users/user-cards";

export const Route = createFileRoute("/_authed/users/$userId/roles")({
  component: UserRolesTab,
});

/** The user's roles on environments and stacks. */
function UserRolesTab() {
  const { userId } = Route.useParams();
  const { user, roleAssignments } = useSuspenseQuery(userQuery(userId)).data;
  return <RolesCard user={user} assignments={roleAssignments} />;
}

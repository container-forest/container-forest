import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { userQuery } from "@/api/queries";
import { AccessCard, LockoutCard, RenameCard } from "@/components/users/user-cards";
import { userStatus } from "@/lib/users";

export const Route = createFileRoute("/_authed/users/$userId/")({
  component: UserProfileTab,
});

/** The name, the lockout after failed sign-ins, and the account's access: password, admin rights, suspension. */
function UserProfileTab() {
  const { userId } = Route.useParams();
  const { user } = useSuspenseQuery(userQuery(userId)).data;

  return (
    <div className="grid gap-6">
      {userStatus(user, new Date()) === "locked" && <LockoutCard user={user} />}
      <RenameCard key={user.userName} user={user} />
      <AccessCard user={user} />
    </div>
  );
}

import { useSuspenseQuery } from "@tanstack/react-query";
import { createFileRoute } from "@tanstack/react-router";
import { userQuery } from "@/api/queries";
import { UserPasskeysCard } from "@/components/passkeys/user-passkeys-card";
import { UserSigningKeysCard } from "@/components/signing-keys/user-signing-keys-card";
import { UserTwoFactorCard } from "@/components/two-factor/user-two-factor-card";

export const Route = createFileRoute("/_authed/users/$userId/security")({
  component: UserSecurityTab,
});

/** How the user signs in and signs commits: two-factor, passkeys, signing keys. */
function UserSecurityTab() {
  const { userId } = Route.useParams();
  const { user } = useSuspenseQuery(userQuery(userId)).data;

  return (
    <div className="grid gap-6">
      {user.twoFactorEnabled && <UserTwoFactorCard user={user} />}
      <UserPasskeysCard userId={user.id} />
      <UserSigningKeysCard userId={user.id} />
    </div>
  );
}

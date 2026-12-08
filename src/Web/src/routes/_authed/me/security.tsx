import { createFileRoute } from "@tanstack/react-router";
import { PasskeysCard } from "@/components/passkeys/passkeys-card";
import { TwoFactorCard } from "@/components/two-factor/two-factor-card";

export const Route = createFileRoute("/_authed/me/security")({
  component: SecurityScreen,
});

/**
 * Two-factor authentication and passkeys. An administrator who must set up two-factor first (ADR-0019) is sent here
 * and sees it at the top.
 */
function SecurityScreen() {
  return (
    <>
      <TwoFactorCard />
      <PasskeysCard />
    </>
  );
}

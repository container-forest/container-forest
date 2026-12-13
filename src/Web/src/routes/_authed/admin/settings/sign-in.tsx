import { createFileRoute } from "@tanstack/react-router";
import { SignInSettingsCard } from "@/components/two-factor/sign-in-settings-card";

export const Route = createFileRoute("/_authed/admin/settings/sign-in")({
  component: SignInSettingsCard,
});

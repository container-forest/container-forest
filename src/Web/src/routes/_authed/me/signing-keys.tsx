import { createFileRoute } from "@tanstack/react-router";
import { SigningKeysCard } from "@/components/signing-keys/signing-keys-card";

export const Route = createFileRoute("/_authed/me/signing-keys")({
  component: SigningKeysCard,
});

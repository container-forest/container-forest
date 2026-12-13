import { createFileRoute } from "@tanstack/react-router";
import { ImageUpdatesAdminCard } from "@/components/images/image-updates-admin-card";

export const Route = createFileRoute("/_authed/admin/settings/image-updates")({
  component: ImageUpdatesAdminCard,
});

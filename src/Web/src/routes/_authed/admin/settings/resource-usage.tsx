import { createFileRoute } from "@tanstack/react-router";
import { MetricsSettingsCard } from "@/components/metrics/metrics-settings-card";

export const Route = createFileRoute("/_authed/admin/settings/resource-usage")({
  component: MetricsSettingsCard,
});

import { Outlet, createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { BackupIcon, BellIcon, ChartIcon, ChevronRightIcon, FolderGitIcon, ImageIcon, LockIcon } from "@/components/icons";
import { SettingsLayout, type SettingsSection } from "@/components/layout/settings-layout";

/**
 * Settings of the whole installation, for administrators: how people sign in, resource usage, image updates and the
 * aggregator's backup. They used to be cards on the lists they don't belong to (users, environments, connections).
 */
export const Route = createFileRoute("/_authed/admin/settings")({
  component: SystemSettingsLayout,
});

function SystemSettingsLayout() {
  const { t } = useTranslation();
  const sections: SettingsSection[] = [
    { key: "sign-in", label: t("systemSettings.sections.signIn"), icon: LockIcon, link: { to: "/admin/settings/sign-in" } },
    { key: "resource-usage", label: t("systemSettings.sections.resourceUsage"), icon: ChartIcon, link: { to: "/admin/settings/resource-usage" } },
    { key: "image-updates", label: t("systemSettings.sections.imageUpdates"), icon: ImageIcon, link: { to: "/admin/settings/image-updates" } },
    { key: "backup", label: t("systemSettings.sections.backup"), icon: BackupIcon, link: { to: "/admin/settings/backup" } },
    { key: "rules", label: t("systemSettings.sections.notificationRules"), icon: BellIcon, link: { to: "/notifications/rules" }, group: t("systemSettings.elsewhere"), hint: <ChevronRightIcon className="size-4" /> },
    { key: "connections", label: t("systemSettings.sections.gitConnections"), icon: FolderGitIcon, link: { to: "/repositories/connections" }, group: t("systemSettings.elsewhere"), hint: <ChevronRightIcon className="size-4" /> },
  ];

  return (
    <SettingsLayout title={t("systemSettings.title")} meta={t("systemSettings.description")} label={t("systemSettings.label")} sections={sections}>
      <Outlet />
    </SettingsLayout>
  );
}

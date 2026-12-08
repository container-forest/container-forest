import { Outlet, createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { DiscordIcon } from "@/components/discord-icon";
import { PaletteIcon, TokenIcon, UserIcon } from "@/components/icons";
import { SettingsLayout, type SettingsSection } from "@/components/layout/settings-layout";

/** The user's own settings: the account and its security, the Discord link, API tokens, and how the panel looks. */
export const Route = createFileRoute("/_authed/me")({
  component: MyAccountLayout,
});

function MyAccountLayout() {
  const { t } = useTranslation();
  const sections: SettingsSection[] = [
    { key: "account", label: t("myAccount.account"), icon: UserIcon, link: { to: "/me", activeOptions: { exact: true } } },
    { key: "discord", label: t("layout.nav.discord"), icon: DiscordIcon, link: { to: "/me/discord" } },
    { key: "tokens", label: t("layout.nav.tokens"), icon: TokenIcon, link: { to: "/me/tokens" } },
    { key: "appearance", label: t("layout.nav.appearance"), icon: PaletteIcon, link: { to: "/me/appearance" } },
  ];

  return (
    <SettingsLayout title={t("myAccount.title")} description={t("myAccount.description")} label={t("myAccount.label")} sections={sections}>
      <Outlet />
    </SettingsLayout>
  );
}

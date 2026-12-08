import { useQuery } from "@tanstack/react-query";
import { Outlet, createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { apiTokensQuery, discordLinkQuery, signingKeysQuery, twoFactorQuery } from "@/api/queries";
import { DiscordIcon } from "@/components/discord-icon";
import { KeyIcon, LockIcon, PaletteIcon, TokenIcon, UserIcon } from "@/components/icons";
import { SettingsLayout, type SettingsSection } from "@/components/layout/settings-layout";

/**
 * The user's own settings: profile and password, sign-in security, commit signing keys, the Discord link, API tokens,
 * and how the panel looks.
 */
export const Route = createFileRoute("/_authed/me")({
  component: MyAccountLayout,
});

function MyAccountLayout() {
  const { t } = useTranslation();
  const { me } = Route.useRouteContext();
  const keys = useQuery(signingKeysQuery).data;
  const tokens = useQuery(apiTokensQuery).data;
  const discord = useQuery(discordLinkQuery).data;
  const twoFactor = useQuery(twoFactorQuery).data;
  const sections: SettingsSection[] = [
    { key: "profile", label: t("myAccount.profile"), icon: UserIcon, link: { to: "/me", activeOptions: { exact: true } } },
    { key: "security", label: t("myAccount.security"), icon: LockIcon, link: { to: "/me/security" } },
    { key: "keys", label: t("myAccount.signingKeys"), icon: KeyIcon, link: { to: "/me/signing-keys" }, hint: keys?.length || undefined },
    {
      key: "discord",
      label: t("layout.nav.discord"),
      icon: DiscordIcon,
      link: { to: "/me/discord" },
      hint: discord?.linked ? <span className="text-ok">{t("myAccount.linked")}</span> : undefined,
    },
    { key: "tokens", label: t("layout.nav.tokens"), icon: TokenIcon, link: { to: "/me/tokens" }, hint: tokens?.length || undefined },
    { key: "appearance", label: t("layout.nav.appearance"), icon: PaletteIcon, link: { to: "/me/appearance" } },
  ];

  return (
    <SettingsLayout
      title={t("myAccount.title")}
      meta={
        <>
          <span>{me.isAdmin ? t("myAccount.administrator") : t("myAccount.user")}</span>
          <span>{me.userName}</span>
          {twoFactor && <span>{twoFactor.enabled ? t("myAccount.twoFactorOn") : t("myAccount.twoFactorOff")}</span>}
        </>
      }
      label={t("myAccount.label")}
      sections={sections}
    >
      <Outlet />
    </SettingsLayout>
  );
}

import { useQuery } from "@tanstack/react-query";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { signInSettingsQuery } from "@/api/queries";
import { useUpdateSignInSettingsMutation } from "@/api/two-factor";
import { ConfirmIdentityDialog } from "@/components/confirm-identity-dialog";
import { ErrorText } from "@/components/form-messages";
import { SettingRow, SettingsGroup } from "@/components/layout/setting-rows";
import { Switch } from "@/components/ui/switch";
import { describeError } from "@/features/stacks/model";

interface SignInSettings {
  requireTwoFactorForAdministrators: boolean;
  requireTwoFactorForAllUsers: boolean;
  requireTwoFactorAfterDiscord: boolean;
}

/**
 * How people sign in (ADR-0019): whether a password needs the app's code (of administrators, or of everyone), and whether a Discord
 * sign-in counts as a password. A change asks for a fresh confirmation; a value set in the aggregator's environment is
 * shown locked.
 */
export function SignInSettingsCard() {
  const { t } = useTranslation();
  const settings = useQuery(signInSettingsQuery);
  const update = useUpdateSignInSettingsMutation();
  const [pending, setPending] = useState<SignInSettings>();
  const error = update.error ? describeError(update.error) : undefined;

  if (!settings.data) {
    return settings.isError ? <ErrorText>{t("signInSettings.loadFailed")}</ErrorText> : null;
  }

  const shown: SignInSettings = update.isPending && update.variables ? update.variables : settings.data;
  const change = (next: Partial<SignInSettings>) => {
    update.reset();
    setPending({
      requireTwoFactorForAdministrators: shown.requireTwoFactorForAdministrators,
      requireTwoFactorForAllUsers: shown.requireTwoFactorForAllUsers,
      requireTwoFactorAfterDiscord: shown.requireTwoFactorAfterDiscord,
      ...next,
    });
  };

  return (
    <>
      <SettingsGroup title={t("signInSettings.title")} description={t("signInSettings.description")}>
        <SettingRow
          htmlFor="require-two-factor"
          title={t("signInSettings.requireLabel")}
          description={
            settings.data.locked
              ? t("signInSettings.locked", { name: "CF_SIGNIN__REQUIRETWOFACTORFORADMINISTRATORS" })
              : t("signInSettings.requireHint")
          }
          control={
            <Switch
              id="require-two-factor"
              checked={shown.requireTwoFactorForAdministrators}
              disabled={settings.data.locked || update.isPending}
              onCheckedChange={(next) => change({ requireTwoFactorForAdministrators: next })}
            />
          }
        />
        <SettingRow
          htmlFor="require-two-factor-all"
          title={t("signInSettings.allUsersLabel")}
          description={
            settings.data.allUsersLocked
              ? t("signInSettings.locked", { name: "CF_SIGNIN__REQUIRETWOFACTORFORALLUSERS" })
              : t("signInSettings.allUsersHint")
          }
          control={
            <Switch
              id="require-two-factor-all"
              checked={shown.requireTwoFactorForAllUsers}
              disabled={settings.data.allUsersLocked || update.isPending}
              onCheckedChange={(next) => change({ requireTwoFactorForAllUsers: next })}
            />
          }
        />
        <SettingRow
          htmlFor="require-two-factor-discord"
          title={t("signInSettings.discordLabel")}
          description={
            settings.data.discordLocked
              ? t("signInSettings.locked", { name: "CF_SIGNIN__REQUIRETWOFACTORAFTERDISCORD" })
              : t("signInSettings.discordHint")
          }
          control={
            <Switch
              id="require-two-factor-discord"
              checked={shown.requireTwoFactorAfterDiscord}
              disabled={settings.data.discordLocked || update.isPending}
              onCheckedChange={(next) => change({ requireTwoFactorAfterDiscord: next })}
            />
          }
        />
      </SettingsGroup>
      <div aria-live="polite">
        {error && (
          <ErrorText>
            {t("signInSettings.failed")} {t(error.key)} {error.detail}
          </ErrorText>
        )}
      </div>
      <ConfirmIdentityDialog
        open={pending !== undefined}
        description={t("signInSettings.confirm")}
        onOpenChange={(open) => {
          if (!open) {
            setPending(undefined);
          }
        }}
        onConfirmed={(confirmation) => {
          if (pending !== undefined) {
            update.mutate({ ...pending, confirmation });
          }
        }}
      />
    </>
  );
}

import { zodResolver } from "@hookform/resolvers/zod";
import { createFileRoute } from "@tanstack/react-router";
import { useForm } from "react-hook-form";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { useChangePasswordMutation } from "@/api/auth";
import { hasStatus } from "@/api/client";
import { ErrorText, FieldError, PasswordReasons } from "@/components/form-messages";
import { Loader2Icon } from "@/components/icons";
import { Button } from "@/components/ui/button";
import { SettingRow, SettingsGroup } from "@/components/layout/setting-rows";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import type { MessageKey } from "@/i18n";

export const Route = createFileRoute("/_authed/me/")({
  component: AccountScreen,
});

// Only the repeat is checked here: whether the new password is good enough is the aggregator's policy.
const changePasswordSchema = z
  .object({
    currentPassword: z.string().min(1, "account.password.currentRequired" satisfies MessageKey),
    newPassword: z.string().min(1, "account.password.newRequired" satisfies MessageKey),
    confirmPassword: z.string(),
  })
  .refine((form) => form.confirmPassword === form.newPassword, {
    path: ["confirmPassword"],
    message: "account.password.mismatch" satisfies MessageKey,
  });

type ChangePasswordForm = z.infer<typeof changePasswordSchema>;

const emptyForm: ChangePasswordForm = { currentPassword: "", newPassword: "", confirmPassword: "" };

/**
 * The signed-in user's profile and password; sign-in security, signing keys and the rest are the other sections.
 */
function AccountScreen() {
  const { t } = useTranslation();
  const { me } = Route.useRouteContext();
  const changePassword = useChangePasswordMutation();
  const {
    register,
    handleSubmit,
    reset,
    formState: { errors },
  } = useForm<ChangePasswordForm>({ resolver: zodResolver(changePasswordSchema), defaultValues: emptyForm });

  const onSubmit = handleSubmit(({ currentPassword, newPassword }) =>
    changePassword.mutate({ currentPassword, newPassword }, { onSuccess: () => reset(emptyForm) }),
  );

  const field = (name: keyof ChangePasswordForm) => ({
    id: `account-${name}`,
    type: "password",
    "aria-invalid": errors[name] ? true : undefined,
    "aria-describedby": errors[name] ? `account-${name}-error` : undefined,
    ...register(name, { onChange: () => changePassword.reset() }),
  });

  return (
    <>
      <SettingsGroup title={t("account.profile")}>
        <SettingRow title={t("account.userName")} control={<span className="font-mono text-sm">{me.userName}</span>} />
        <SettingRow
          title={t("account.role")}
          description={t("account.roleHint")}
          control={<span className="text-sm">{me.isAdmin ? t("myAccount.administrator") : t("myAccount.user")}</span>}
        />
      </SettingsGroup>

      <SettingsGroup title={t("account.password.title")} description={t("account.password.description")}>
        <div className="px-4 py-3.5">
          <form className="grid max-w-sm gap-4" noValidate onSubmit={onSubmit}>
            {/* Lets password managers tie the new password to this account. */}
            <input type="text" name="username" autoComplete="username" value={me.userName} readOnly hidden />

            <div className="grid gap-2">
              <Label htmlFor="account-currentPassword">{t("account.password.current")}</Label>
              <Input autoComplete="current-password" {...field("currentPassword")} />
              <FieldError id="account-currentPassword-error" message={errors.currentPassword?.message} />
            </div>
            <div className="grid gap-2">
              <Label htmlFor="account-newPassword">{t("account.password.new")}</Label>
              <Input autoComplete="new-password" {...field("newPassword")} />
              <FieldError id="account-newPassword-error" message={errors.newPassword?.message} />
            </div>
            <div className="grid gap-2">
              <Label htmlFor="account-confirmPassword">{t("account.password.confirm")}</Label>
              <Input autoComplete="new-password" {...field("confirmPassword")} />
              <FieldError id="account-confirmPassword-error" message={errors.confirmPassword?.message} />
            </div>

            {changePassword.isError &&
              (hasStatus(changePassword.error, 400) ? (
                <PasswordReasons error={changePassword.error} heading={t("account.password.rejected")} />
              ) : hasStatus(changePassword.error, 429) ? (
                <ErrorText>{t("login.errors.tooManyAttempts")}</ErrorText>
              ) : (
                <ErrorText>{t("account.password.failed")}</ErrorText>
              ))}
            {changePassword.isSuccess && (
              <p role="status" className="text-sm">
                {t("account.password.done")}
              </p>
            )}

            <div>
              <Button type="submit" disabled={changePassword.isPending}>
                {changePassword.isPending && <Loader2Icon data-icon="inline-start" className="animate-spin" />}
                {t("account.password.submit")}
              </Button>
            </div>
          </form>
        </div>
      </SettingsGroup>
    </>
  );
}

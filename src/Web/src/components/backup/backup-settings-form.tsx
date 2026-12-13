import { zodResolver } from "@hookform/resolvers/zod";
import { useState } from "react";
import { Controller, useForm } from "react-hook-form";
import { useTranslation } from "react-i18next";
import { useUpdateBackupSettingsMutation } from "@/api/backup";
import { hasStatus } from "@/api/client";
import { ConfirmIdentityDialog } from "@/components/confirm-identity-dialog";
import { ErrorText, FieldError } from "@/components/form-messages";
import { Loader2Icon } from "@/components/icons";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { SettingRow, SettingsGroup } from "@/components/layout/setting-rows";
import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Switch } from "@/components/ui/switch";
import { type BackupForm, type BackupSettings, backupFormOf, backupFormSchema, toUpdateRequest } from "@/features/backup/model";
import { describeError } from "@/features/stacks/model";
import type { MessageKey } from "@/i18n";

type TextField = "intervalHours" | "recipient" | "endpoint" | "bucket" | "region" | "prefix" | "accessKeyId";

/** What a field is called, and what it needs in order to be filled in. */
const textFields: readonly { name: TextField; label: MessageKey; hint: MessageKey; mono?: boolean }[] = [
  { name: "intervalHours", label: "backup.form.intervalHours", hint: "backup.form.intervalHoursHint" },
  { name: "recipient", label: "backup.form.recipient", hint: "backup.form.recipientHint", mono: true },
  { name: "endpoint", label: "backup.form.endpoint", hint: "backup.form.endpointHint", mono: true },
  { name: "bucket", label: "backup.form.bucket", hint: "backup.form.bucketHint", mono: true },
  { name: "region", label: "backup.form.region", hint: "backup.form.regionHint", mono: true },
  { name: "prefix", label: "backup.form.prefix", hint: "backup.form.prefixHint", mono: true },
  { name: "accessKeyId", label: "backup.form.accessKeyId", hint: "backup.form.accessKeyIdHint", mono: true },
];

/**
 * The backup settings. A field set in the aggregator's environment is shown but cannot be edited. Saving asks for a
 * fresh password or passkey first, because these settings decide where a copy of every secret goes.
 */
export function BackupSettingsForm({ settings }: { settings: BackupSettings }) {
  const { t } = useTranslation();
  const update = useUpdateBackupSettingsMutation();
  const [confirming, setConfirming] = useState<BackupForm>();
  const form = useForm<BackupForm>({ resolver: zodResolver(backupFormSchema), values: backupFormOf(settings) });
  const errors = form.formState.errors;
  const saveError = update.error ? describeError(update.error) : undefined;
  const secret = settings.secretAccessKey;
  const removeSecret = form.watch("removeSecret");

  return (
    <>
      <form
        className="grid gap-4"
        noValidate
        onSubmit={form.handleSubmit((values) => {
          update.reset();
          setConfirming(values);
        })}
      >
        <SettingsGroup title={t("backup.form.title")} description={t("backup.form.description")}>
          <SettingRow
            title={t("backup.form.enabled")}
            htmlFor="backup-enabled"
            description={settings.enabled.locked && t("backup.form.fromEnvironment")}
            control={
              <Controller
                control={form.control}
                name="enabled"
                render={({ field }) => (
                  <Switch id="backup-enabled" checked={field.value} disabled={settings.enabled.locked} onCheckedChange={field.onChange} />
                )}
              />
            }
          />
          {textFields.map(({ name, label, hint, mono }) => {
            const setting = settings[name];
            return (
              <SettingRow
                key={name}
                title={t(label)}
                description={t(hint)}
                htmlFor={`backup-${name}`}
                control={setting.locked && <Badge variant="secondary">{t("backup.form.fromEnvironment")}</Badge>}
              >
                <Input
                  id={`backup-${name}`}
                  autoComplete="off"
                  spellCheck={false}
                  className={mono ? "font-mono" : undefined}
                  readOnly={setting.locked}
                  aria-invalid={errors[name] ? true : undefined}
                  aria-describedby={errors[name] ? `backup-${name}-error` : undefined}
                  {...form.register(name)}
                />
                <FieldError id={`backup-${name}-error`} message={errors[name]?.message} />
                {setting.problem && <ErrorText>{setting.problem}</ErrorText>}
              </SettingRow>
            );
          })}

          <SettingRow
            htmlFor="backup-secretAccessKey"
            title={t("backup.form.secretAccessKey")}
            description={t("backup.form.secretHint")}
            control={secret.locked && <Badge variant="secondary">{t("backup.form.fromEnvironment")}</Badge>}
          >
            <Input
              id="backup-secretAccessKey"
              type="password"
              autoComplete="new-password"
              className="font-mono"
              readOnly={secret.locked}
              disabled={removeSecret}
              placeholder={secret.isSet ? t("backup.form.secretKept") : undefined}
              {...form.register("secretAccessKey")}
            />
            {secret.problem && <ErrorText>{secret.problem}</ErrorText>}
            {secret.isSet && !secret.locked && (
              <div className="flex items-center gap-2">
                <Controller
                  control={form.control}
                  name="removeSecret"
                  render={({ field }) => (
                    <Checkbox
                      id="backup-removeSecret"
                      checked={field.value}
                      onCheckedChange={(checked) => field.onChange(checked === true)}
                    />
                  )}
                />
                <Label htmlFor="backup-removeSecret">{t("backup.form.removeSecret")}</Label>
              </div>
            )}
          </SettingRow>
        </SettingsGroup>
        <div aria-live="polite">
          {saveError && (
            <ErrorText>
              {hasStatus(update.error, 403) ? t("backup.form.confirmationExpired") : t(saveError.key)} {saveError.detail}
            </ErrorText>
          )}
          {update.isSuccess && (
            <p role="status" className="text-sm">
              {t("backup.form.saved")}
            </p>
          )}
        </div>
        <div>
          <Button type="submit" disabled={update.isPending}>
            {update.isPending && <Loader2Icon data-icon="inline-start" className="animate-spin" />}
            {t("backup.form.save")}
          </Button>
        </div>
      </form>

      <ConfirmIdentityDialog
        open={confirming !== undefined}
        description={t("backup.confirm.description")}
        onOpenChange={(open) => {
          if (!open) {
            setConfirming(undefined);
          }
        }}
        onConfirmed={(token) => {
          if (confirming) {
            // The answer has the saved values, and an empty secret field: what was typed must not stay on screen.
            update.mutate(toUpdateRequest(confirming, token), { onSuccess: (saved) => form.reset(backupFormOf(saved)) });
          }
        }}
      />
    </>
  );
}

import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { type ErrorComponentProps, createFileRoute } from "@tanstack/react-router";
import { type ReactNode, useEffect, useRef, useState } from "react";
import { useTranslation } from "react-i18next";
import { aggregatorInfoQuery, systemReleasesQuery, systemUpdateQuery, updateRunQuery } from "@/api/queries";
import {
  type SystemComponent,
  type SystemHost,
  type UpdateChannel,
  type UpdateRun,
  type UpdateRunItem,
  useAdvanceUpdateRunMutation,
  useCancelUpdateRunMutation,
  useCompleteUpdateRunMutation,
  useDeleteUpdateBackupMutation,
  useSkipUpdateItemMutation,
  useStartUpdateRunMutation,
  useStartUpdateStepMutation,
} from "@/api/system-update";
import { ConfirmAction } from "@/components/confirm-action";
import { ErrorText } from "@/components/form-messages";
import { CheckIcon, Loader2Icon, WarningIcon } from "@/components/icons";
import { SettingRow, SettingsGroup } from "@/components/layout/setting-rows";
import { SectionIntro } from "@/components/layout/settings-layout";
import { StatePill } from "@/components/layout/state-pill";
import { Button } from "@/components/ui/button";
import { Checkbox } from "@/components/ui/checkbox";
import { Input } from "@/components/ui/input";
import { formatSize } from "@/features/backup/model";
import { describeError } from "@/features/stacks/model";
import {
  type StepProgress,
  type UpdateStep,
  aggregatorRestarting,
  canSkipItem,
  components_,
  defaultChannel,
  isTarget,
  itemTone,
  itemsOfStep,
  normalizeTarget,
  refusal,
  runActions,
  runSteps,
  shortCommit,
  shouldReload,
  stepProgress,
} from "@/features/system-update/model";
import { formatDateTime } from "@/lib/format";
import { cn } from "@/lib/utils";

export const Route = createFileRoute("/_authed/admin/settings/update")({
  loader: ({ context }) =>
    Promise.all([context.queryClient.ensureQueryData(systemUpdateQuery), context.queryClient.ensureQueryData(aggregatorInfoQuery)]),
  component: UpdateScreen,
  errorComponent: UpdateLoadError,
});

/**
 * The self-update wizard (ADR-0027): choose a version and the components, then go through the run's steps. The run
 * lives on the aggregator, so the page can be closed and opened again, or reloaded while the aggregator replaces itself.
 */
function UpdateScreen() {
  const { t } = useTranslation();
  const { data: overview } = useSuspenseQuery(systemUpdateQuery);
  const run = useQuery({
    ...updateRunQuery,
    initialData: overview.run ?? null,
    retry: false,
    refetchInterval: (query) => {
      const current = query.state.data;
      return current?.status === "Active" ? (current.stepState === "Running" ? 2_000 : 10_000) : false;
    },
  });
  const [planning, setPlanning] = useState(false);
  const current = run.data ?? null;
  const active = current?.status === "Active";

  return (
    <div className="grid gap-6">
      <SectionIntro title={t("systemUpdate.title")} description={t("systemUpdate.description")} />
      <RestartWatcher run={current} unreachable={run.isError} />
      {active ? (
        <RunView run={current} />
      ) : planning ? (
        <PlanView hosts={overview.hosts} revision={overview.revision ?? null} onBack={() => setPlanning(false)} />
      ) : (
        <IdleView hosts={overview.hosts} version={overview.version} revision={overview.revision ?? null} lastRun={current} onStart={() => setPlanning(true)} />
      )}
    </div>
  );
}

/** While the aggregator replaces itself: says so, waits for the new one and reloads the page from it. */
function RestartWatcher({ run, unreachable }: { run: UpdateRun | null; unreachable: boolean }) {
  const { t } = useTranslation();
  const restarting = aggregatorRestarting(run);
  const loaded = useRef<string | null | undefined>(undefined);
  const info = useQuery({ ...aggregatorInfoQuery, staleTime: 0, retry: false, refetchInterval: restarting ? 3_000 : false });

  if (loaded.current === undefined && info.data) {
    loaded.current = info.data.revision ?? null;
  }

  const answering = info.data?.revision ?? null;
  const reload = restarting && !info.isError && shouldReload(loaded.current, answering);
  useEffect(() => {
    if (reload) {
      window.location.reload();
    }
  }, [reload]);

  if (!restarting) {
    return null;
  }

  return (
    <div role="status" className="border-primary/40 bg-primary/5 flex items-start gap-3 rounded-[14px] border p-4 text-sm">
      <Loader2Icon className="text-primary mt-0.5 size-4 shrink-0 animate-spin" />
      <div className="grid gap-1">
        <p className="font-semibold">{t("systemUpdate.restart.title")}</p>
        <p className="text-muted-foreground">
          {t(info.isError || unreachable ? "systemUpdate.restart.waiting" : "systemUpdate.restart.description")}
        </p>
      </div>
    </div>
  );
}

function IdleView({
  hosts,
  version,
  revision,
  lastRun,
  onStart,
}: {
  hosts: SystemHost[];
  version: string;
  revision: string | null;
  lastRun: UpdateRun | null;
  onStart: () => void;
}) {
  const { t } = useTranslation();
  const found = hosts.some((host) => host.components.length > 0);

  return (
    <>
      <SettingsGroup title={t("systemUpdate.installed.title")}>
        <SettingRow
          title={t("systemUpdate.installed.aggregator")}
          description={<span className="font-mono">{revision ? `${version} · ${shortCommit(revision)}` : version}</span>}
          control={
            <Button onClick={onStart} disabled={!found}>
              {t("systemUpdate.start")}
            </Button>
          }
        />
        {hosts.map((host) => (
          <HostRow key={host.environmentId} host={host} />
        ))}
      </SettingsGroup>
      {lastRun && <LastRun run={lastRun} />}
    </>
  );
}

function HostRow({ host }: { host: SystemHost }) {
  const { t } = useTranslation();

  return (
    <SettingRow
      title={host.name}
      description={host.agentVersion ? t("systemUpdate.installed.agentVersion", { version: host.agentVersion }) : undefined}
    >
      {host.problem && <p className="text-warn text-sm">{host.problem}</p>}
      {host.components.length > 0 && (
        <ul className="grid gap-1 text-sm">
          {host.components.map((component) => (
            <li key={component.containerId} className="flex flex-wrap items-center gap-x-2 gap-y-1">
              <span className="font-medium">{t(`systemUpdate.components.${component.component}`)}</span>
              <span className="text-muted-foreground font-mono wrap-anywhere">{component.image}</span>
              <StatePill tone={component.track === "Pinned" ? "warn" : "idle"}>{component.fromLabel}</StatePill>
            </li>
          ))}
        </ul>
      )}
    </SettingRow>
  );
}

function LastRun({ run }: { run: UpdateRun }) {
  const { t, i18n } = useTranslation();
  const remove = useDeleteUpdateBackupMutation();
  const error = remove.error ? describeError(remove.error) : undefined;
  const kept = run.backupSizeBytes != null && !run.backupDeleted;

  return (
    <SettingsGroup title={t("systemUpdate.last.title")}>
      <SettingRow
        title={run.targetLabel}
        description={t("systemUpdate.last.meta", {
          user: run.startedBy,
          time: formatDateTime(run.finishedAt ?? run.createdAt, i18n.language),
        })}
        control={<StatePill tone={run.status === "Completed" ? "ok" : "idle"}>{t(`systemUpdate.status.${run.status}`)}</StatePill>}
      />
      <ItemsTable run={run} items={run.items} />
      {kept && (
        <SettingRow
          title={t("systemUpdate.backup.kept")}
          description={<span className="font-mono wrap-anywhere">{run.backupHostPath ?? run.backupPath}</span>}
          control={
            <ConfirmAction
              title={t("systemUpdate.backup.deleteTitle")}
              description={t("systemUpdate.backup.deleteDescription")}
              confirmLabel={t("systemUpdate.backup.delete")}
              disabled={remove.isPending}
              onConfirm={() => remove.mutate(run.id)}
            >
              {t("systemUpdate.backup.delete")}
            </ConfirmAction>
          }
        >
          <div aria-live="polite" className="empty:-mt-3">
            {error && (
              <ErrorText>
                {t(error.key)} {error.detail}
              </ErrorText>
            )}
          </div>
        </SettingRow>
      )}
    </SettingsGroup>
  );
}

// Planning: the two steps before a run exists.

function PlanView({ hosts, revision, onBack }: { hosts: SystemHost[]; revision: string | null; onBack: () => void }) {
  const { t } = useTranslation();
  const [step, setStep] = useState<0 | 1>(0);
  const [channel, setChannel] = useState<UpdateChannel>(() => defaultChannel(hosts));
  const [target, setTarget] = useState("");
  const [label, setLabel] = useState<string | null>(null);
  const [chosen, setChosen] = useState<Set<SystemComponent>>(() => new Set(components_));
  const start = useStartUpdateRunMutation();
  const error = start.error ? describeError(start.error) : undefined;
  const valid = isTarget(channel, target);

  const choose = (next: UpdateChannel, tag: string, text: string | null) => {
    setChannel(next);
    setTarget(tag);
    setLabel(text);
  };

  return (
    <div className="grid gap-4">
      <Stepper current={step} run={null} />
      {step === 0 ? (
        <VersionStep channel={channel} target={target} revision={revision} onChannel={(next) => choose(next, "", null)} onChoose={choose} />
      ) : (
        <ComponentsStep hosts={hosts} channel={channel} target={target} chosen={chosen} onChosen={setChosen} />
      )}
      <div aria-live="polite" className="empty:hidden">
        {error && (
          <ErrorText>
            {t(error.key)} {error.detail}
          </ErrorText>
        )}
      </div>
      <div className="flex flex-wrap justify-between gap-2">
        <Button variant="outline" onClick={() => (step === 0 ? onBack() : setStep(0))}>
          {t(step === 0 ? "systemUpdate.plan.cancel" : "systemUpdate.back")}
        </Button>
        {step === 0 ? (
          <Button disabled={!valid} onClick={() => setStep(1)}>
            {t("systemUpdate.next")}
          </Button>
        ) : (
          <Button
            disabled={!valid || chosen.size === 0 || start.isPending}
            onClick={() =>
              start.mutate({
                channel,
                tag: normalizeTarget(channel, target),
                label,
                components: [...chosen],
                containerIds: null,
              })
            }
          >
            {start.isPending && <Loader2Icon data-icon="inline-start" className="animate-spin" />}
            {t("systemUpdate.plan.create")}
          </Button>
        )}
      </div>
    </div>
  );
}

function VersionStep({
  channel,
  target,
  revision,
  onChannel,
  onChoose,
}: {
  channel: UpdateChannel;
  target: string;
  revision: string | null;
  onChannel: (channel: UpdateChannel) => void;
  onChoose: (channel: UpdateChannel, tag: string, label: string | null) => void;
}) {
  const { t, i18n } = useTranslation();
  const releases = useQuery(systemReleasesQuery);
  const list = releases.data;

  return (
    <SettingsGroup title={t("systemUpdate.version.title")} description={t("systemUpdate.version.description")}>
      <div className="flex flex-wrap gap-2 px-4 pt-3.5" role="radiogroup" aria-label={t("systemUpdate.version.channel")}>
        {(["Main", "Release"] as const).map((value) => (
          <Button key={value} size="sm" variant={channel === value ? "default" : "outline"} aria-pressed={channel === value} onClick={() => onChannel(value)}>
            {t(`systemUpdate.channel.${value}`)}
          </Button>
        ))}
      </div>

      {releases.isPending && (
        <p className="text-muted-foreground flex items-center gap-2 px-4 py-3.5 text-sm">
          <Loader2Icon className="size-4 animate-spin" /> {t("systemUpdate.version.loading")}
        </p>
      )}
      {list?.problem && <p className="text-warn px-4 py-3.5 text-sm">{list.problem}</p>}
      {releases.isError && <p className="text-destructive px-4 py-3.5 text-sm">{t("systemUpdate.version.loadFailed")}</p>}

      {channel === "Main" && list?.main && (
        <Choice
          selected={target === list.main.commit}
          disabled={list.main.commit === revision}
          onSelect={() => onChoose("Main", list.main!.commit, null)}
          title={<span className="font-mono">main @ {shortCommit(list.main.commit)}</span>}
          pills={
            <>
              {list.main.committedAt && <StatePill tone="idle">{formatDateTime(list.main.committedAt, i18n.language)}</StatePill>}
              {list.main.commit === revision && <StatePill tone="ok">{t("systemUpdate.version.installed")}</StatePill>}
            </>
          }
        >
          <p className="text-sm">{list.main.subject}</p>
          {list.mainChanges.length > 0 && (
            <div className="grid gap-1">
              <p className="text-muted-foreground text-xs">{t("systemUpdate.version.changes", { count: list.mainChangesTotal })}</p>
              <ul className="grid gap-0.5 text-sm">
                {list.mainChanges.slice(0, 12).map((change) => (
                  <li key={change.commit} className="flex gap-2">
                    <span className="text-muted-foreground font-mono">{shortCommit(change.commit)}</span>
                    <span className="min-w-0 wrap-break-word">{change.subject}</span>
                  </li>
                ))}
                {Number(list.mainChangesTotal) > 12 && (
                  <li className="text-muted-foreground">{t("systemUpdate.version.more", { count: Number(list.mainChangesTotal) - 12 })}</li>
                )}
              </ul>
            </div>
          )}
        </Choice>
      )}

      {channel === "Release" &&
        list?.releases.map((release) => (
          <Choice
            key={release.version}
            selected={target === release.version}
            onSelect={() => onChoose("Release", release.version, null)}
            title={<span className="font-mono">{release.name}</span>}
            pills={
              <>
                {release.publishedAt && <StatePill tone="idle">{formatDateTime(release.publishedAt, i18n.language)}</StatePill>}
                {release.prerelease && <StatePill tone="warn">{t("systemUpdate.version.prerelease")}</StatePill>}
              </>
            }
          >
            {release.notes && (
              <details className="text-sm">
                <summary className="text-muted-foreground cursor-pointer">{t("systemUpdate.version.notes")}</summary>
                <pre className="mt-2 font-mono text-xs whitespace-pre-wrap wrap-anywhere">{release.notes}</pre>
              </details>
            )}
          </Choice>
        ))}

      <SettingRow title={t(channel === "Main" ? "systemUpdate.version.otherCommit" : "systemUpdate.version.otherVersion")} htmlFor="update-target">
        <Input
          id="update-target"
          className="font-mono"
          placeholder={channel === "Main" ? "0123abc…" : "0.22.0"}
          value={target}
          onChange={(event) => onChoose(channel, event.target.value, null)}
          aria-invalid={target !== "" && !isTarget(channel, target)}
        />
        {target !== "" && !isTarget(channel, target) && (
          <p className="text-bad text-sm">{t(channel === "Main" ? "systemUpdate.version.badCommit" : "systemUpdate.version.badVersion")}</p>
        )}
      </SettingRow>
    </SettingsGroup>
  );
}

function Choice({
  selected,
  disabled,
  onSelect,
  title,
  pills,
  children,
}: {
  selected: boolean;
  disabled?: boolean;
  onSelect: () => void;
  title: ReactNode;
  pills?: ReactNode;
  children?: ReactNode;
}) {
  return (
    <div className={cn("grid gap-2 px-4 py-3.5", selected && "bg-primary/5", disabled && "opacity-60")}>
      <button
        type="button"
        role="radio"
        aria-checked={selected}
        disabled={disabled}
        onClick={onSelect}
        className="flex flex-wrap items-center gap-2 text-left font-semibold disabled:cursor-not-allowed"
      >
        <span
          aria-hidden
          className={cn("grid size-4 shrink-0 place-items-center rounded-full border", selected ? "border-primary" : "border-muted-foreground/50")}
        >
          {selected && <span className="bg-primary size-2 rounded-full" />}
        </span>
        {title}
        {pills}
      </button>
      {children && <div className="grid gap-2 pl-6">{children}</div>}
    </div>
  );
}

function ComponentsStep({
  hosts,
  channel,
  target,
  chosen,
  onChosen,
}: {
  hosts: SystemHost[];
  channel: UpdateChannel;
  target: string;
  chosen: Set<SystemComponent>;
  onChosen: (chosen: Set<SystemComponent>) => void;
}) {
  const { t } = useTranslation();
  const tag = normalizeTarget(channel, target);
  const toLabel = channel === "Main" ? `main @ ${shortCommit(tag)}` : tag;

  return (
    <>
      <SettingsGroup title={t("systemUpdate.components.title")} description={t("systemUpdate.components.description")}>
        {components_.map((component) => {
          const count = hosts.flatMap((host) => host.components).filter((c) => c.component === component).length;
          const id = `component-${component}`;
          return (
            <SettingRow
              key={component}
              title={t(`systemUpdate.components.${component}`)}
              description={t("systemUpdate.components.found", { count })}
              htmlFor={id}
              control={
                <Checkbox
                  id={id}
                  disabled={count === 0}
                  checked={count > 0 && chosen.has(component)}
                  onCheckedChange={(checked) => {
                    const next = new Set(chosen);
                    if (checked === true) {
                      next.add(component);
                    } else {
                      next.delete(component);
                    }

                    onChosen(next);
                  }}
                />
              }
            />
          );
        })}
      </SettingsGroup>

      <SettingsGroup title={t("systemUpdate.components.containers")}>
        {hosts.map((host) => (
          <SettingRow key={host.environmentId} title={host.name}>
            {host.problem && <p className="text-warn text-sm">{host.problem}</p>}
            <ul className="grid gap-1.5 text-sm">
              {host.components
                .filter((component) => chosen.has(component.component))
                .map((component) => {
                  const refused = refusal(component, channel, tag);
                  return (
                    <li key={component.containerId} className="grid gap-0.5">
                      <div className="flex flex-wrap items-center gap-x-2 gap-y-1">
                        <span className="font-medium">{component.containerName}</span>
                        <span className="text-muted-foreground font-mono">
                          {component.fromLabel} → {refused ? "—" : toLabel}
                        </span>
                        <StatePill tone={refused ? "warn" : "primary"}>
                          {t(refused ? "systemUpdate.components.skipped" : "systemUpdate.components.willUpdate")}
                        </StatePill>
                      </div>
                      {refused && <p className="text-muted-foreground text-xs">{t(refused, { image: component.image })}</p>}
                    </li>
                  );
                })}
            </ul>
          </SettingRow>
        ))}
      </SettingsGroup>
    </>
  );
}

// The run.

const planningSteps = ["Version", "Components"] as const;

function Stepper({ current, run }: { current: 0 | 1 | null; run: UpdateRun | null }) {
  const { t } = useTranslation();
  const entries: { key: string; label: string; progress: StepProgress }[] = [
    ...planningSteps.map((step, index) => ({
      key: step,
      label: t(`systemUpdate.steps.${step}`),
      progress: (run ? "done" : index === current ? "current" : index < (current ?? 0) ? "done" : "upcoming") as StepProgress,
    })),
    ...runSteps.map((step) => ({
      key: step,
      label: t(`systemUpdate.steps.${step}`),
      progress: run ? stepProgress(run, step) : ("upcoming" as StepProgress),
    })),
  ];

  return (
    <ol className="flex flex-wrap gap-1.5" aria-label={t("systemUpdate.steps.label")}>
      {entries.map((entry, index) => (
        <li
          key={entry.key}
          aria-current={["current", "running", "failed"].includes(entry.progress) ? "step" : undefined}
          className={cn(
            "flex items-center gap-1.5 rounded-full border px-2.5 py-1 text-xs font-semibold",
            entry.progress === "done" && "border-ok/40 text-ok",
            entry.progress === "current" && "border-primary bg-primary/10 text-primary",
            entry.progress === "running" && "border-primary bg-primary/10 text-primary",
            entry.progress === "failed" && "border-bad bg-bad/10 text-bad",
            (entry.progress === "upcoming" || entry.progress === "passed") && "text-muted-foreground",
            entry.progress === "passed" && "line-through",
          )}
        >
          {entry.progress === "done" ? (
            <CheckIcon className="size-3.5" />
          ) : entry.progress === "running" ? (
            <Loader2Icon className="size-3.5 animate-spin" />
          ) : entry.progress === "failed" ? (
            <WarningIcon className="size-3.5" />
          ) : (
            <span aria-hidden>{index + 1}</span>
          )}
          {entry.label}
        </li>
      ))}
    </ol>
  );
}

function RunView({ run }: { run: UpdateRun }) {
  const { t, i18n } = useTranslation();
  const start = useStartUpdateStepMutation();
  const advance = useAdvanceUpdateRunMutation();
  const cancel = useCancelUpdateRunMutation();
  const complete = useCompleteUpdateRunMutation();
  const [upload, setUpload] = useState(false);
  const [deleteBackup, setDeleteBackup] = useState(false);
  const actions = runActions(run);
  const pending = start.isPending || advance.isPending || cancel.isPending || complete.isPending;
  const failure = [start, advance, cancel, complete].map((m) => m.error).find(Boolean);
  const error = failure ? describeError(failure) : undefined;
  const step: UpdateStep = run.step;
  const items = itemsOfStep(run);

  return (
    <div className="grid gap-4">
      <Stepper current={null} run={run} />
      <p className="text-muted-foreground text-[13px]">
        {t("systemUpdate.run.meta", { target: run.targetLabel, user: run.startedBy, time: formatDateTime(run.createdAt, i18n.language) })}
      </p>

      <SettingsGroup title={t(`systemUpdate.steps.${step}`)} description={t(`systemUpdate.stepDescriptions.${step}`)}>
        {step === "Backup" && (
          <>
            <SettingRow
              title={t("systemUpdate.backup.where")}
              description={<span className="font-mono wrap-anywhere">{run.backupHostPath ?? run.backupPath}</span>}
            >
              {run.backupHostPath && (
                <p className="text-muted-foreground text-xs">
                  {t("systemUpdate.backup.inside")} <span className="font-mono wrap-anywhere">{run.backupPath}</span>
                </p>
              )}
              <p className="text-muted-foreground text-xs">{t("systemUpdate.backup.plain")}</p>
            </SettingRow>
            <SettingRow
              title={t("systemUpdate.backup.upload")}
              description={t("systemUpdate.backup.uploadDescription")}
              htmlFor="update-upload"
              control={
                <Checkbox
                  id="update-upload"
                  disabled={run.stepState === "Running" || run.stepState === "Done"}
                  checked={run.stepState === "Ready" ? upload : run.uploadBackup}
                  onCheckedChange={(checked) => setUpload(checked === true)}
                />
              }
            />
            {run.backupSizeBytes != null && (
              <SettingRow
                title={t("systemUpdate.backup.written")}
                control={formatSize(run.backupSizeBytes)}
                description={run.backupObjectKey ? <span className="font-mono wrap-anywhere">{run.backupObjectKey}</span> : undefined}
              />
            )}
          </>
        )}

        {step === "Finish" && <ItemsTable run={run} items={run.items} />}
        {step === "Finish" && run.backupSizeBytes != null && (
          <SettingRow
            title={t("systemUpdate.finish.deleteBackup")}
            description={<span className="font-mono wrap-anywhere">{run.backupHostPath ?? run.backupPath}</span>}
            htmlFor="update-delete-backup"
            control={<Checkbox id="update-delete-backup" checked={deleteBackup} onCheckedChange={(checked) => setDeleteBackup(checked === true)} />}
          />
        )}

        {items.length > 0 && <ItemsTable run={run} items={items} />}

        {run.stepMessage && (
          <p className={cn("px-4 py-3.5 text-sm", run.stepState === "Failed" ? "text-bad" : "text-warn")}>{run.stepMessage}</p>
        )}
      </SettingsGroup>

      <div aria-live="polite" className="empty:hidden">
        {error && (
          <ErrorText>
            {t(error.key)} {error.detail}
          </ErrorText>
        )}
      </div>

      <div className="flex flex-wrap items-center justify-between gap-2">
        <ConfirmAction
          title={t("systemUpdate.run.cancelTitle")}
          description={t("systemUpdate.run.cancelDescription")}
          confirmLabel={t("systemUpdate.run.cancel")}
          disabled={!actions.cancel || pending}
          onConfirm={() => cancel.mutate(run.id)}
        >
          {t("systemUpdate.run.cancel")}
        </ConfirmAction>
        <div className="flex flex-wrap gap-2">
          {actions.skipStep && (
            <Button variant="outline" disabled={pending} onClick={() => advance.mutate(run.id)}>
              {t("systemUpdate.run.skipBackup")}
            </Button>
          )}
          {actions.retry && (
            <Button variant="outline" disabled={pending} onClick={() => start.mutate({ id: run.id, uploadBackup: run.uploadBackup })}>
              {t("systemUpdate.run.retry")}
            </Button>
          )}
          {actions.advance && (
            <Button variant={run.stepState === "Failed" ? "outline" : "default"} disabled={pending} onClick={() => advance.mutate(run.id)}>
              {t(run.stepState === "Failed" ? "systemUpdate.run.continueAnyway" : "systemUpdate.next")}
            </Button>
          )}
          {actions.start && (
            <Button disabled={pending} onClick={() => start.mutate({ id: run.id, uploadBackup: upload })}>
              {pending && <Loader2Icon data-icon="inline-start" className="animate-spin" />}
              {t(`systemUpdate.startStep.${step}`)}
            </Button>
          )}
          {run.stepState === "Running" && (
            <Button disabled>
              <Loader2Icon data-icon="inline-start" className="animate-spin" />
              {t("systemUpdate.run.running")}
            </Button>
          )}
          {actions.complete && (
            <Button disabled={pending} onClick={() => complete.mutate({ id: run.id, deleteBackup })}>
              {t("systemUpdate.finish.complete")}
            </Button>
          )}
        </div>
      </div>
    </div>
  );
}

function ItemsTable({ run, items }: { run: UpdateRun; items: UpdateRunItem[] }) {
  const { t } = useTranslation();
  const skip = useSkipUpdateItemMutation();
  const error = skip.error ? describeError(skip.error) : undefined;
  const to = run.channel === "Main" ? `main @ ${shortCommit(run.targetTag)}` : run.targetTag;

  return (
    <ul className="divide-y">
      {items.map((item) => (
        <li key={item.sequence} className="grid gap-1.5 px-4 py-3">
          <div className="flex flex-wrap items-center justify-between gap-2">
            <div className="flex min-w-0 flex-wrap items-center gap-x-2 gap-y-1">
              <span className="font-medium wrap-anywhere">{item.containerName}</span>
              <span className="text-muted-foreground text-sm">
                {t(`systemUpdate.components.${item.component}`)} · {item.environmentName}
              </span>
              <span className="text-muted-foreground font-mono text-xs">
                {item.fromLabel} → {to}
              </span>
            </div>
            <div className="flex items-center gap-2">
              <StatePill tone={itemTone(item.state)} dot={item.state === "Pulling" || item.state === "Updating"}>
                {t(`systemUpdate.itemStates.${item.state}`)}
              </StatePill>
              {canSkipItem(run, item) && (
                <Button size="sm" variant="ghost" disabled={skip.isPending} onClick={() => skip.mutate({ id: run.id, sequence: Number(item.sequence) })}>
                  {t("systemUpdate.run.skip")}
                </Button>
              )}
            </div>
          </div>
          {item.message && <p className={cn("text-sm wrap-anywhere", item.state === "Failed" ? "text-bad" : "text-muted-foreground")}>{item.message}</p>}
          {item.log && (
            <details>
              <summary className="text-muted-foreground cursor-pointer text-xs">{t("systemUpdate.run.log")}</summary>
              <pre className="bg-muted mt-1 max-h-72 overflow-y-auto rounded-md p-2 font-mono text-xs whitespace-pre-wrap wrap-anywhere">{item.log}</pre>
            </details>
          )}
        </li>
      ))}
      {error && (
        <li className="px-4 py-3">
          <ErrorText>
            {t(error.key)} {error.detail}
          </ErrorText>
        </li>
      )}
    </ul>
  );
}

function UpdateLoadError({ error }: ErrorComponentProps) {
  const { t } = useTranslation();
  const { key, detail } = describeError(error);

  return (
    <ErrorText>
      {t("systemUpdate.loadFailed")} {t(key)} {detail}
    </ErrorText>
  );
}

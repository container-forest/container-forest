import { zodResolver } from "@hookform/resolvers/zod";
import { useQuery } from "@tanstack/react-query";
import { type ErrorComponentProps, Link, useNavigate } from "@tanstack/react-router";
import { Controller, useForm } from "react-hook-form";
import { useTranslation } from "react-i18next";
import { hasStatus } from "@/api/client";
import { deploymentsQuery, repositoriesQuery } from "@/api/queries";
import {
  useChangeStackSourceMutation,
  useForgetStack,
  useRemoveStackMutation,
  useSetDeployOnPushMutation,
  useSetRequireImageDigestsMutation,
  useSetRequireSignedCommitsMutation,
  useSetRestartOnFileChangeMutation,
} from "@/api/stacks";
import { ConfirmAction } from "@/components/confirm-action";
import { ErrorText, FieldError } from "@/components/form-messages";
import { ChevronRightIcon, Loader2Icon, Trash2Icon } from "@/components/icons";
import { useNow } from "@/components/home/home-cards";
import { Button } from "@/components/ui/button";
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Switch } from "@/components/ui/switch";
import { SettingRow } from "@/components/layout/setting-rows";
import { originParam } from "@/features/navigation/back";
import { deploymentLink, stackDeploymentsLink, stacksLink } from "@/features/navigation/paths";
import { useEnvironmentSlug } from "@/components/navigation/use-environment-slug";
import {
  DEPLOYMENT_POLL_MS,
  type Deployment,
  type Stack,
  type StackAction,
  type StackCommandResult,
  type StackSourceForm,
  describeError,
  hasUnfinished,
  receivesPushes,
  shortCommit,
  stackSourceSchema,
} from "@/features/stacks/model";
import { formatAgo, formatDateTime } from "@/lib/format";
import { rowClass, rowLinkClass } from "@/lib/row-link";
import { cn } from "@/lib/utils";
import { useLiveStatus } from "@/components/live/hub-provider";
import { pollingInterval } from "@/features/live/model";

/** How many deployments the stack's screen lists; the history screen has the rest. */
export const RECENT_DEPLOYMENTS = 5;

/** What compose printed for a restart or down; a failure is a result too, with the reason. */
export function CommandOutput({ action, result }: { action: StackAction; result: StackCommandResult }) {
  const { t } = useTranslation();

  return (
    <div className="grid gap-2">
      {result.succeeded ? (
        <p role="status" className="text-sm">
          {t(`stack.actions.done.${action}`)}
        </p>
      ) : (
        <ErrorText>
          {t("stack.actions.composeFailed")} {result.error}
        </ErrorText>
      )}
      {result.output.length > 0 && (
        <pre className="bg-muted max-h-64 overflow-auto rounded-md p-3 font-mono text-xs whitespace-pre-wrap" lang="en">
          {result.output.join("\n")}
        </pre>
      )}
    </div>
  );
}

/** The stack editor: repository, branch and compose file; editors only. Keyed by the source, so a save starts over. */
export function SourceCard({ stack }: { stack: Stack }) {
  const { t } = useTranslation();
  const repositories = useQuery({ ...repositoriesQuery, enabled: stack.canDeploy });
  const change = useChangeStackSourceMutation(stack.id);
  const {
    register,
    control,
    handleSubmit,
    reset,
    formState: { errors, isDirty },
  } = useForm<StackSourceForm>({
    resolver: zodResolver(stackSourceSchema),
    defaultValues: { repositoryId: stack.repositoryId, branch: stack.branch, composePath: stack.composePath },
  });

  const onSubmit = handleSubmit((form) => change.mutate(form));
  const changeError = change.error ? describeError(change.error) : undefined;

  if (!stack.canDeploy) {
    return (
      <Card>
        <CardHeader>
          <CardTitle>{t("stack.source.title")}</CardTitle>
        </CardHeader>
        <CardContent className="grid gap-1 text-sm">
          <div>{stack.repositoryName ?? t("stacks.repositoryGone")}</div>
          <div className="text-muted-foreground font-mono text-xs">
            {stack.branch} · {stack.composePath}
          </div>
        </CardContent>
      </Card>
    );
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("stack.source.title")}</CardTitle>
        <CardDescription>{t("stack.source.description")}</CardDescription>
      </CardHeader>
      <CardContent>
        <form className="grid gap-4" noValidate onSubmit={onSubmit}>
          <div className="grid gap-1.5">
            <Label htmlFor="source-repository">{t("stacks.form.repository")}</Label>
            <Controller
              control={control}
              name="repositoryId"
              render={({ field }) => (
                <Select value={field.value} onValueChange={(value) => value !== "" && field.onChange(value)}>
                  <SelectTrigger id="source-repository" className="w-full max-w-sm">
                    <SelectValue placeholder={stack.repositoryName ?? t("stacks.repositoryGone")} />
                  </SelectTrigger>
                  <SelectContent>
                    {(repositories.data ?? []).map((repository) => (
                      <SelectItem key={repository.id} value={repository.id}>
                        {/* Names need not be unique (ADR-0006): the address tells them apart. */}
                        {repository.name} — {repository.url}
                      </SelectItem>
                    ))}
                  </SelectContent>
                </Select>
              )}
            />
            <FieldError id="source-repository-error" message={errors.repositoryId?.message} />
            {repositories.isError && <ErrorText>{t("stacks.form.repositoriesFailed")}</ErrorText>}
          </div>
          <div className="grid items-start gap-3 sm:grid-cols-2">
            <div className="grid gap-1.5">
              <Label htmlFor="source-branch">{t("stacks.form.branch")}</Label>
              <Input
                id="source-branch"
                autoComplete="off"
                aria-invalid={errors.branch ? true : undefined}
                aria-describedby={errors.branch ? "source-branch-error" : undefined}
                {...register("branch")}
              />
              <FieldError id="source-branch-error" message={errors.branch?.message} />
            </div>
            <div className="grid gap-1.5">
              <Label htmlFor="source-compose-path">{t("stacks.form.composePath")}</Label>
              <Input
                id="source-compose-path"
                autoComplete="off"
                className="font-mono"
                aria-invalid={errors.composePath ? true : undefined}
                aria-describedby={errors.composePath ? "source-compose-path-error" : "source-compose-path-hint"}
                {...register("composePath")}
              />
              {errors.composePath ? (
                <FieldError id="source-compose-path-error" message={errors.composePath.message} />
              ) : (
                <p id="source-compose-path-hint" className="text-muted-foreground text-sm">
                  {t("stacks.form.composePathHint")}
                </p>
              )}
            </div>
          </div>
          {changeError && (
            <ErrorText>
              {t(changeError.key)} {changeError.detail}
            </ErrorText>
          )}
          {change.isSuccess && !isDirty && (
            <p role="status" className="text-sm">
              {t("stack.source.saved")}
            </p>
          )}
          <div className="flex gap-2">
            <Button type="submit" disabled={!isDirty || change.isPending}>
              {change.isPending && <Loader2Icon data-icon="inline-start" className="animate-spin" />}
              {t("stack.source.save")}
            </Button>
            <Button
              type="button"
              variant="ghost"
              disabled={!isDirty || change.isPending}
              onClick={() => {
                reset();
                change.reset();
              }}
            >
              {t("stack.source.discard")}
            </Button>
          </div>
        </form>
      </CardContent>
    </Card>
  );
}

/** Deploying on push: the stack's switch; the repository's webhook is the administrator's (repositories screen). */
export function DeployOnPushRow({ stack }: { stack: Stack }) {
  const { t } = useTranslation();
  const repositories = useQuery(repositoriesQuery);
  const change = useSetDeployOnPushMutation(stack.id);
  const repository = repositories.data?.find((r) => r.id === stack.repositoryId);
  const changeError = change.error ? describeError(change.error) : undefined;

  return (
    <SettingRow
      htmlFor="deploy-on-push"
      title={t("stack.push.title")}
      description={t("stack.push.description", { branch: stack.branch })}
      control={
        <Switch
          id="deploy-on-push"
          checked={change.isPending ? change.variables : stack.deployOnPush}
          disabled={change.isPending}
          onCheckedChange={(enabled) => change.mutate(enabled)}
        />
      }
    >
      <div aria-live="polite" className="empty:-mt-3">
        {stack.deployOnPush && repository !== undefined && !receivesPushes(repository) && (
          <p className="text-muted-foreground text-sm">{t("stack.push.noWebhook")}</p>
        )}
        {changeError && (
          <ErrorText>
            {t("stack.push.failed")} {t(changeError.key)} {changeError.detail}
          </ErrorText>
        )}
      </div>
    </SettingRow>
  );
}

/** Whose content the stack deploys (ADR-0011): only signed or approved commits, and only images pinned by digest. */
export function EndorsementRows({ stack }: { stack: Stack }) {
  const { t } = useTranslation();
  const signed = useSetRequireSignedCommitsMutation(stack.id);
  const digests = useSetRequireImageDigestsMutation(stack.id);
  const failure = (error: unknown) => {
    const { key, detail } = describeError(error);
    return (
      <ErrorText>
        {t("stack.endorsement.failed")} {t(key)} {detail}
      </ErrorText>
    );
  };

  return (
    <>
      <SettingRow
        htmlFor="require-signed-commits"
        title={t("stack.endorsement.signedLabel")}
        description={t("stack.endorsement.signedHint")}
        control={
          <Switch
            id="require-signed-commits"
            checked={signed.isPending ? signed.variables : stack.requireSignedCommits}
            disabled={signed.isPending}
            onCheckedChange={(enabled) => {
              digests.reset();
              signed.mutate(enabled);
            }}
          />
        }
      >
        <div aria-live="polite" className="empty:-mt-3">{signed.error && failure(signed.error)}</div>
      </SettingRow>
      <SettingRow
        htmlFor="require-image-digests"
        title={t("stack.endorsement.digestsLabel")}
        description={t("stack.endorsement.digestsHint")}
        control={
          <Switch
            id="require-image-digests"
            checked={digests.isPending ? digests.variables : stack.requireImageDigests}
            disabled={digests.isPending}
            onCheckedChange={(enabled) => {
              signed.reset();
              digests.mutate(enabled);
            }}
          />
        }
      >
        <div aria-live="polite" className="empty:-mt-3">{digests.error && failure(digests.error)}</div>
      </SettingRow>
    </>
  );
}

export function RestartOnFileChangeRow({ stack }: { stack: Stack }) {
  const { t } = useTranslation();
  const change = useSetRestartOnFileChangeMutation(stack.id);
  const changeError = change.error ? describeError(change.error) : undefined;

  return (
    <SettingRow
      htmlFor="restart-on-file-change"
      title={t("stack.restartOnFileChange.title")}
      description={t("stack.restartOnFileChange.description")}
      control={
        <Switch
          id="restart-on-file-change"
          checked={change.isPending ? change.variables : stack.restartOnFileChange}
          disabled={change.isPending}
          onCheckedChange={(enabled) => change.mutate(enabled)}
        />
      }
    >
      <div aria-live="polite" className="empty:-mt-3">
        {changeError && (
          <ErrorText>
            {t("stack.restartOnFileChange.failed")} {t(changeError.key)} {changeError.detail}
          </ErrorText>
        )}
      </div>
    </SettingRow>
  );
}

export function RecentDeploymentsCard({ stack }: { stack: Stack }) {
  const env = useEnvironmentSlug();
  const { t, i18n } = useTranslation();
  const live = useLiveStatus();
  const now = useNow();
  const deployments = useQuery({
    ...deploymentsQuery(stack.id),
    // A queued or running deployment changes on its own; live updates follow it, polling only without them.
    refetchInterval: (query) =>
      query.state.data && hasUnfinished(query.state.data) ? pollingInterval(live, DEPLOYMENT_POLL_MS) : false,
  });
  const recent = (deployments.data ?? []).slice(0, RECENT_DEPLOYMENTS);

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("stack.recent.title")}</CardTitle>
        <CardAction>
          <Link {...stackDeploymentsLink(env, stack.name)} className="text-primary flex items-center gap-0.5 text-[13px] font-semibold">
            {t("stack.recent.all")}
            <ChevronRightIcon className="size-4" />
          </Link>
        </CardAction>
      </CardHeader>
      <CardContent>
        {deployments.isPending ? (
          <p className="text-muted-foreground flex items-center gap-2 text-sm">
            <Loader2Icon className="animate-spin" />
            {t("deployments.loading")}
          </p>
        ) : deployments.isError ? (
          <ErrorText>{t("deployments.loadFailed")}</ErrorText>
        ) : recent.length === 0 ? (
          <p className="text-muted-foreground text-sm">{t("deployments.empty")}</p>
        ) : (
          <ul className="grid">
            {recent.map((deployment) => (
              <li
                key={deployment.id}
                className={cn(
                  "border-border/60 -mx-2 grid grid-cols-[auto_1fr_auto] items-center gap-x-2.5 gap-y-0.5 rounded-md border-b px-2 py-2 last:border-b-0",
                  rowClass,
                )}
              >
                <DeploymentDot status={deployment.status} />
                <Link
                  {...deploymentLink(env, stack.name, deployment.number)}
                  search={{ from: originParam({ kind: "stack", stackName: stack.name }) }}
                  className={cn("min-w-0 truncate", rowLinkClass)}
                  title={deployment.commitSubject ?? undefined}
                >
                  {deployment.commitSubject ?? t("deployment.title", { date: formatDateTime(deployment.queuedAt, i18n.resolvedLanguage) })}
                </Link>
                <time
                  dateTime={deployment.queuedAt}
                  title={formatDateTime(deployment.queuedAt, i18n.resolvedLanguage)}
                  className="text-muted-foreground row-span-2 text-xs whitespace-nowrap"
                >
                  {formatAgo(deployment.queuedAt, now, i18n.resolvedLanguage)}
                </time>
                <small className="text-muted-foreground col-start-2 truncate font-mono text-xs">
                  {[deployment.commit && shortCommit(deployment.commit), t(`stack.header.by.${deployment.trigger}`), deployment.status === "Failed" && t("stack.recent.failed")]
                    .filter(Boolean)
                    .join(" · ")}
                </small>
              </li>
            ))}
          </ul>
        )}
      </CardContent>
    </Card>
  );
}

/** The coloured dot of a deployment's outcome in short lists. */
export function DeploymentDot({ status }: { status: Deployment["status"] }) {
  const { t } = useTranslation();
  const tone =
    status === "Succeeded" ? "bg-ok" : status === "Failed" ? "bg-bad" : status === "Cancelled" ? "bg-muted-foreground" : "bg-primary animate-pulse";
  return <span role="img" aria-label={t(`deployments.status.${status}`)} className={cn("inline-block size-2 shrink-0 rounded-full", tone)} />;
}

/** Removing the stack from the system; only one without containers, so a deployed stack is taken down first. */
export function RemoveStackCard({ stack }: { stack: Stack }) {
  const env = useEnvironmentSlug();
  const { t } = useTranslation();
  const navigate = useNavigate();
  const deployments = useQuery(deploymentsQuery(stack.id));
  const remove = useRemoveStackMutation(stack.id);
  const forget = useForgetStack();
  const removeError = remove.error ? describeError(remove.error) : undefined;

  const deployed = stack.deployedCommit !== null;
  const deploying = deployments.data !== undefined && hasUnfinished(deployments.data);

  const onRemove = () =>
    remove.mutate(undefined, {
      // Leave the screen first: its query would refetch the removed stack.
      onSuccess: async () => {
        await navigate({ ...stacksLink(env), replace: true });
        await forget(stack);
      },
    });

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("stack.remove.title")}</CardTitle>
        <CardDescription>{t("stack.remove.description")}</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-3">
        <div>
          <ConfirmAction
            variant="destructive"
            title={t("stack.remove.confirmTitle", { name: stack.name })}
            description={t("stack.remove.confirmDescription")}
            confirmLabel={t("stack.remove.action")}
            disabled={deployed || deploying || remove.isPending}
            onConfirm={onRemove}
          >
            {remove.isPending ? (
              <Loader2Icon data-icon="inline-start" className="animate-spin" />
            ) : (
              <Trash2Icon data-icon="inline-start" />
            )}
            {t("stack.remove.action")}
          </ConfirmAction>
        </div>
        <div aria-live="polite">
          {deployed && <p className="text-muted-foreground text-sm">{t("stack.remove.deployed")}</p>}
          {removeError && (
            <ErrorText>
              {t("stack.remove.failed")} {t(removeError.key)} {removeError.detail}
            </ErrorText>
          )}
        </div>
      </CardContent>
    </Card>
  );
}

export function StackLoadError({ error }: ErrorComponentProps) {
  const { t } = useTranslation();

  return <ErrorText>{hasStatus(error, 404) ? t("stack.notFound") : t("stack.loadFailed")}</ErrorText>;
}

import { zodResolver } from "@hookform/resolvers/zod";
import { useQuery, useQueryClient, useSuspenseQuery } from "@tanstack/react-query";
import { type ErrorComponentProps, Link, createFileRoute, useNavigate } from "@tanstack/react-router";
import { useState } from "react";
import { Controller, useForm } from "react-hook-form";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { hasStatus } from "@/api/client";
import { containersQuery, deploymentsQuery, repositoriesQuery, stackQuery } from "@/api/queries";
import {
  useChangeStackSourceMutation,
  useDeployStackMutation,
  useForgetStack,
  useReleaseHoldMutation,
  useRemoveStackMutation,
  useSetDeployOnPushMutation,
  useSetRequireImageDigestsMutation,
  useSetRequireSignedCommitsMutation,
  useSetRestartOnFileChangeMutation,
  useStackActionMutation,
} from "@/api/stacks";
import { ConfirmAction } from "@/components/confirm-action";
import { ErrorText, FieldError } from "@/components/form-messages";
import {
  ArrowRightIcon,
  Loader2Icon,
  PlayIcon,
  RefreshCwIcon,
  RotateCwIcon,
  SquareIcon,
  Trash2Icon,
  UndoIcon,
} from "@/components/icons";
import { ImageHookCard } from "@/components/images/image-hook-card";
import { ImagePoliciesCard } from "@/components/images/image-policies-card";
import { BackLink, useBack } from "@/components/navigation/back-link";
import { DeployHookCard } from "@/components/stacks/deploy-hook-card";
import { PolicyAllowancesCard } from "@/components/stacks/policy-allowances-card";
import { StackSecretsCard } from "@/components/secrets/stack-secrets-card";
import { StackMetricsCard } from "@/components/metrics/metrics-card";
import { StackContainersCard } from "@/components/stacks/stack-containers-card";
import { DeploymentStatusBadge } from "@/components/stacks/deployment-status-badge";
import { Badge } from "@/components/ui/badge";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { Select, SelectContent, SelectItem, SelectTrigger, SelectValue } from "@/components/ui/select";
import { Switch } from "@/components/ui/switch";
import { fromSearchSchema, listSearchFor, originParam } from "@/features/navigation/back";
import { deploymentLink, stackDeploymentsLink, stacksLink } from "@/features/navigation/paths";
import { useEnvironmentSlug } from "@/components/navigation/use-environment-slug";
import {
  DEPLOYMENT_POLL_MS,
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
import { formatDateTime } from "@/lib/format";
import { rowClass, rowLinkClass } from "@/lib/row-link";
import { cn } from "@/lib/utils";
import { useLiveStatus } from "@/components/live/hub-provider";
import { pollingInterval } from "@/features/live/model";

/** How many deployments the stack's screen lists; the history screen has the rest. */
const RECENT_DEPLOYMENTS = 5;

export const Route = createFileRoute("/_authed/env/$env/stacks/$stack/")({
  validateSearch: z.object({ from: fromSearchSchema }),
  loader: ({ context }) => context.queryClient.ensureQueryData(stackQuery(context.stackId)),
  component: StackScreen,
  errorComponent: StackLoadError,
});

/** One stack: deploy, restart and take down; its source (the stack editor); its latest deployments. */
function StackScreen() {
  const { t, i18n } = useTranslation();
  const { stackId } = Route.useRouteContext();
  const { env } = Route.useParams();
  const { data: stack } = useSuspenseQuery(stackQuery(stackId));
  const back = useBack(Route.useSearch().from, { env }, {
    link: { ...stacksLink(env), search: listSearchFor("stacks", stack.environmentId) },
    label: t("stack.back"),
  });

  return (
    <div className="mx-auto grid w-full max-w-4xl gap-6">
      <div className="grid gap-3">
        <BackLink {...back} />
        <div className="flex flex-wrap items-center gap-3">
          <h1 className="font-heading text-2xl font-semibold">{stack.name}</h1>
          {stack.isSystem && <Badge variant="outline">{t("stacks.system")}</Badge>}
        </div>
        <p className="text-muted-foreground text-sm">
          {stack.deployedCommit && stack.deployedAt
            ? t("stack.deployedAt", { commit: shortCommit(stack.deployedCommit), date: formatDateTime(stack.deployedAt, i18n.resolvedLanguage) })
            : t("stacks.notDeployed")}
        </p>
      </div>

      {stack.heldCommit && <HoldCard stack={stack} heldCommit={stack.heldCommit} />}
      <ActionsCard stack={stack} />
      <StackContainersCard
        environmentId={stack.environmentId}
        stackName={stack.name}
        emptyText={t("stack.containers.empty")}
        from={originParam({ kind: "stack", stackName: stack.name })}
      />
      <StackMetricsCard stackId={stack.id} />
      <SourceCard key={`${stack.repositoryId}/${stack.branch}/${stack.composePath}`} stack={stack} />
      {!stack.isSystem && <StackSecretsCard stack={stack} />}
      {stack.canDeploy && !stack.isSystem && <EndorsementCard stack={stack} />}
      {!stack.isSystem && (stack.canAdministerEnvironment || stack.policyAllowances.length > 0 || stack.policyUnrestricted) && (
        <PolicyAllowancesCard stack={stack} />
      )}
      {stack.canDeploy && !stack.isSystem && <DeployOnPushCard stack={stack} />}
      {stack.canDeploy && !stack.isSystem && <RestartOnFileChangeCard stack={stack} />}
      {stack.canDeploy && !stack.isSystem && <DeployHookCard stack={stack} />}
      {!stack.isSystem && <ImagePoliciesCard stack={stack} />}
      {stack.canDeploy && !stack.isSystem && <ImageHookCard stack={stack} />}
      <RecentDeploymentsCard stack={stack} />
      {stack.canRemove && <RemoveStackCard stack={stack} />}
    </div>
  );
}

/**
 * The stack runs the commit of a rollback, and automatic deployments leave it alone; deploying the branch or releasing
 * the hold ends it.
 */
function HoldCard({ stack, heldCommit }: { stack: Stack; heldCommit: string }) {
  const { t, i18n } = useTranslation();
  const release = useReleaseHoldMutation(stack.id);
  const error = release.error ? describeError(release.error) : undefined;

  return (
    <Card className="border-amber-500/50">
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          <UndoIcon className="size-5 text-amber-600 dark:text-amber-400" />
          {t("stack.hold.title", { commit: shortCommit(heldCommit) })}
        </CardTitle>
        <CardDescription>
          {t("stack.hold.description", { date: stack.heldSince ? formatDateTime(stack.heldSince, i18n.resolvedLanguage) : "—" })}
        </CardDescription>
      </CardHeader>
      {stack.canDeploy && (
        <CardContent className="grid gap-2">
          <div>
            <ConfirmAction
              title={t("stack.hold.confirmTitle", { name: stack.name })}
              description={t("stack.hold.confirmDescription")}
              confirmLabel={t("stack.hold.release")}
              disabled={release.isPending}
              onConfirm={() => release.mutate()}
            >
              {release.isPending && <Loader2Icon data-icon="inline-start" className="animate-spin" />}
              {t("stack.hold.release")}
            </ConfirmAction>
          </div>
          <div aria-live="polite">
            {error && (
              <ErrorText>
                {t("stack.hold.failed")} {t(error.key)} {error.detail}
              </ErrorText>
            )}
          </div>
        </CardContent>
      )}
    </Card>
  );
}

function ActionsCard({ stack }: { stack: Stack }) {
  const env = useEnvironmentSlug();
  const { t } = useTranslation();
  const navigate = useNavigate();
  const deployments = useQuery(deploymentsQuery(stack.id));
  const queryClient = useQueryClient();
  const deploy = useDeployStackMutation(stack.id);
  const action = useStackActionMutation(stack.id);
  const [result, setResult] = useState<{ action: StackAction; result: StackCommandResult }>();

  const busy = deploy.isPending || action.isPending;
  // The aggregator answers 409 while a deployment is unfinished; the buttons say so before the click.
  const deploying = deployments.data !== undefined && hasUnfinished(deployments.data);

  const onDeploy = (pull: boolean) => {
    setResult(undefined);
    action.reset();
    deploy.mutate(pull, {
      onSuccess: (deployment) =>
        void navigate({
          ...deploymentLink(env, stack.name, deployment.number),
          search: { from: originParam({ kind: "stack", stackName: stack.name }) },
        }),
    });
  };

  const onAction = (kind: StackAction) => {
    setResult(undefined);
    deploy.reset();
    action.mutate(
      { action: kind },
      {
        onSuccess: (outcome) => setResult({ action: kind, result: outcome }),
        // The stack's containers below change with it.
        onSettled: () => queryClient.invalidateQueries({ queryKey: containersQuery(stack.environmentId).queryKey }),
      },
    );
  };

  const error = deploy.error ?? action.error;
  const errorText = error ? describeError(error) : undefined;

  if (!stack.canDeploy && !stack.canRestart) {
    return null;
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("stack.actions.title")}</CardTitle>
        <CardDescription>{stack.isSystem ? t("stack.actions.systemHint") : t("stack.actions.description")}</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4">
        <div className="flex flex-wrap gap-2">
          {stack.canDeploy && (
            <>
              <Button disabled={busy || deploying || stack.isSystem} onClick={() => onDeploy(false)}>
                {deploy.isPending && deploy.variables === false ? (
                  <Loader2Icon data-icon="inline-start" className="animate-spin" />
                ) : (
                  <PlayIcon data-icon="inline-start" />
                )}
                {t("stack.actions.deploy")}
              </Button>
              <Button variant="outline" disabled={busy || deploying || stack.isSystem} onClick={() => onDeploy(true)}>
                {deploy.isPending && deploy.variables === true ? (
                  <Loader2Icon data-icon="inline-start" className="animate-spin" />
                ) : (
                  <RefreshCwIcon data-icon="inline-start" />
                )}
                {t("stack.actions.deployWithPull")}
              </Button>
            </>
          )}
          {stack.canRestart && (
            <ConfirmAction
              title={t("stack.actions.confirmRestart.title", { name: stack.name })}
              description={t("stack.actions.confirmRestart.description")}
              confirmLabel={t("stack.actions.restart")}
              disabled={busy || deploying || stack.isSystem || stack.deployedCommit === null}
              onConfirm={() => onAction("restart")}
            >
              {action.isPending && action.variables?.action === "restart" ? (
                <Loader2Icon data-icon="inline-start" className="animate-spin" />
              ) : (
                <RotateCwIcon data-icon="inline-start" />
              )}
              {t("stack.actions.restart")}
            </ConfirmAction>
          )}
          {stack.canDeploy && (
            <ConfirmAction
              title={t("stack.actions.confirmDown.title", { name: stack.name })}
              description={t("stack.actions.confirmDown.description")}
              confirmLabel={t("stack.actions.down")}
              disabled={busy || deploying || stack.isSystem || stack.deployedCommit === null}
              onConfirm={() => onAction("down")}
            >
              {action.isPending && action.variables?.action === "down" ? (
                <Loader2Icon data-icon="inline-start" className="animate-spin" />
              ) : (
                <SquareIcon data-icon="inline-start" />
              )}
              {t("stack.actions.down")}
            </ConfirmAction>
          )}
        </div>

        <div aria-live="polite" className="grid gap-2">
          {deploying && (
            <p role="status" className="text-muted-foreground text-sm">
              {t("stack.actions.deploymentRunning")}
            </p>
          )}
          {action.isPending && (
            <p role="status" className="text-muted-foreground text-sm">
              {t("stack.actions.waiting")}
            </p>
          )}
          {errorText && (
            <ErrorText>
              {t(errorText.key)} {errorText.detail}
            </ErrorText>
          )}
          {result && <CommandOutput action={result.action} result={result.result} />}
        </div>
      </CardContent>
    </Card>
  );
}

/** What compose printed for a restart or down; a failure is a result too, with the reason. */
function CommandOutput({ action, result }: { action: StackAction; result: StackCommandResult }) {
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
function SourceCard({ stack }: { stack: Stack }) {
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
function DeployOnPushCard({ stack }: { stack: Stack }) {
  const { t } = useTranslation();
  const repositories = useQuery(repositoriesQuery);
  const change = useSetDeployOnPushMutation(stack.id);
  const repository = repositories.data?.find((r) => r.id === stack.repositoryId);
  const changeError = change.error ? describeError(change.error) : undefined;

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("stack.push.title")}</CardTitle>
        <CardDescription>{t("stack.push.description", { branch: stack.branch })}</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-3">
        <div className="flex items-center gap-3">
          <Switch
            id="deploy-on-push"
            checked={change.isPending ? change.variables : stack.deployOnPush}
            disabled={change.isPending}
            onCheckedChange={(enabled) => change.mutate(enabled)}
          />
          <Label htmlFor="deploy-on-push">{t("stack.push.label")}</Label>
        </div>
        <div aria-live="polite">
          {stack.deployOnPush && repository !== undefined && !receivesPushes(repository) && (
            <p className="text-muted-foreground text-sm">{t("stack.push.noWebhook")}</p>
          )}
          {changeError && (
            <ErrorText>
              {t("stack.push.failed")} {t(changeError.key)} {changeError.detail}
            </ErrorText>
          )}
        </div>
      </CardContent>
    </Card>
  );
}

/** Whose content the stack deploys (ADR-0011): only signed or approved commits, and only images pinned by digest. */
function EndorsementCard({ stack }: { stack: Stack }) {
  const { t } = useTranslation();
  const signed = useSetRequireSignedCommitsMutation(stack.id);
  const digests = useSetRequireImageDigestsMutation(stack.id);
  const error = signed.error ?? digests.error;
  const changeError = error ? describeError(error) : undefined;

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("stack.endorsement.title")}</CardTitle>
        <CardDescription>{t("stack.endorsement.description")}</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-4">
        <div className="grid gap-1">
          <div className="flex items-center gap-3">
            <Switch
              id="require-signed-commits"
              checked={signed.isPending ? signed.variables : stack.requireSignedCommits}
              disabled={signed.isPending}
              onCheckedChange={(enabled) => {
                digests.reset();
                signed.mutate(enabled);
              }}
            />
            <Label htmlFor="require-signed-commits">{t("stack.endorsement.signedLabel")}</Label>
          </div>
          <p className="text-muted-foreground text-sm">{t("stack.endorsement.signedHint")}</p>
        </div>
        <div className="grid gap-1">
          <div className="flex items-center gap-3">
            <Switch
              id="require-image-digests"
              checked={digests.isPending ? digests.variables : stack.requireImageDigests}
              disabled={digests.isPending}
              onCheckedChange={(enabled) => {
                signed.reset();
                digests.mutate(enabled);
              }}
            />
            <Label htmlFor="require-image-digests">{t("stack.endorsement.digestsLabel")}</Label>
          </div>
          <p className="text-muted-foreground text-sm">{t("stack.endorsement.digestsHint")}</p>
        </div>
        <div aria-live="polite">
          {changeError && (
            <ErrorText>
              {t("stack.endorsement.failed")} {t(changeError.key)} {changeError.detail}
            </ErrorText>
          )}
        </div>
      </CardContent>
    </Card>
  );
}

function RestartOnFileChangeCard({ stack }: { stack: Stack }) {
  const { t } = useTranslation();
  const change = useSetRestartOnFileChangeMutation(stack.id);
  const changeError = change.error ? describeError(change.error) : undefined;

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("stack.restartOnFileChange.title")}</CardTitle>
        <CardDescription>{t("stack.restartOnFileChange.description")}</CardDescription>
      </CardHeader>
      <CardContent className="grid gap-3">
        <div className="flex items-center gap-3">
          <Switch
            id="restart-on-file-change"
            checked={change.isPending ? change.variables : stack.restartOnFileChange}
            disabled={change.isPending}
            onCheckedChange={(enabled) => change.mutate(enabled)}
          />
          <Label htmlFor="restart-on-file-change">{t("stack.restartOnFileChange.label")}</Label>
        </div>
        <div aria-live="polite">
          {changeError && (
            <ErrorText>
              {t("stack.restartOnFileChange.failed")} {t(changeError.key)} {changeError.detail}
            </ErrorText>
          )}
        </div>
      </CardContent>
    </Card>
  );
}

function RecentDeploymentsCard({ stack }: { stack: Stack }) {
  const env = useEnvironmentSlug();
  const { t, i18n } = useTranslation();
  const live = useLiveStatus();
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
      </CardHeader>
      <CardContent className="grid gap-3">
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
          <ul className="-mx-2 grid gap-0.5">
            {recent.map((deployment) => (
              <li key={deployment.id} className={cn("flex flex-wrap items-center gap-3 rounded-md px-2 py-1.5 text-sm", rowClass)}>
                <DeploymentStatusBadge status={deployment.status} />
                <Link
                  {...deploymentLink(env, stack.name, deployment.number)}
                  search={{ from: originParam({ kind: "stack", stackName: stack.name }) }}
                  className={rowLinkClass}
                >
                  {formatDateTime(deployment.queuedAt, i18n.resolvedLanguage)}
                </Link>
                {deployment.commit && <span className="text-muted-foreground font-mono">{shortCommit(deployment.commit)}</span>}
              </li>
            ))}
          </ul>
        )}
        <Link
          {...stackDeploymentsLink(env, stack.name)}
          className="text-muted-foreground hover:text-foreground flex w-fit items-center gap-1 text-sm"
        >
          {t("stack.recent.all")}
          <ArrowRightIcon className="size-4" />
        </Link>
      </CardContent>
    </Card>
  );
}

/** Removing the stack from the system; only one without containers, so a deployed stack is taken down first. */
function RemoveStackCard({ stack }: { stack: Stack }) {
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

function StackLoadError({ error }: ErrorComponentProps) {
  const { t } = useTranslation();

  return <ErrorText>{hasStatus(error, 404) ? t("stack.notFound") : t("stack.loadFailed")}</ErrorText>;
}

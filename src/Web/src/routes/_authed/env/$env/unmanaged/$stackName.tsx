import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { Link, createFileRoute } from "@tanstack/react-router";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { auditQuery, environmentsQuery, unmanagedStacksQuery } from "@/api/queries";
import { useUnmanagedStackActionMutation } from "@/api/unmanaged-stacks";
import { ConfirmAction } from "@/components/confirm-action";
import { ErrorText } from "@/components/form-messages";
import { ChevronRightIcon, DownloadIcon, Loader2Icon, MoreHorizontalIcon, PlayIcon, RotateCwIcon, SquareIcon } from "@/components/icons";
import { Breadcrumbs } from "@/components/layout/breadcrumbs";
import { DocumentTitle } from "@/components/layout/document-title";
import { StatePill } from "@/components/layout/state-pill";
import { UnmanagedStackMetricsCard } from "@/components/metrics/metrics-card";
import { PageHeader } from "@/components/layout/page-header";
import { useOriginBack } from "@/components/navigation/back-link";
import { StackContainersCard } from "@/components/stacks/stack-containers-card";
import { Button } from "@/components/ui/button";
import { Card, CardAction, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { DropdownMenu, DropdownMenuContent, DropdownMenuItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu";
import { isKnownAction, isKnownChannel } from "@/features/audit/model";
import type { Environment } from "@/features/containers/model";
import { fromSearchSchema, listSearchFor, originParam } from "@/features/navigation/back";
import { environmentLink, stacksLink } from "@/features/navigation/paths";
import { describeError } from "@/features/stacks/model";
import {
  UNMANAGED_HISTORY_SIZE,
  type UnmanagedStack,
  type UnmanagedStackAction,
  isUnmanagedActionAllowed,
  isUnmanagedActionEnabled,
  isUnmanagedStackEntry,
  needsUnmanagedConfirmation,
  shortConfigFiles,
  unmanagedHistoryQuery,
  unmanagedHistorySearch,
  unmanagedStackActions,
} from "@/features/unmanaged-stacks/model";
import { formatDateTime, formatShortDateTime } from "@/lib/format";
import { cn } from "@/lib/utils";

export const Route = createFileRoute("/_authed/env/$env/unmanaged/$stackName")({
  validateSearch: z.object({ from: fromSearchSchema }),
  loader: ({ context }) => context.queryClient.ensureQueryData(environmentsQuery),
  component: UnmanagedStackScreen,
});

const icons = { up: PlayIcon, pull: DownloadIcon, restart: RotateCwIcon, down: SquareIcon } as const;

/**
 * One unmanaged stack (ADR-0016): its compose operations in the header, its containers and usage, where its files are,
 * and for administrators who ran what on it. The aggregator keeps nothing about it: everything comes from the agent's
 * list.
 */
function UnmanagedStackScreen() {
  const { t } = useTranslation();
  const { env, stackName } = Route.useParams();
  const { me, environmentId } = Route.useRouteContext();
  const { data: environments } = useSuspenseQuery(environmentsQuery);
  const environment = environments.find((e) => e.id === environmentId);
  const stacks = useQuery({ ...unmanagedStacksQuery(environmentId), enabled: environment?.isOnline === true });
  const stack = stacks.data?.find((s) => s.name === stackName);
  const action = useUnmanagedStackActionMutation(environmentId);
  const back = useOriginBack(Route.useSearch().from, { env });

  return (
    <div className="mx-auto grid w-full max-w-5xl gap-6">
      <DocumentTitle parts={[stackName]} />
      <PageHeader
        back={
          <Breadcrumbs
            back={back}
            items={[
              { label: environment?.name ?? env, link: environmentLink(env) },
              { label: t("layout.nav.stacks"), link: { ...stacksLink(env), search: listSearchFor("stacks", environmentId) } },
              { label: stackName },
            ]}
          />
        }
        title={stackName}
        badges={
          <>
            <StatePill tone="idle">{t("unmanagedStack.badge")}</StatePill>
            {stack?.isSystem && <StatePill tone="primary">{t("stacks.system")}</StatePill>}
            {stack && (
              <StatePill tone={stack.hasContainers ? "ok" : "idle"} dot>
                {stack.hasContainers ? t("unmanagedStacks.hasContainers") : t("unmanagedStacks.noContainers")}
              </StatePill>
            )}
          </>
        }
        meta={
          stack ? (
            <>
              <span className="text-foreground/80 font-mono">{stack.directory}</span>
              <span>{stack.hasContainers ? t("unmanagedStack.meta.byLabels") : t("unmanagedStack.meta.byDirectory")}</span>
              <span>{t("unmanagedStack.meta.byHand")}</span>
            </>
          ) : (
            environment && <span>{t("unmanagedStack.subtitle", { environment: environment.name })}</span>
          )
        }
        actions={stack && <HeaderActions stack={stack} action={action} />}
      />

      {environment === undefined ? (
        <ErrorText>{t("unmanagedStack.notFound")}</ErrorText>
      ) : !environment.isOnline ? (
        <p role="status" className="text-muted-foreground">
          {t("unmanagedStack.agentOffline")}
        </p>
      ) : stacks.isPending ? (
        <p className="text-muted-foreground flex items-center gap-2">
          <Loader2Icon className="animate-spin" />
          {t("unmanagedStack.loading")}
        </p>
      ) : stacks.isError ? (
        <ErrorText>
          {t("unmanagedStacks.loadFailed")} {t(describeError(stacks.error).key)} {describeError(stacks.error).detail}
        </ErrorText>
      ) : stack === undefined ? (
        // Its directory is gone or out of the roots, it became a managed stack, or the user has no role on the environment.
        <ErrorText>{t("unmanagedStack.notFound")}</ErrorText>
      ) : (
        <>
          <ActionResult stack={stack} action={action} />
          <div className={cn("grid items-start gap-4", me.isAdmin && "lg:grid-cols-[1.65fr_1fr]")}>
            <div className="grid min-w-0 gap-4">
              <StackContainersCard
                environmentId={environment.id}
                stackName={stack.name}
                emptyText={t("unmanagedStack.noContainers")}
                from={originParam({ kind: "unmanaged", stackName: stack.name })}
              />
              <UnmanagedStackMetricsCard environmentId={environment.id} stackName={stack.name} />
              <FilesCard stack={stack} />
            </div>
            {me.isAdmin && <HistoryCard environment={environment} stack={stack} />}
          </div>
        </>
      )}
    </div>
  );
}

type ActionMutation = ReturnType<typeof useUnmanagedStackActionMutation>;

/**
 * Bring up and restart as buttons, pull and take down in the ⋯ menu; restart and take down ask first. A part of
 * container-forest itself gets none: actions there could cut the connection to the host.
 */
function HeaderActions({ stack, action }: { stack: UnmanagedStack; action: ActionMutation }) {
  const { t } = useTranslation();
  const [confirm, setConfirm] = useState<"restart" | "down">();
  const allowed = unmanagedStackActions.filter((kind) => !stack.isSystem && isUnmanagedActionAllowed(kind, stack));
  if (allowed.length === 0) {
    return null;
  }

  const run = (kind: UnmanagedStackAction) => action.mutate({ stack: stack.name, action: kind });
  const enabled = (kind: UnmanagedStackAction) => !action.isPending && isUnmanagedActionEnabled(kind, stack);
  const icon = (kind: UnmanagedStackAction) => {
    const Icon = icons[kind];
    return action.isPending && action.variables?.action === kind ? (
      <Loader2Icon data-icon="inline-start" className="animate-spin" />
    ) : (
      <Icon data-icon="inline-start" />
    );
  };
  const menu = allowed.filter((kind) => kind === "pull" || kind === "down");

  return (
    <>
      {allowed.includes("up") && (
        <Button variant="outline" disabled={!enabled("up")} onClick={() => run("up")}>
          {icon("up")}
          {t("unmanagedStacks.actions.up")}
        </Button>
      )}
      {allowed.includes("restart") && (
        <Button variant="outline" disabled={!enabled("restart")} onClick={() => setConfirm("restart")}>
          {icon("restart")}
          {t("unmanagedStacks.actions.restart")}
        </Button>
      )}
      {menu.length > 0 && (
        <DropdownMenu>
          <DropdownMenuTrigger asChild>
            <Button variant="outline" size="icon" aria-label={t("unmanagedStack.more")} disabled={action.isPending}>
              <MoreHorizontalIcon />
            </Button>
          </DropdownMenuTrigger>
          <DropdownMenuContent align="end">
            {menu.map((kind) => {
              const Icon = icons[kind];
              return (
                <DropdownMenuItem
                  key={kind}
                  disabled={!enabled(kind)}
                  variant={kind === "down" ? "destructive" : "default"}
                  onSelect={() => (needsUnmanagedConfirmation(kind) ? setConfirm("down") : run(kind))}
                >
                  <Icon />
                  {t(`unmanagedStacks.actions.${kind}`)}
                </DropdownMenuItem>
              );
            })}
          </DropdownMenuContent>
        </DropdownMenu>
      )}
      {(["restart", "down"] as const).map((kind) => (
        <ConfirmAction
          key={kind}
          open={confirm === kind}
          onOpenChange={(open) => !open && setConfirm(undefined)}
          title={t(`unmanagedStacks.confirm.${kind}Title`, { name: stack.name })}
          description={t(`unmanagedStacks.confirm.${kind}Description`)}
          confirmLabel={t(`unmanagedStacks.actions.${kind}`)}
          onConfirm={() => {
            setConfirm(undefined);
            run(kind);
          }}
        />
      ))}
    </>
  );
}

/** What the last action did, under the header: compose's verdict and its output. */
function ActionResult({ stack, action }: { stack: UnmanagedStack; action: ActionMutation }) {
  const { t } = useTranslation();
  const errorText = action.error ? describeError(action.error) : undefined;

  return (
    <div aria-live="polite" className="grid gap-2 empty:hidden">
      {stack.isSystem && <p className="text-muted-foreground text-sm">{t("unmanagedStacks.systemHint")}</p>}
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
      {action.isSuccess &&
        (action.data.succeeded ? (
          <p role="status" className="text-sm">
            {t(`unmanagedStacks.done.${action.variables.action}`, { name: stack.name })}
          </p>
        ) : (
          <ErrorText>
            {t("stack.actions.composeFailed")} {action.data.error}
          </ErrorText>
        ))}
      {action.isSuccess && action.data.output.length > 0 && (
        <pre className="bg-muted max-h-64 overflow-auto rounded-md p-3 font-mono text-xs whitespace-pre-wrap" lang="en">
          {action.data.output.join("\n")}
        </pre>
      )}
    </div>
  );
}

/** Where the stack lives on the host: it is changed there, by hand, and brought up again from here. */
function FilesCard({ stack }: { stack: UnmanagedStack }) {
  const { t } = useTranslation();

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("unmanagedStack.files.title")}</CardTitle>
        <CardDescription>{t("unmanagedStack.files.description")}</CardDescription>
      </CardHeader>
      <CardContent>
        <dl className="grid gap-3 text-sm sm:grid-cols-[max-content_1fr] sm:gap-x-6">
          <dt className="text-muted-foreground">{t("unmanagedStack.files.directory")}</dt>
          <dd className="font-mono text-xs break-all sm:text-sm">{stack.directory}</dd>
          <dt className="text-muted-foreground">{t("unmanagedStack.files.composeFiles")}</dt>
          <dd>
            <ul className="grid gap-0.5 font-mono text-xs break-all sm:text-sm">
              {shortConfigFiles(stack).map((file) => (
                <li key={file}>{file}</li>
              ))}
            </ul>
          </dd>
          <dt className="text-muted-foreground">{t("unmanagedStack.files.foundBy")}</dt>
          <dd>{stack.hasContainers ? t("unmanagedStack.files.byLabels") : t("unmanagedStack.files.byDirectory")}</dd>
        </dl>
      </CardContent>
    </Card>
  );
}

/** Who ran what on the stack, from the audit log; the log is administrators' only, so is this card. */
function HistoryCard({ environment, stack }: { environment: Environment; stack: UnmanagedStack }) {
  const { t, i18n } = useTranslation();
  const history = useQuery(auditQuery(unmanagedHistoryQuery(environment.id, stack.name)));
  const entries = (history.data?.entries ?? []).filter((e) => isUnmanagedStackEntry(e, stack.name)).slice(0, UNMANAGED_HISTORY_SIZE);

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("unmanagedStack.history.title")}</CardTitle>
        <CardAction>
          <Link
            to="/audit"
            search={unmanagedHistorySearch(environment.id, stack.name)}
            className="text-primary inline-flex items-center text-[13px] font-semibold hover:underline"
          >
            {t("unmanagedStack.history.auditLink")}
            <ChevronRightIcon className="size-4" />
          </Link>
        </CardAction>
      </CardHeader>
      <CardContent>
        {history.isPending ? (
          <p className="text-muted-foreground flex items-center gap-2 text-sm">
            <Loader2Icon className="animate-spin" />
            {t("unmanagedStack.history.loading")}
          </p>
        ) : history.isError ? (
          <ErrorText>{t("unmanagedStack.history.loadFailed")}</ErrorText>
        ) : entries.length === 0 ? (
          <p className="text-muted-foreground text-sm">{t("unmanagedStack.history.empty")}</p>
        ) : (
          <ul className="divide-border/60 -my-2.5 grid divide-y">
            {entries.map((entry) => (
              <li key={entry.id} className="flex items-start gap-3 py-2.5">
                <span
                  aria-hidden
                  className={cn("mt-1.5 size-2 shrink-0 rounded-full", entry.outcome === "Succeeded" ? "bg-ok" : "bg-bad")}
                />
                <span className="grid min-w-0 flex-1 gap-0.5">
                  <span className="text-sm font-medium">
                    {isKnownAction(entry.action) ? t(`audit.actions.${entry.action}`) : entry.action}
                    {entry.outcome !== "Succeeded" && (
                      <span className="text-bad"> · {t(`audit.outcomes.${entry.outcome}`)}</span>
                    )}
                  </span>
                  <span className="text-muted-foreground text-xs">
                    {entry.actorName ?? t("audit.unknownActor")}
                    {" · "}
                    {isKnownChannel(entry.channel) ? t(`audit.channels.${entry.channel}`) : entry.channel}
                  </span>
                  {entry.details && (
                    // Written by the aggregator in English (why it failed or was refused); not translated.
                    <span className="text-muted-foreground text-xs break-words" lang="en">
                      {entry.details}
                    </span>
                  )}
                </span>
                <time
                  dateTime={entry.occurredAt}
                  title={formatDateTime(entry.occurredAt, i18n.resolvedLanguage)}
                  className="text-muted-foreground shrink-0 text-xs"
                >
                  {formatShortDateTime(entry.occurredAt, i18n.resolvedLanguage)}
                </time>
              </li>
            ))}
          </ul>
        )}
      </CardContent>
    </Card>
  );
}

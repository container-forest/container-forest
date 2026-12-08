import { useQueries, useSuspenseQuery } from "@tanstack/react-query";
import { Link, createFileRoute } from "@tanstack/react-router";
import { Fragment } from "react";
import { useTranslation } from "react-i18next";
import { notificationChannelsQuery, notificationRulesQuery } from "@/api/queries";
import { CreateChannelDialog } from "@/components/notifications/channel-dialog";
import { CreateRuleDialog, EditRuleEventsDialog } from "@/components/notifications/rule-dialogs";
import { PlusIcon } from "@/components/icons";
import { Button } from "@/components/ui/button";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import {
  type NotificationEventKind,
  type NotificationRule,
  eventGroups,
  problemKinds,
  ruleScope,
  rulesFor,
} from "@/features/notifications/model";
import { cn } from "@/lib/utils";

export const Route = createFileRoute("/_authed/notifications/rules")({
  loader: ({ context }) => context.queryClient.ensureQueryData(notificationChannelsQuery),
  component: RulesGrid,
});

/** Events down the side, channels across; a cell lists the rules of that channel sending that event, by their scope. */
function RulesGrid() {
  const { t } = useTranslation();
  const { data: channels } = useSuspenseQuery(notificationChannelsQuery);
  const rules = useQueries({ queries: channels.map((c) => notificationRulesQuery(c.id)) });

  if (channels.length === 0) {
    return (
      <div className="grid justify-items-start gap-3">
        <p className="text-muted-foreground">{t("notifications.channels.empty")}</p>
        <CreateChannelDialog />
      </div>
    );
  }

  return (
    <div className="grid grid-cols-1 gap-3">
      <p className="text-muted-foreground max-w-2xl text-sm">{t("notifications.grid.description")}</p>
      <div className="bg-card overflow-x-auto rounded-xl border">
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead className="min-w-48">{t("notifications.grid.event")}</TableHead>
              {channels.map((channel) => (
                <TableHead key={channel.id} className="text-center">
                  <span className="inline-flex items-center gap-1">
                    <Link
                      to="/notifications/channels/$channelId"
                      params={{ channelId: channel.id }}
                      className={cn("hover:underline", !channel.isEnabled && "text-muted-foreground line-through")}
                    >
                      #{channel.name}
                    </Link>
                    <CreateRuleDialog
                      channelId={channel.id}
                      trigger={
                        <Button
                          variant="ghost"
                          size="icon-xs"
                          aria-label={t("notifications.grid.newRule", { name: channel.name })}
                          title={t("notifications.grid.newRule", { name: channel.name })}
                        >
                          <PlusIcon />
                        </Button>
                      }
                    />
                  </span>
                </TableHead>
              ))}
            </TableRow>
          </TableHeader>
          <TableBody>
            {eventGroups.map((group) => (
              <Fragment key={group.key}>
                <TableRow className="hover:bg-transparent">
                  <TableCell colSpan={channels.length + 1} className="text-muted-foreground pt-4 text-xs font-semibold">
                    {t(`notifications.grid.groups.${group.key}`)}
                  </TableCell>
                </TableRow>
                {group.kinds.map((kind) => (
                  <TableRow key={kind}>
                    <TableCell className="whitespace-normal">{t(`notifications.grid.events.${kind}`)}</TableCell>
                    {channels.map((channel, i) => (
                      <TableCell key={channel.id} className="text-center whitespace-normal">
                        <RuleCell kind={kind} rules={rulesFor(rules[i]?.data, kind)} loading={rules[i]?.isPending ?? false} />
                      </TableCell>
                    ))}
                  </TableRow>
                ))}
              </Fragment>
            ))}
          </TableBody>
        </Table>
      </div>
    </div>
  );
}

function RuleCell({ kind, rules, loading }: { kind: NotificationEventKind; rules: NotificationRule[]; loading: boolean }) {
  const { t } = useTranslation();
  if (loading) {
    return <span className="text-muted-foreground">…</span>;
  }
  if (rules.length === 0) {
    return <span className="text-muted-foreground/50">—</span>;
  }

  const problem = problemKinds.has(kind);
  return (
    <span className="inline-flex flex-wrap justify-center gap-1">
      {rules.map((rule) => {
        const label = scopeLabel(rule, t("notifications.grid.everywhere"), t("notifications.grid.gone"));
        return (
          <EditRuleEventsDialog
            key={rule.id}
            rule={rule}
            trigger={
              <button
                type="button"
                title={t("notifications.grid.editRule", { scope: label })}
                className={cn(
                  "focus-visible:ring-ring/50 rounded-md border px-2 py-0.5 text-xs outline-none focus-visible:ring-3",
                  problem
                    ? "border-red-500/30 bg-red-500/10 text-red-700 hover:bg-red-500/20 dark:text-red-300"
                    : "border-primary/30 bg-primary/10 hover:bg-primary/20",
                  !rule.isEnabled && "line-through opacity-50",
                )}
              >
                {label}
              </button>
            }
          />
        );
      })}
    </span>
  );
}

function scopeLabel(rule: NotificationRule, everywhere: string, gone: string): string {
  const scope = ruleScope(rule);
  switch (scope.kind) {
    case "system":
      return everywhere;
    case "environment":
      return scope.environment ?? gone;
    case "stack":
      return `${scope.environment ?? gone} · ${scope.stack ?? gone}`;
  }
}

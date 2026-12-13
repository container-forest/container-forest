import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { Link, createFileRoute } from "@tanstack/react-router";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { environmentsQuery, openTerminalsQuery } from "@/api/queries";
import { useCloseTerminalMutation } from "@/api/terminals";
import { ConfirmAction } from "@/components/confirm-action";
import { ErrorText } from "@/components/form-messages";
import { Badge } from "@/components/ui/badge";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { describeError } from "@/features/stacks/model";
import { sessionKindKey, sessionLength } from "@/features/terminal/model";
import { containerLogsLink, slugOf } from "@/features/navigation/paths";
import { formatTimestamp } from "@/lib/format";

export const Route = createFileRoute("/_authed/audit/terminals")({
  loader: ({ context }) => context.queryClient.ensureQueryData(openTerminalsQuery),
  component: OpenTerminalsScreen,
  errorComponent: OpenTerminalsLoadError,
});

/** Terminals open right now (ADR-0022), for administrators: who holds which, since when, and a way to close one. */
function OpenTerminalsScreen() {
  const { t, i18n } = useTranslation();
  // Sessions open and close without an event: reading every few seconds is enough for this screen.
  const { data: terminals } = useSuspenseQuery({ ...openTerminalsQuery, refetchInterval: 5_000 });
  const { data: environments } = useQuery(environmentsQuery);
  const close = useCloseTerminalMutation();
  const closeError = close.error ? describeError(close.error) : undefined;
  const [now, setNow] = useState(() => new Date());
  useEffect(() => {
    const timer = window.setInterval(() => setNow(new Date()), 1000);
    return () => window.clearInterval(timer);
  }, []);

  return (
    <div className="grid gap-6">
      <div className="max-w-2xl">
        <p className="text-muted-foreground">{t("openTerminals.description")}</p>
      </div>

      {terminals.length === 0 ? (
        <p className="text-muted-foreground">{t("openTerminals.empty")}</p>
      ) : (
        <div className="bg-card rounded-[14px] border px-2 py-1">
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>{t("openTerminals.columns.user")}</TableHead>
                <TableHead>{t("openTerminals.columns.container")}</TableHead>
                <TableHead className="hidden @2xl:table-cell">{t("openTerminals.columns.kind")}</TableHead>
                <TableHead className="hidden @4xl:table-cell">{t("openTerminals.columns.started")}</TableHead>
                <TableHead>{t("openTerminals.columns.length")}</TableHead>
                <TableHead className="sr-only">{t("openTerminals.columns.actions")}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {terminals.map((terminal) => (
                <TableRow key={terminal.id}>
                  <TableCell className="font-medium">{terminal.userName}</TableCell>
                  <TableCell>
                    <div className="grid gap-0.5">
                      <ContainerName
                        env={slugOf(environments, terminal.environmentId)}
                        name={terminal.containerName}
                      />
                      <span className="text-muted-foreground text-xs">{terminal.environmentName}</span>
                    </div>
                  </TableCell>
                  <TableCell className="hidden @2xl:table-cell">
                    <div className="grid justify-items-start gap-1">
                      <Badge variant={terminal.input ? "secondary" : "outline"}>{t(sessionKindKey(terminal))}</Badge>
                      {terminal.kind === "exec" && <code className="text-muted-foreground font-mono text-xs">{terminal.details}</code>}
                    </div>
                  </TableCell>
                  <TableCell className="hidden text-sm whitespace-nowrap @4xl:table-cell">
                    {formatTimestamp(terminal.startedAt, i18n.resolvedLanguage)}
                  </TableCell>
                  <TableCell className="font-mono text-sm tabular-nums">{sessionLength(terminal.startedAt, now)}</TableCell>
                  <TableCell>
                    <div className="flex justify-end">
                      <ConfirmAction
                        variant="outline"
                        size="sm"
                        title={t("openTerminals.closeTitle", { user: terminal.userName, container: terminal.containerName })}
                        description={t(terminal.kind === "exec" ? "openTerminals.closeExec" : "openTerminals.closeAttach")}
                        confirmLabel={t("openTerminals.close")}
                        disabled={close.isPending}
                        onConfirm={() => close.mutate(terminal.id)}
                      >
                        {t("openTerminals.close")}
                      </ConfirmAction>
                    </div>
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      )}
      <div aria-live="polite">
        {closeError && (
          <ErrorText>
            {t("openTerminals.closeFailed")} {t(closeError.key)} {closeError.detail}
          </ErrorText>
        )}
      </div>
    </div>
  );
}

function OpenTerminalsLoadError() {
  const { t } = useTranslation();

  return <ErrorText>{t("openTerminals.loadFailed")}</ErrorText>;
}

/** The container's name, linked to its log while its environment is known. */
function ContainerName({ env, name }: { env: string | undefined; name: string }) {
  return env === undefined ? (
    <span className="font-mono break-all">{name}</span>
  ) : (
    <Link {...containerLogsLink(env, name)} className="font-mono break-all hover:underline">
      {name}
    </Link>
  );
}

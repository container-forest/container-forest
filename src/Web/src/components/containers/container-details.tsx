import { useQuery } from "@tanstack/react-query";
import type { ReactNode } from "react";
import { useTranslation } from "react-i18next";
import { containerDetailsQuery } from "@/api/queries";
import { ErrorText } from "@/components/form-messages";
import { Loader2Icon } from "@/components/icons";
import { type PillTone, StatePill } from "@/components/layout/state-pill";
import { Card, CardContent, CardDescription, CardHeader, CardTitle } from "@/components/ui/card";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { type ContainerDetails, describeDetailsError, shellJoin, splitLabels } from "@/features/containers/model";
import { formatAgo, formatDateTime } from "@/lib/format";

const healthTone: Record<string, PillTone> = { healthy: "ok", unhealthy: "bad", starting: "warn" };

/** The Details tab: what docker inspect says, in cards. Environment variables by name only. */
export function ContainerDetailsView({ environmentId, container, version }: { environmentId: string; container: string; version: string }) {
  const { t } = useTranslation();
  const details = useQuery({
    ...containerDetailsQuery(environmentId, container),
    queryKey: [...containerDetailsQuery(environmentId, container).queryKey, version],
  });

  if (details.isPending) {
    return (
      <p className="text-muted-foreground flex items-center gap-2 text-sm">
        <Loader2Icon className="animate-spin" />
        {t("containerDetails.loading")}
      </p>
    );
  }

  if (details.isError) {
    const { key, detail } = describeDetailsError(details.error);
    return <ErrorText>{t(key, { detail })}</ErrorText>;
  }

  const d = details.data;
  return (
    <div className="grid grid-cols-1 items-start gap-4 lg:grid-cols-2">
      <RunsCard details={d} />
      <div className="grid gap-4">
        <LifecycleCard details={d} />
        {d.health && <HealthCard health={d.health} />}
      </div>
      <PortsCard details={d} />
      <MountsCard details={d} />
      <NetworksCard details={d} />
      <EnvCard details={d} />
      <LabelsCard details={d} />
    </div>
  );
}

function Facts({ children }: { children: ReactNode }) {
  return <dl className="grid grid-cols-[auto_minmax(0,1fr)] items-baseline gap-x-6 gap-y-2.5 text-[13px] [&>dd]:min-w-0 [&>dd]:break-words">{children}</dl>;
}

function Fact({ label, children, mono }: { label: string; children: ReactNode; mono?: boolean }) {
  return (
    <>
      <dt className="text-muted-foreground">{label}</dt>
      <dd className={mono ? "font-mono text-xs" : "font-semibold"}>{children}</dd>
    </>
  );
}

function Default() {
  const { t } = useTranslation();
  return <span className="text-muted-foreground font-sans text-[13px] font-normal">{t("containerDetails.defaultValue")}</span>;
}

function RunsCard({ details: d }: { details: ContainerDetails }) {
  const { t } = useTranslation();
  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("containerDetails.runs")}</CardTitle>
      </CardHeader>
      <CardContent>
        <Facts>
          <Fact label={t("containerDetails.image")} mono>
            {d.image}
          </Fact>
          <Fact label={t("containerDetails.imageId")} mono>
            <span title={d.imageId}>{d.imageId.replace(/^sha256:/u, "").slice(0, 12)}</span>
          </Fact>
          <Fact label={t("containerDetails.command")} mono>
            {d.command.length > 0 ? shellJoin(d.command) : <Default />}
          </Fact>
          <Fact label={t("containerDetails.entrypoint")} mono>
            {d.entrypoint.length > 0 ? shellJoin(d.entrypoint) : <Default />}
          </Fact>
          <Fact label={t("containerDetails.workingDir")} mono>
            {d.workingDir ?? <Default />}
          </Fact>
          <Fact label={t("containerDetails.user")} mono>
            {d.user ?? <Default />}
          </Fact>
          {d.hostname && (
            <Fact label={t("containerDetails.hostname")} mono>
              {d.hostname}
            </Fact>
          )}
        </Facts>
      </CardContent>
    </Card>
  );
}

function LifecycleCard({ details: d }: { details: ContainerDetails }) {
  const { t, i18n } = useTranslation();
  const now = new Date();
  const policy = d.restartPolicy as "no" | "always" | "unless-stopped" | "on-failure";
  const known = ["no", "always", "unless-stopped", "on-failure"].includes(policy);
  const stopped = d.finishedAt !== null && (d.startedAt === null || d.finishedAt > d.startedAt);
  const when = (value: string) => (
    <time dateTime={value} title={formatDateTime(value, i18n.resolvedLanguage)}>
      {formatAgo(value, now, i18n.resolvedLanguage)}
    </time>
  );

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("containerDetails.lifecycle")}</CardTitle>
      </CardHeader>
      <CardContent>
        <Facts>
          <Fact label={t("containerDetails.restartPolicy")}>
            {known ? t(`containerDetails.restartPolicies.${policy}`) : d.restartPolicy}
            {policy === "on-failure" && Number(d.restartMaxRetries) > 0 && `, ${t("containerDetails.maxRetries", { count: d.restartMaxRetries })}`}
          </Fact>
          <Fact label={t("containerDetails.restarts")}>{d.restartCount}</Fact>
          {d.startedAt && <Fact label={t("containerDetails.startedAt")}>{when(d.startedAt)}</Fact>}
          {stopped && d.finishedAt && (
            <>
              <Fact label={t("containerDetails.finishedAt")}>{when(d.finishedAt)}</Fact>
              <Fact label={t("containerDetails.exitCode")}>
                <span className={d.exitCode === 0 ? undefined : "text-bad"}>{d.exitCode}</span>
              </Fact>
            </>
          )}
        </Facts>
      </CardContent>
    </Card>
  );
}

function HealthCard({ health }: { health: NonNullable<ContainerDetails["health"]> }) {
  const { t, i18n } = useTranslation();
  const status = health.status as "starting" | "healthy" | "unhealthy";
  const test = health.test[0] === "CMD-SHELL" ? health.test.slice(1).join(" ") : shellJoin(health.test.slice(health.test[0] === "CMD" ? 1 : 0));

  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center gap-2">
          {t("containerDetails.health")}
          {health.status && (
            <StatePill tone={healthTone[health.status] ?? "idle"} dot>
              {status in healthTone ? t(`containerDetails.healthStatus.${status}`) : health.status}
            </StatePill>
          )}
        </CardTitle>
      </CardHeader>
      <CardContent className="grid gap-3">
        <Facts>
          <Fact label={t("containerDetails.check")} mono>
            {test}
          </Fact>
          {health.lastCheckAt && (
            <Fact label={t("containerDetails.lastCheck")}>
              <time dateTime={health.lastCheckAt} title={formatDateTime(health.lastCheckAt, i18n.resolvedLanguage)}>
                {formatAgo(health.lastCheckAt, new Date(), i18n.resolvedLanguage)}
              </time>
              {health.lastExitCode !== null && (
                <span className={health.lastExitCode === 0 ? "text-muted-foreground font-normal" : "text-bad"}>
                  {" · "}
                  {t("containerDetails.lastExit", { code: health.lastExitCode })}
                </span>
              )}
            </Fact>
          )}
          {Number(health.failingStreak) > 0 && <Fact label={t("containerDetails.failingStreak")}>{health.failingStreak}</Fact>}
        </Facts>
        {health.lastOutput && (
          <pre className="bg-muted max-h-48 overflow-auto rounded-md p-2.5 font-mono text-xs whitespace-pre-wrap" aria-label={t("containerDetails.output")}>
            {health.lastOutput}
          </pre>
        )}
      </CardContent>
    </Card>
  );
}

function ListCard({ title, description, empty, children }: { title: string; description?: string; empty: string | null; children: ReactNode }) {
  return (
    <Card>
      <CardHeader>
        <CardTitle>{title}</CardTitle>
        {description && <CardDescription>{description}</CardDescription>}
      </CardHeader>
      <CardContent>{empty === null ? children : <p className="text-muted-foreground text-sm">{empty}</p>}</CardContent>
    </Card>
  );
}

function PortsCard({ details: d }: { details: ContainerDetails }) {
  const { t } = useTranslation();
  return (
    <ListCard title={t("containerDetails.ports")} empty={d.ports.length === 0 ? t("containerDetails.noPorts") : null}>
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>{t("containerDetails.container")}</TableHead>
            <TableHead>{t("containerDetails.host")}</TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {d.ports.map((p) => (
            <TableRow key={`${p.port}/${p.protocol}/${p.hostIp ?? ""}/${p.hostPort ?? ""}`}>
              <TableCell className="font-mono text-xs">
                {p.port}/{p.protocol}
              </TableCell>
              <TableCell className="font-mono text-xs">
                {p.hostPort ? (
                  `${p.hostIp && p.hostIp !== "0.0.0.0" && p.hostIp !== "::" ? (p.hostIp.includes(":") ? `[${p.hostIp}]` : p.hostIp) : "*"}:${p.hostPort}`
                ) : (
                  <span className="text-muted-foreground font-sans">{t("containerDetails.notPublished")}</span>
                )}
              </TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
    </ListCard>
  );
}

function MountsCard({ details: d }: { details: ContainerDetails }) {
  const { t } = useTranslation();
  return (
    <ListCard title={t("containerDetails.mounts")} empty={d.mounts.length === 0 ? t("containerDetails.noMounts") : null}>
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>{t("containerDetails.source")}</TableHead>
            <TableHead>{t("containerDetails.target")}</TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {d.mounts.map((m) => (
            <TableRow key={m.destination}>
              <TableCell className="max-w-0 min-w-40 whitespace-normal">
                <span className="text-muted-foreground mr-1.5 text-xs">{m.type}</span>
                <span className="font-mono text-xs break-all">{m.source ?? m.name ?? "—"}</span>
              </TableCell>
              <TableCell className="max-w-0 min-w-32 whitespace-normal">
                <span className="font-mono text-xs break-all">{m.destination}</span>
                {m.readOnly && (
                  <StatePill tone="idle" className="ml-1.5">
                    {t("containerDetails.readOnly")}
                  </StatePill>
                )}
              </TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
    </ListCard>
  );
}

function NetworksCard({ details: d }: { details: ContainerDetails }) {
  const { t } = useTranslation();
  return (
    <ListCard title={t("containerDetails.networks")} empty={d.networks.length === 0 ? t("containerDetails.noNetworks") : null}>
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>{t("containerDetails.network")}</TableHead>
            <TableHead>{t("containerDetails.address")}</TableHead>
            <TableHead className="hidden @lg:table-cell">{t("containerDetails.aliases")}</TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {d.networks.map((n) => (
            <TableRow key={n.name}>
              <TableCell className="font-semibold">{n.name}</TableCell>
              <TableCell className="font-mono text-xs">{n.ipAddress ?? "—"}</TableCell>
              <TableCell className="text-muted-foreground hidden max-w-0 min-w-32 font-mono text-xs whitespace-normal @lg:table-cell">
                {n.aliases.join(", ") || "—"}
              </TableCell>
            </TableRow>
          ))}
        </TableBody>
      </Table>
    </ListCard>
  );
}

function EnvCard({ details: d }: { details: ContainerDetails }) {
  const { t } = useTranslation();
  return (
    <ListCard title={t("containerDetails.env")} description={t("containerDetails.envHint")} empty={d.envNames.length === 0 ? t("containerDetails.noEnv") : null}>
      <ul className="flex flex-wrap gap-1.5">
        {d.envNames.map((name) => (
          <li key={name} className="bg-muted rounded-md px-1.5 py-0.5 font-mono text-xs">
            {name}
          </li>
        ))}
      </ul>
    </ListCard>
  );
}

function LabelList({ entries }: { entries: [string, string][] }) {
  return (
    <dl className="grid gap-1.5 text-xs">
      {entries.map(([key, value]) => (
        <div key={key} className="min-w-0">
          <dt className="text-muted-foreground font-mono break-all">{key}</dt>
          <dd className="font-mono break-all">{value || "—"}</dd>
        </div>
      ))}
    </dl>
  );
}

function LabelsCard({ details: d }: { details: ContainerDetails }) {
  const { t } = useTranslation();
  const { own, compose } = splitLabels(d.labels);
  return (
    <ListCard title={t("containerDetails.labels")} empty={own.length + compose.length === 0 ? t("containerDetails.noLabels") : null}>
      <div className="grid gap-3">
        {own.length > 0 && <LabelList entries={own} />}
        {compose.length > 0 && (
          <details>
            <summary className="text-muted-foreground cursor-pointer text-[13px] font-semibold">
              {t("containerDetails.composeLabels", { count: compose.length })}
            </summary>
            <div className="mt-2">
              <LabelList entries={compose} />
            </div>
          </details>
        )}
      </div>
    </ListCard>
  );
}

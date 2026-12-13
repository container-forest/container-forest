import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { Link, createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { containersQuery, stackFileDriftQuery, stackFilesQuery, stackQuery } from "@/api/queries";
import { ErrorText } from "@/components/form-messages";
import { RefreshCwIcon, WarningIcon } from "@/components/icons";
import { StatePill } from "@/components/layout/state-pill";
import { Button } from "@/components/ui/button";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import {
  type StackComposeModel,
  type StackDrift,
  type StackFileTree,
  filesUnder,
  mountTone,
  serviceRuntime,
} from "@/features/compose/model";
import { describeError, shortCommit } from "@/features/stacks/model";

export const Route = createFileRoute("/_authed/env/$env/stacks/$stack/compose/services")({
  component: ComposeServices,
});

/**
 * The deployed compose file's services next to their containers, what each mounts and where it comes from, and
 * whether the files on the host still match the deployed commit (the agent hashes them; no content leaves the host).
 */
function ComposeServices() {
  const { t } = useTranslation();
  const { stackId } = Route.useRouteContext();
  const { data: stack } = useSuspenseQuery(stackQuery(stackId));
  const tree = useQuery(stackFilesQuery(stackId));
  const containers = useQuery(containersQuery(stack.environmentId));

  if (tree.isPending) return <p className="text-muted-foreground text-sm">{t("compose.files.loading")}</p>;
  if (tree.isError) {
    const error = describeError(tree.error);
    return (
      <ErrorText>
        {t("compose.files.loadFailed")}
        {error.detail ? ` ${error.detail}` : ""}
      </ErrorText>
    );
  }

  const compose = tree.data.compose;
  const own = (containers.data ?? []).filter((c) => c.stackName === stack.name);

  return (
    <div className="grid min-w-0 gap-4">
      {tree.data.deployedCommit && <DriftBanner stackId={stackId} />}
      {!compose ? (
        <p className="text-muted-foreground rounded-md border border-dashed p-4 text-sm">{t("compose.services.unreadable")}</p>
      ) : (
        <>
          {compose.merged && <p className="text-muted-foreground text-xs">{t("compose.files.merged")}</p>}
          <ServicesTable compose={compose} containers={own} containersKnown={containers.isSuccess} />
          <MountsTable tree={tree.data} compose={compose} />
          {(compose.networks.length > 0 || compose.volumes.length > 0) && (
            <div className="grid min-w-0 items-start gap-4 lg:grid-cols-2">
              {compose.networks.length > 0 && (
                <Card className="min-w-0">
                  <CardHeader>
                    <CardTitle>{t("compose.services.networks")}</CardTitle>
                  </CardHeader>
                  <CardContent className="flex flex-wrap gap-2">
                    {compose.networks.map((network) => (
                      <span key={network.name} className="inline-flex items-center gap-1.5">
                        <code className="font-mono text-sm wrap-anywhere">{network.name}</code>
                        {network.external && <StatePill tone="idle">{t("compose.services.external")}</StatePill>}
                      </span>
                    ))}
                  </CardContent>
                </Card>
              )}
              {compose.volumes.length > 0 && (
                <Card className="min-w-0">
                  <CardHeader>
                    <CardTitle>{t("compose.services.volumes")}</CardTitle>
                  </CardHeader>
                  <CardContent className="flex flex-wrap gap-2">
                    {compose.volumes.map((volume) => (
                      <code key={volume} className="font-mono text-sm wrap-anywhere">
                        {volume}
                      </code>
                    ))}
                  </CardContent>
                </Card>
              )}
            </div>
          )}
        </>
      )}
    </div>
  );
}

function ServicesTable({
  compose,
  containers,
  containersKnown,
}: {
  compose: StackComposeModel;
  containers: { serviceName: string | null; image: string; state: string; statusText: string }[];
  containersKnown: boolean;
}) {
  const { t } = useTranslation();
  return (
    <div className="bg-card min-w-0 rounded-[14px] border px-2 py-1">
      <Table>
        <TableHeader>
          <TableRow>
            <TableHead>{t("compose.services.service")}</TableHead>
            <TableHead className="hidden @lg:table-cell">{t("compose.services.image")}</TableHead>
            <TableHead className="hidden @2xl:table-cell">{t("compose.services.ports")}</TableHead>
            <TableHead>{t("compose.services.state")}</TableHead>
          </TableRow>
        </TableHeader>
        <TableBody>
          {compose.services.map((service) => {
            const runtime = serviceRuntime(containers, service.name);
            const imageDiffers = runtime.image !== undefined && service.image != null && !service.image.includes("${") && runtime.image !== service.image;
            return (
              <TableRow key={service.name}>
                <TableCell className="align-top">
                  <div className="grid min-w-0 gap-1">
                    <code className="font-mono font-semibold wrap-anywhere">{service.name}</code>
                    <span className="text-muted-foreground font-mono text-xs wrap-anywhere @lg:hidden">{service.image ?? "—"}</span>
                    {service.hosts.length > 0 && (
                      <span className="flex flex-wrap gap-1">
                        {service.hosts.map((host) => (
                          <StatePill key={host.host} tone="primary" className="text-[10.5px]">
                            {host.host}
                          </StatePill>
                        ))}
                      </span>
                    )}
                  </div>
                </TableCell>
                <TableCell className="hidden align-top @lg:table-cell">
                  <code className="font-mono text-xs wrap-anywhere">{service.image ?? "—"}</code>
                  {imageDiffers && (
                    <p className="text-warn mt-1 text-xs wrap-anywhere">{t("compose.services.runsImage", { image: runtime.image })}</p>
                  )}
                </TableCell>
                <TableCell className="hidden align-top @2xl:table-cell">
                  <span className="font-mono text-xs wrap-anywhere">{service.ports.join(", ") || "—"}</span>
                </TableCell>
                <TableCell className="align-top">
                  {!containersKnown ? (
                    <span className="text-muted-foreground text-xs">—</span>
                  ) : runtime.total === 0 ? (
                    <StatePill tone="idle">{t("compose.services.noContainer")}</StatePill>
                  ) : (
                    <StatePill tone={runtime.running === runtime.total ? "ok" : runtime.running === 0 ? "bad" : "warn"} dot>
                      {t("compose.services.running", { running: runtime.running, total: runtime.total })}
                    </StatePill>
                  )}
                  <div className="text-muted-foreground mt-1 flex flex-wrap gap-x-2 text-xs">
                    {service.restart && <span>{t("compose.services.restart", { policy: service.restart })}</span>}
                    {service.hasHealthcheck && <span>{t("compose.services.healthcheck")}</span>}
                  </div>
                </TableCell>
              </TableRow>
            );
          })}
        </TableBody>
      </Table>
    </div>
  );
}

function MountsTable({ tree, compose }: { tree: StackFileTree; compose: StackComposeModel }) {
  const { t } = useTranslation();
  const { env, stack: name } = Route.useParams();
  if (compose.mounts.length === 0) return null;

  return (
    <section aria-label={t("compose.services.mounts")} className="grid min-w-0 gap-2">
      <h2 className="text-sm font-semibold">{t("compose.services.mounts")}</h2>
      <div className="bg-card min-w-0 rounded-[14px] border px-2 py-1">
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>{t("compose.services.source")}</TableHead>
              <TableHead className="hidden @xl:table-cell">{t("compose.services.target")}</TableHead>
              <TableHead>{t("compose.services.kind")}</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {compose.mounts.map((mount, index) => {
              const target = mount.source && (mount.kind === "Repository" || mount.kind === "Secret") ? filesUnder(tree.files, mount.source)[0] : undefined;
              const source = mount.source ?? (mount.type === "tmpfs" ? "tmpfs" : t("compose.services.anonymous"));
              return (
                <TableRow key={`${mount.service}:${index}`}>
                  <TableCell className="align-top">
                    <div className="grid min-w-0 gap-0.5">
                      {target ? (
                        <Link
                          to="/env/$env/stacks/$stack/compose"
                          params={{ env, stack: name }}
                          search={{ path: target.path }}
                          className="text-primary font-mono text-xs font-semibold wrap-anywhere"
                        >
                          {source}
                        </Link>
                      ) : (
                        <code className="font-mono text-xs wrap-anywhere">{source}</code>
                      )}
                      <span className="text-muted-foreground text-xs">
                        {mount.service} · {mount.type}
                        {mount.isDirectory && Number(mount.files) > 0 ? ` · ${t("compose.services.files", { count: Number(mount.files) })}` : ""}
                      </span>
                      <span className="text-muted-foreground font-mono text-xs wrap-anywhere @xl:hidden">→ {mount.target ?? "—"}</span>
                    </div>
                  </TableCell>
                  <TableCell className="hidden align-top @xl:table-cell">
                    <code className="font-mono text-xs wrap-anywhere">{mount.target ?? "—"}</code>
                    {mount.readOnly && mount.target && <StatePill tone="idle" className="ml-2 text-[10.5px]">ro</StatePill>}
                  </TableCell>
                  <TableCell className="align-top">
                    <StatePill tone={mountTone(mount.kind)}>{t(`compose.mountKind.${mount.kind}`)}</StatePill>
                  </TableCell>
                </TableRow>
              );
            })}
          </TableBody>
        </Table>
      </div>
      <p className="text-muted-foreground text-xs">{t("compose.services.mountsHint")}</p>
    </section>
  );
}

/** Asks the agent for the hashes of the deployed files; a mismatch means someone changed them on the host. */
function DriftBanner({ stackId }: { stackId: string }) {
  const { t } = useTranslation();
  const drift = useQuery(stackFileDriftQuery(stackId));

  if (drift.isPending) return <p className="text-muted-foreground text-xs">{t("compose.drift.checking")}</p>;
  if (drift.isError) return <p className="text-muted-foreground text-xs">{t("compose.drift.failed")}</p>;

  const data: StackDrift = drift.data;
  const recheck = (
    <Button variant="ghost" size="sm" disabled={drift.isFetching} onClick={() => void drift.refetch()}>
      <RefreshCwIcon data-icon="inline-start" className={drift.isFetching ? "animate-spin" : undefined} />
      {t("compose.drift.recheck")}
    </Button>
  );

  if (!data.checked) {
    return (
      <div className="text-muted-foreground flex flex-wrap items-center gap-2 text-xs">
        <span>
          {t(`compose.drift.unavailable.${data.unavailable ?? "AgentFailed"}`)}
          {data.detail ? ` ${data.detail}` : ""}
        </span>
        {recheck}
      </div>
    );
  }

  if (data.files.length === 0) {
    return (
      <div className="text-muted-foreground flex flex-wrap items-center gap-2 text-xs">
        <StatePill tone="ok" dot>
          {t("compose.drift.inSync")}
        </StatePill>
        <span>{t("compose.drift.checked", { count: Number(data.filesChecked), commit: shortCommit(data.commit) })}</span>
        {recheck}
      </div>
    );
  }

  return (
    <div className="border-warn/50 bg-warn/[0.07] grid gap-2 rounded-md border p-3 text-sm">
      <div className="flex flex-wrap items-center gap-2">
        <WarningIcon className="text-warn size-4 shrink-0" />
        <span className="min-w-0 flex-1">{t("compose.drift.differs", { count: data.files.length, commit: shortCommit(data.commit) })}</span>
        {recheck}
      </div>
      <ul className="grid gap-1">
        {data.files.map((file) => (
          <li key={file.path} className="flex min-w-0 flex-wrap items-center gap-2">
            <code className="font-mono text-xs wrap-anywhere">{file.path}</code>
            <StatePill tone="warn">{t(`compose.drift.state.${file.state}`)}</StatePill>
          </li>
        ))}
      </ul>
      <p className="text-muted-foreground text-xs">{t("compose.drift.hint")}</p>
    </div>
  );
}

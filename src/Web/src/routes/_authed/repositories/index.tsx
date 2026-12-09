import { useSuspenseQuery } from "@tanstack/react-query";
import { type ErrorComponentProps, createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { hasStatus } from "@/api/client";
import { repositoriesQuery } from "@/api/queries";
import { ErrorText } from "@/components/form-messages";
import { LockIcon, LockOpenIcon, SearchIcon, WebhookIcon } from "@/components/icons";
import { AddRepositoryDialog } from "@/components/stacks/add-repository-dialog";
import { EditRepositoryDialog } from "@/components/stacks/edit-repository-dialog";
import { FilterChips } from "@/components/layout/filter-chips";
import { StatePill } from "@/components/layout/state-pill";
import type { components } from "@/api/schema.gen";
import { Input } from "@/components/ui/input";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";

const repositoryFilters = ["all", "noWebhook", "unused"] as const;
type RepositoryFilter = (typeof repositoryFilters)[number];

const searchSchema = z.object({
  q: z.string().optional().catch(undefined),
  show: z.enum(repositoryFilters).optional().catch(undefined),
});

export const Route = createFileRoute("/_authed/repositories/")({
  validateSearch: searchSchema,
  loader: ({ context }) => context.queryClient.ensureQueryData(repositoriesQuery),
  component: RepositoriesScreen,
  errorComponent: RepositoriesLoadError,
});

type Repository = components["schemas"]["RepositoryResponse"];

function matchesFilter(repository: Repository, filter: RepositoryFilter): boolean {
  switch (filter) {
    case "all":
      return true;
    case "noWebhook":
      return !repository.hasWebhook && !repository.connectionHasWebhook;
    case "unused":
      return repository.stackCount !== null && Number(repository.stackCount) === 0;
  }
}

/**
 * Git repositories stacks are deployed from: all of them for administrators, those their environments may deploy
 * from for editors, who add and change them too (ADR-0006).
 */
function RepositoriesScreen() {
  const { t } = useTranslation();
  const { q = "", show = "all" } = Route.useSearch();
  const navigate = Route.useNavigate();
  const { data: repositories } = useSuspenseQuery(repositoriesQuery);
  const text = q.trim().toLowerCase();
  const narrowed = repositories.filter((r) => text === "" || r.name.toLowerCase().includes(text) || r.url.toLowerCase().includes(text));
  const shown = narrowed.filter((r) => matchesFilter(r, show));
  const setSearch = (patch: { q?: string; show?: RepositoryFilter }) =>
    void navigate({ search: (previous) => ({ ...previous, ...patch }), replace: true });

  return (
    <div className="grid gap-4">
      <div className="flex flex-wrap items-center gap-3">
        <div className="relative w-full sm:w-72">
          <SearchIcon className="text-muted-foreground pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2" />
          <Input
            type="search"
            className="pl-8"
            aria-label={t("repositories.search")}
            placeholder={t("repositories.searchPlaceholder")}
            value={q}
            onChange={(event) => setSearch({ q: event.target.value || undefined })}
          />
        </div>
        <FilterChips
          label={t("repositories.filters.label")}
          chips={repositoryFilters
            .filter((f) => f === "all" || f === show || narrowed.some((r) => matchesFilter(r, f)))
            .map((f) => ({
              key: f,
              label: t(`repositories.filters.${f}`),
              count: narrowed.filter((r) => matchesFilter(r, f)).length,
              tone: f === "noWebhook" ? ("warn" as const) : f === "unused" ? ("idle" as const) : undefined,
            }))}
          value={show}
          onChange={(f) => setSearch({ show: f === "all" ? undefined : (f as RepositoryFilter) })}
        />
        <div className="sm:ml-auto">
          <AddRepositoryDialog />
        </div>
      </div>

      {shown.length === 0 ? (
        <p className="text-muted-foreground">{repositories.length === 0 ? t("repositories.empty") : t("repositories.noMatches")}</p>
      ) : (
        <div className="bg-card rounded-[14px] border px-2 py-1">
          <Table>
            <TableHeader>
              <TableRow>
                <TableHead>{t("repositories.columns.repository")}</TableHead>
                <TableHead className="hidden @lg:table-cell">{t("repositories.columns.connection")}</TableHead>
                <TableHead className="hidden @2xl:table-cell">{t("repositories.columns.webhook")}</TableHead>
                <TableHead className="hidden @4xl:table-cell">{t("repositories.columns.usedBy")}</TableHead>
                <TableHead className="sr-only">{t("repositories.columns.actions")}</TableHead>
              </TableRow>
            </TableHeader>
            <TableBody>
              {shown.map((repository) => (
                <TableRow key={repository.id}>
                  <TableCell className="whitespace-normal">
                    <div className="font-semibold">{repository.name}</div>
                    <div className="text-muted-foreground font-mono text-xs break-all">{repository.url}</div>
                  </TableCell>
                  <TableCell className="hidden text-sm @lg:table-cell">
                    {repository.connectionName ? (
                      <span className="inline-flex items-center gap-1.5" title={t("repositories.access.connectionHint")}>
                        <LockIcon className="text-muted-foreground size-3.5" aria-hidden />
                        {repository.connectionName}
                      </span>
                    ) : (
                      <span className="text-muted-foreground inline-flex items-center gap-1.5">
                        <LockOpenIcon className="size-3.5" aria-hidden />
                        {t("repositories.access.public")}
                      </span>
                    )}
                  </TableCell>
                  <TableCell className="hidden @2xl:table-cell">
                    {repository.hasWebhook ? (
                      <StatePill tone="ok">
                        <WebhookIcon className="size-3.5" aria-hidden />
                        {t("repositories.access.webhook")}
                      </StatePill>
                    ) : repository.connectionHasWebhook ? (
                      <StatePill tone="ok">
                        <WebhookIcon className="size-3.5" aria-hidden />
                        {t("repositories.access.connectionWebhook")}
                      </StatePill>
                    ) : (
                      <StatePill tone="warn">{t("repositories.access.noWebhook")}</StatePill>
                    )}
                  </TableCell>
                  <TableCell className="text-muted-foreground hidden text-xs @4xl:table-cell">
                    {repository.stackCount === null
                      ? "—"
                      : Number(repository.stackCount) === 0
                        ? t("repositories.noStacks")
                        : t("repositories.stackCount", { count: Number(repository.stackCount) })}
                  </TableCell>
                  <TableCell className="text-right">
                    {repository.canManage && <EditRepositoryDialog repository={repository} />}
                  </TableCell>
                </TableRow>
              ))}
            </TableBody>
          </Table>
        </div>
      )}
    </div>
  );
}

function RepositoriesLoadError({ error }: ErrorComponentProps) {
  const { t } = useTranslation();

  return <ErrorText>{hasStatus(error, 403) ? t("repositories.forbidden") : t("repositories.loadFailed")}</ErrorText>;
}

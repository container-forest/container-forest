import { useSuspenseQuery } from "@tanstack/react-query";
import { type ErrorComponentProps, Link, createFileRoute, useNavigate } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { z } from "zod";
import { hasStatus } from "@/api/client";
import { usersQuery } from "@/api/queries";
import type { User } from "@/api/users";
import { ErrorText } from "@/components/form-messages";
import { SearchIcon } from "@/components/icons";
import { DocumentTitle } from "@/components/layout/document-title";
import { FilterChips } from "@/components/layout/filter-chips";
import { useRememberListSearch } from "@/components/navigation/use-remember-list-search";
import { Input } from "@/components/ui/input";
import { Table, TableBody, TableCell, TableHead, TableHeader, TableRow } from "@/components/ui/table";
import { CreateUserDialog } from "@/components/users/create-user-dialog";
import { UserAvatar, UserKindBadge, UserStatusBadge, UserTwoFactorBadge } from "@/components/users/user-badges";
import { formatAgo, formatDate, formatDateTime } from "@/lib/format";
import { rowClass, rowLinkClass } from "@/lib/row-link";
import { cn } from "@/lib/utils";
import { type UserStatusFilter, filterUsers, matchesUserFilter, rolePieces, userStatusFilters } from "@/lib/users";

// Filters live in the URL, so a filtered list can be bookmarked, shared and restored with Back.
const searchSchema = z.object({
  q: z.string().optional().catch(undefined),
  status: z.enum(userStatusFilters).optional().catch(undefined),
});

export const Route = createFileRoute("/_authed/users/")({
  validateSearch: searchSchema,
  loader: ({ context }) => context.queryClient.ensureQueryData(usersQuery),
  component: UsersScreen,
  errorComponent: UsersLoadError,
});

/** Every user with their type and status; administrators only. */
function UsersScreen() {
  const { t, i18n } = useTranslation();
  const search = Route.useSearch();
  useRememberListSearch("users", search);
  const { q = "", status = "all" } = search;
  const navigate = useNavigate({ from: Route.fullPath });
  const { data: users } = useSuspenseQuery(usersQuery);
  const now = new Date();
  const shown = filterUsers(users, q, status, now);
  const narrowed = filterUsers(users, q, "all", now);
  const counts = Object.fromEntries(userStatusFilters.map((f) => [f, narrowed.filter((u) => matchesUserFilter(u, f, now)).length])) as Record<UserStatusFilter, number>;

  // Defaults are left out of the URL; replace keeps typing out of the history.
  const setFilters = (next: { q?: string; status?: UserStatusFilter }) =>
    navigate({
      search: (previous) => {
        const merged = { ...previous, ...next };
        return { q: merged.q || undefined, status: merged.status === "all" ? undefined : merged.status };
      },
      replace: true,
    });

  return (
    <div className="grid gap-4">
      <DocumentTitle parts={[t("layout.nav.users")]} />
      <div className="mb-2 flex flex-wrap items-start justify-between gap-4">
        <div className="grid gap-1">
          <h1 className="font-heading text-[26px] font-bold tracking-tight">{t("users.title")}</h1>
          <p className="text-muted-foreground text-[13px]">{t("users.description")}</p>
        </div>
        <CreateUserDialog />
      </div>

      <div className="flex flex-wrap items-center gap-3">
        <div className="relative w-full sm:w-72">
          <SearchIcon className="text-muted-foreground pointer-events-none absolute top-1/2 left-2.5 size-4 -translate-y-1/2" />
          <kbd className="text-muted-foreground pointer-events-none absolute top-1/2 right-2.5 -translate-y-1/2 rounded border px-1.5 font-mono text-[11px]">
            /
          </kbd>
          <Input
            type="search"
            className="pr-8 pl-8"
            aria-label={t("users.search")}
            placeholder={t("users.search")}
            value={q}
            onChange={(event) => setFilters({ q: event.target.value })}
          />
        </div>
        <FilterChips
          label={t("users.statusFilter")}
          chips={userStatusFilters
            .filter((f) => f === "all" || f === status || counts[f] > 0)
            .map((f) => ({ key: f, label: t(`users.filters.${f}`), count: counts[f], tone: filterTones[f] }))}
          value={status}
          onChange={(f) => setFilters({ status: f as UserStatusFilter })}
        />
      </div>

      <div className="bg-card rounded-[14px] border px-2 py-1">
        <Table>
          <TableHeader>
            <TableRow>
              <TableHead>{t("users.columns.userName")}</TableHead>
              <TableHead>{t("users.columns.kind")}</TableHead>
              <TableHead className="hidden @lg:table-cell">{t("users.columns.twoFactor")}</TableHead>
              <TableHead className="hidden @4xl:table-cell">{t("users.columns.roles")}</TableHead>
              <TableHead>{t("users.columns.status")}</TableHead>
              <TableHead className="hidden @2xl:table-cell">{t("users.columns.lastSignIn")}</TableHead>
              <TableHead className="hidden text-right @lg:table-cell">{t("users.columns.createdAt")}</TableHead>
            </TableRow>
          </TableHeader>
          <TableBody>
            {shown.length === 0 ? (
              <TableRow>
                <TableCell colSpan={7} className="text-muted-foreground py-6 text-center">
                  {t("users.empty")}
                </TableCell>
              </TableRow>
            ) : (
              shown.map((user) => (
                <TableRow key={user.id} className={rowClass}>
                  <TableCell>
                    <span className="flex items-center gap-2.5">
                      <UserAvatar name={user.userName} />
                      <Link to="/users/$userId" params={{ userId: user.id }} className={cn("font-semibold", rowLinkClass)}>
                        {user.userName}
                      </Link>
                    </span>
                  </TableCell>
                  <TableCell>
                    <UserKindBadge user={user} />
                  </TableCell>
                  <TableCell className="hidden @lg:table-cell">
                    <UserTwoFactorBadge user={user} />
                  </TableCell>
                  <TableCell className="hidden max-w-72 whitespace-normal @4xl:table-cell">
                    <UserRoles user={user} />
                  </TableCell>
                  <TableCell>
                    <UserStatusBadge user={user} now={now} />
                  </TableCell>
                  <TableCell className="text-muted-foreground hidden text-[13px] @2xl:table-cell">
                    {user.lastSignInAt ? (
                      <time dateTime={user.lastSignInAt} title={formatDateTime(user.lastSignInAt, i18n.resolvedLanguage)}>
                        {[formatAgo(user.lastSignInAt, now, i18n.resolvedLanguage), user.lastSignInMethod && t(`users.list.method.${user.lastSignInMethod}`)]
                          .filter(Boolean)
                          .join(" · ")}
                      </time>
                    ) : (
                      t("users.list.neverSignedIn")
                    )}
                  </TableCell>
                  <TableCell className="text-muted-foreground hidden text-right text-xs @lg:table-cell">
                    {formatDate(user.createdAt, i18n.resolvedLanguage)}
                  </TableCell>
                </TableRow>
              ))
            )}
          </TableBody>
        </Table>
      </div>
    </div>
  );
}

/** "On everything" for an administrator; otherwise each role in a few words, e.g. "Editor · ananasik", "Viewer · 3 stacks". */
function UserRoles({ user }: { user: User }) {
  const { t } = useTranslation();
  const pieces = rolePieces(user.roles ?? []);
  if (!user.isActive) {
    return <span className="text-muted-foreground text-[13px]">{pieces.length > 0 ? t("users.list.rolesKept", { count: pieces.length }) : "—"}</span>;
  }

  if (user.isAdmin) {
    return <span className="text-[13px]">{t("users.list.everything")}</span>;
  }

  if (pieces.length === 0) {
    return <span className="text-muted-foreground">—</span>;
  }

  return (
    <span className="flex flex-wrap gap-1">
      {pieces.map((piece) => {
        const where = "environment" in piece ? piece.environment : "stack" in piece ? piece.stack : t("users.list.stacks", { count: piece.stacks });
        return (
          <span key={`${piece.role}:${where}`} className="bg-muted rounded-md px-1.5 py-0.5 text-xs whitespace-nowrap">
            <span className="font-semibold">{t(`users.list.roleShort.${piece.role}`)}</span> · {where}
          </span>
        );
      })}
    </span>
  );
}

const filterTones: Record<UserStatusFilter, "warn" | "bad" | "idle" | undefined> = {
  all: undefined,
  admins: undefined,
  noTwoFactor: "warn",
  locked: "bad",
  deactivated: "idle",
};

function UsersLoadError({ error }: ErrorComponentProps) {
  const { t } = useTranslation();

  return <ErrorText>{hasStatus(error, 403) ? t("users.forbidden") : t("users.loadFailed")}</ErrorText>;
}

import { useQuery } from "@tanstack/react-query";
import { Link, useNavigate, useRouterState } from "@tanstack/react-router";
import { type ComponentType, type ReactNode, type SVGProps } from "react";
import { useTranslation } from "react-i18next";
import { useLogoutMutation } from "@/api/auth";
import { aggregatorInfoQuery, environmentsQuery, meQuery } from "@/api/queries";
import { isEditorRole } from "@/api/users";
import {
  HomeIcon,
  TuneIcon,
  BellIcon,
  ChevronDownIcon,
  ChevronsUpDownIcon,
  PanelLeftCloseIcon,
  PanelLeftOpenIcon,
  PinIcon,
  BoxIcon,
  FileSearchIcon,
  SearchIcon,
  FolderGitIcon,
  KeyIcon,
  LayersIcon,
  LogOutIcon,
  ServerIcon,
  PaletteIcon,
  TokenIcon,
  SettingsIcon,
  UserIcon,
  UsersIcon,
} from "@/components/icons";
import { DiscordIcon } from "@/components/discord-icon";
import { LanguageSwitcher } from "@/components/language-switcher";
import { ThemeToggle } from "@/components/theme-toggle";
import { LiveIndicator } from "@/components/live/live-indicator";
import { Button } from "@/components/ui/button";
import { Brand } from "@/components/layout/brand";
import { Logo } from "@/components/layout/logo";
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuItem,
  DropdownMenuLabel,
  DropdownMenuSeparator,
  DropdownMenuShortcut,
  DropdownMenuTrigger,
} from "@/components/ui/dropdown-menu";
import { adminOpenState, pinnedStacksState, sidebarRailState, useStoredState } from "@/features/navigation/sidebar";
import type { Environment } from "@/features/containers/model";
import {
  type EnvironmentSection,
  chooseEnvironment,
  environmentPathOf,
  readRememberedEnvironment,
} from "@/features/navigation/model";
import { containersLink, environmentLink, keysLink, stackLink, stacksLink } from "@/features/navigation/paths";
import { cn } from "@/lib/utils";
import { openJumpDialog } from "@/components/search/jump-dialog";
import { useHomeData } from "@/components/home/use-home-data";
import { attentionOf, hasCrashed, isUnhealthy, stackHealths } from "@/features/home/model";
import { HealthDot } from "@/components/home/home-cards";

/**
 * The environment the sidebar works with and the environment section that is open. A page under `/env/<slug>/`
 * decides (the route there remembers it); elsewhere the one the user worked with last stays selected.
 */
function useCurrentEnvironment() {
  const { data: environments = [] } = useQuery(environmentsQuery);
  const pathname = useRouterState({ select: (state) => state.location.pathname });
  const page = environmentPathOf(pathname);
  const fromPage = environments.find((e) => e.slug === page?.slug)?.id;
  const id = chooseEnvironment(environments, fromPage, readRememberedEnvironment());

  return { environments, environment: environments.find((e) => e.id === id), section: page?.section, pathname };
}

const itemClass =
  "flex items-center gap-2.5 rounded-lg px-2.5 py-[7px] text-sm transition-colors outline-none focus-visible:ring-2 focus-visible:ring-sidebar-ring [&>svg]:size-[18px] [&>svg]:shrink-0";
const activeClass = "bg-sidebar-accent text-sidebar-accent-foreground font-semibold [&>svg]:text-sidebar-primary";
const inactiveClass = "text-sidebar-foreground hover:bg-sidebar-accent/60 hover:text-sidebar-accent-foreground";

/**
 * A sidebar entry. Which one is active is decided here from the path, not by the router's link matching. In the icon
 * rail the label becomes the link's accessible name and tooltip.
 */
function NavItem({
  active,
  icon: Icon,
  label,
  hint,
  alert = false,
  rail = false,
  children,
}: {
  active: boolean;
  icon: ComponentType<SVGProps<SVGSVGElement>>;
  label: string;
  hint?: string;
  /** The hint is a count of problems: shown in red. */
  alert?: boolean;
  rail?: boolean;
  children: (props: {
    className: string;
    "aria-current": "page" | undefined;
    "aria-label"?: string;
    title?: string;
    children: ReactNode;
  }) => ReactNode;
}) {
  return children({
    className: cn(itemClass, active ? activeClass : inactiveClass, rail && "justify-center px-2.5"),
    "aria-current": active ? "page" : undefined,
    ...(rail ? { "aria-label": label, title: label } : {}),
    children: (
      <>
        <Icon aria-hidden />
        {!rail && <span className="truncate">{label}</span>}
        {!rail && hint && (
          <span className={cn("ml-auto truncate text-xs", alert ? "font-semibold text-bad" : "text-muted-foreground")}>
            {hint}
          </span>
        )}
      </>
    ),
  });
}

function NavGroup({ label, extra, children }: { label: string; extra?: ReactNode; children: ReactNode }) {
  return (
    <div className="grid gap-0.5">
      <p className="text-muted-foreground flex items-center justify-between px-2.5 pb-0.5 text-xs font-bold">
        {label}
        {extra}
      </p>
      <nav className="grid gap-0.5" aria-label={label}>
        {children}
      </nav>
    </div>
  );
}

/** Opens another environment in the same section, so on the containers of one it opens the containers of the other. */
function useOpenEnvironment(environments: Environment[], section: EnvironmentSection | undefined, onNavigate: () => void) {
  const navigate = useNavigate();

  return (id: string) => {
    const env = environments.find((e) => e.id === id)?.slug;
    if (env === undefined) {
      return;
    }

    onNavigate();
    switch (section) {
      case "containers":
        return navigate(containersLink(env));
      case "keys":
        return navigate(keysLink(env));
      case "settings":
        return navigate(environmentLink(env));
      default:
        return navigate(stacksLink(env));
    }
  };
}

/**
 * The environment the sidebar's environment items work on, as a card (name, host, whether its agent is online) that
 * opens a menu of the others. Switching keeps the open section, so on the containers of one environment it opens the
 * containers of the other.
 */
function EnvironmentSwitcher({
  environments,
  environment,
  section,
  onNavigate,
}: {
  environments: Environment[];
  environment: Environment | undefined;
  section: EnvironmentSection | undefined;
  onNavigate: () => void;
}) {
  const { t } = useTranslation();
  const open = useOpenEnvironment(environments, section, onNavigate);
  const status = (e: Environment) =>
    [e.agentHostname, t(e.isOnline ? "layout.nav.agentOnline" : e.isEnrolled ? "layout.nav.agentOffline" : "layout.nav.agentNotEnrolled")]
      .filter(Boolean)
      .join(" · ");

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <button
          type="button"
          aria-label={t("layout.nav.environment")}
          className="bg-card hover:bg-sidebar-accent/60 focus-visible:ring-sidebar-ring flex w-full items-center gap-2.5 rounded-[10px] border px-2.5 py-2 text-left outline-none focus-visible:ring-2"
        >
          <span aria-hidden className={cn("size-2 shrink-0 rounded-full", environment?.isOnline ? "bg-ok" : "bg-muted-foreground/50")} />
          <span className="grid min-w-0 flex-1 leading-tight">
            <span className="truncate text-sm font-bold">{environment?.name ?? t("layout.nav.chooseEnvironment")}</span>
            {environment && <span className="text-muted-foreground truncate text-xs">{status(environment)}</span>}
          </span>
          <ChevronsUpDownIcon aria-hidden className="text-muted-foreground size-4 shrink-0" />
        </button>
      </DropdownMenuTrigger>
      <DropdownMenuContent align="start" className="w-(--radix-dropdown-menu-trigger-width) min-w-56">
        <DropdownMenuLabel className="text-muted-foreground text-xs">{t("layout.nav.environment")}</DropdownMenuLabel>
        {environments.map((e) => (
          <DropdownMenuItem key={e.id} onSelect={() => e.id !== environment?.id && void open(e.id)} aria-current={e.id === environment?.id ? "true" : undefined}>
            <span aria-hidden className={cn("size-2 shrink-0 rounded-full", e.isOnline ? "bg-ok" : "bg-muted-foreground/50")} />
            <span className="grid min-w-0 flex-1 leading-tight">
              <span className={cn("truncate", e.id === environment?.id && "font-semibold")}>{e.name}</span>
              <span className="text-muted-foreground truncate text-xs">{status(e)}</span>
            </span>
          </DropdownMenuItem>
        ))}
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

/**
 * Everything the user can open, grouped by what it is about: the chosen environment, pinned stacks, the whole
 * installation (administration, which folds away) and, behind the menu on the user's name, their own settings. The
 * same content fills the fixed sidebar on wide screens and the menu sheet on phones; `onNavigate` lets the sheet close
 * after a choice. As an icon rail (`rail`, Ctrl B) it keeps only icons.
 */
export function SidebarContent({ onNavigate = () => {}, rail = false }: { onNavigate?: () => void; rail?: boolean }) {
  const { t } = useTranslation();
  const { data: me } = useQuery(meQuery);
  const { environments, environment, section, pathname } = useCurrentEnvironment();
  const [adminOpen, setAdminOpen] = useStoredState(adminOpenState);

  const isAdmin = me?.isAdmin ?? false;
  // Repositories are for administrators and editors; hiding the link is a convenience, the aggregator decides.
  const canSeeRepositories = isAdmin || environments.some((e) => isEditorRole(e.role));
  const at = (...prefixes: string[]) => prefixes.some((p) => pathname === p || pathname.startsWith(`${p}/`));
  const adminItems = [
    isAdmin && { key: "environments" as const, active: pathname === "/environments" || pathname === "/environments/", icon: ServerIcon, to: "/environments" as const },
    canSeeRepositories && { key: "repositories" as const, active: at("/repositories"), icon: FolderGitIcon, to: "/repositories" as const },
    isAdmin && { key: "users" as const, active: at("/users"), icon: UsersIcon, to: "/users" as const },
    isAdmin && { key: "notifications" as const, active: at("/notifications"), icon: BellIcon, to: "/notifications" as const },
    isAdmin && { key: "audit" as const, active: at("/audit"), icon: FileSearchIcon, to: "/audit" as const },
    isAdmin && { key: "systemSettings" as const, active: at("/admin/settings"), icon: TuneIcon, to: "/admin/settings" as const },
  ].filter((item) => item !== false);
  // Counts from what is loaded: the home page asks the agents, other pages leave their containers in the cache.
  const home = useHomeData({ fetchAgents: false });
  const { data: info } = useQuery(aggregatorInfoQuery);
  const attention = attentionOf(home.data, home.latest, info?.version).length;
  const current = home.data.find((d) => d.environment.id === environment?.id);
  const containerProblems = current?.containers?.filter((c) => hasCrashed(c) || isUnhealthy(c)).length ?? 0;
  // The open page is an administration page: its group shows however it was left.
  const showAdmin = rail || adminOpen || adminItems.some((item) => item.active);

  return (
    // In development the Query devtools button sits in the bottom-left corner; the user menu stays above it.
    <div className={cn("flex h-full flex-col gap-3.5 overflow-x-hidden overflow-y-auto px-3 py-4", rail && "items-center px-2", import.meta.env.DEV && "pb-16")}>
      <div className={cn("flex items-center justify-between gap-2 px-2 pt-1", rail && "px-0")}>
        <Link to="/" onClick={onNavigate} className="text-base" aria-label={rail ? t("layout.nav.home") : undefined}>
          {rail ? <Logo className="size-7" /> : <Brand />}
        </Link>
        {!rail && <LiveIndicator />}
      </div>

      <nav className={cn("grid gap-0.5", rail && "justify-items-center")} aria-label={t("layout.nav.home")}>
        <NavItem
          rail={rail}
          active={pathname === "/"}
          icon={HomeIcon}
          label={t("layout.nav.home")}
          hint={attention > 0 ? String(attention) : undefined}
          alert
        >
          {(props) => <Link to="/" onClick={onNavigate} {...props} />}
        </NavItem>
      </nav>

      {environments.length === 0
        ? !rail && <p className="text-muted-foreground px-3 text-sm">{t("layout.nav.noEnvironments")}</p>
        : rail
          ? <RailEnvironmentSwitcher environments={environments} environment={environment} section={section} />
          : <EnvironmentSwitcher environments={environments} environment={environment} section={section} onNavigate={onNavigate} />}

      <button
        type="button"
        onClick={() => {
          onNavigate();
          openJumpDialog();
        }}
        aria-label={rail ? t("jump.button") : undefined}
        title={rail ? `${t("jump.button")} (Ctrl K)` : undefined}
        className={cn(
          "text-muted-foreground hover:text-foreground hover:bg-sidebar-accent focus-visible:ring-ring/50 flex shrink-0 items-center gap-2 rounded-[10px] border text-sm outline-none focus-visible:ring-3",
          rail ? "size-10 justify-center" : "h-9 px-2.5",
        )}
      >
        <SearchIcon className="size-4 shrink-0" />
        {!rail && (
          <>
            <span className="flex-1 text-left">{t("jump.button")}</span>
            <kbd className="rounded border px-1.5 font-mono text-[11px]">Ctrl K</kbd>
          </>
        )}
      </button>

      {environment && (
        <nav className={cn("grid gap-0.5", rail && "justify-items-center")} aria-label={t("layout.nav.environment")}>
          <NavItem
            rail={rail}
            active={section === "stacks"}
            icon={LayersIcon}
            label={t("layout.nav.stacks")}
            hint={current?.stacks ? String(current.stacks.length) : undefined}
          >
            {(props) => <Link {...stacksLink(environment.slug)} onClick={onNavigate} {...props} />}
          </NavItem>
          <NavItem
            rail={rail}
            active={section === "containers"}
            icon={BoxIcon}
            label={t("layout.nav.containers")}
            hint={containerProblems > 0 ? t("layout.nav.containerProblems", { count: containerProblems }) : undefined}
            alert
          >
            {(props) => <Link {...containersLink(environment.slug)} onClick={onNavigate} {...props} />}
          </NavItem>
          <NavItem rail={rail} active={section === "keys"} icon={KeyIcon} label={t("layout.nav.keys")}>
            {(props) => <Link {...keysLink(environment.slug)} onClick={onNavigate} {...props} />}
          </NavItem>
          <NavItem rail={rail} active={section === "settings"} icon={SettingsIcon} label={t("layout.nav.settings")}>
            {(props) => <Link {...environmentLink(environment.slug)} onClick={onNavigate} {...props} />}
          </NavItem>
        </nav>
      )}

      {!rail && <PinnedStacks environments={environments} pathname={pathname} home={home} onNavigate={onNavigate} />}

      {adminItems.length > 0 && (
        <div className={cn("grid gap-1", rail && "justify-items-center")}>
          {rail ? (
            <div className="bg-sidebar-border mx-auto h-px w-6" aria-hidden />
          ) : (
            <button
              type="button"
              className="text-muted-foreground hover:text-foreground flex items-center justify-between rounded-md px-2.5 pb-0.5 text-xs font-bold"
              aria-expanded={showAdmin}
              onClick={() => setAdminOpen(!showAdmin)}
            >
              {t("layout.nav.administration")}
              <ChevronDownIcon className={cn("size-4 transition-transform", !showAdmin && "-rotate-90")} aria-hidden />
            </button>
          )}
          {showAdmin && (
            <nav className="grid gap-0.5" aria-label={t("layout.nav.administration")}>
              {adminItems.map((item) => (
                <NavItem
                  key={item.key}
                  rail={rail}
                  active={item.active}
                  icon={item.icon}
                  label={t(`layout.nav.${item.key}`)}
                  hint={item.key === "environments" ? String(environments.length) : undefined}
                >
                  {(props) => <Link to={item.to} onClick={onNavigate} {...props} />}
                </NavItem>
              ))}
            </nav>
          )}
        </div>
      )}

      <div className={cn("border-sidebar-border mt-auto grid gap-2 border-t pt-3", rail && "justify-items-center")}>
        <UserMenu rail={rail} pathname={pathname} onNavigate={onNavigate} />
      </div>
    </div>
  );
}

/**
 * Stacks the user pinned from their pages, in any environment, each with its health dot; one in an environment they
 * can't see is left out.
 */
function PinnedStacks({
  environments,
  pathname,
  home,
  onNavigate,
}: {
  environments: Environment[];
  pathname: string;
  home: ReturnType<typeof useHomeData>;
  onNavigate: () => void;
}) {
  const { t } = useTranslation();
  const [pinned] = useStoredState(pinnedStacksState);
  const shown = pinned.flatMap((p) => {
    const environment = environments.find((e) => e.id === p.environmentId);
    return environment === undefined ? [] : [{ ...p, environment }];
  });
  if (shown.length === 0) {
    return null;
  }

  // The environment's name only when the pins span several.
  const several = new Set(shown.map((p) => p.environmentId)).size > 1;
  return (
    <NavGroup label={t("layout.nav.pinned")} extra={<PinIcon aria-hidden className="size-3.5" />}>
      {shown.map((p) => {
        const link = stackLink(p.environment.slug, p.name);
        const path = `/env/${p.environment.slug}/stacks/${p.name}`;
        const d = home.data.find((e) => e.environment.id === p.environmentId);
        const entry = d && stackHealths(d, home.latest)?.find((s) => s.stack.name === p.name);
        const active = pathname === path || pathname.startsWith(`${path}/`);
        const hint = entry?.stack.heldCommit ? t("stack.status.held").toLowerCase() : several ? p.environment.name : undefined;
        return (
          <Link
            key={`${p.environmentId}/${p.name}`}
            {...link}
            onClick={onNavigate}
            aria-current={active ? "page" : undefined}
            className={cn(itemClass, active ? activeClass : inactiveClass)}
          >
            <HealthDot health={entry?.health ?? "idle"} />
            <span className="truncate">{p.name}</span>
            {hint && <span className="text-muted-foreground ml-auto truncate text-xs">{hint}</span>}
          </Link>
        );
      })}
    </NavGroup>
  );
}

/** The icon rail's environment picker: the current environment's initials, a menu of the others. */
function RailEnvironmentSwitcher({
  environments,
  environment,
  section,
}: {
  environments: Environment[];
  environment: Environment | undefined;
  section: EnvironmentSection | undefined;
}) {
  const { t } = useTranslation();
  const open = useOpenEnvironment(environments, section, () => {});

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <Button variant="outline" size="icon" className="bg-card relative font-bold" aria-label={t("layout.nav.environment")} title={environment?.name}>
          {(environment?.name ?? "?").slice(0, 2)}
          <span
            aria-hidden
            className={cn("ring-sidebar absolute -top-0.5 -right-0.5 size-2.5 rounded-full ring-2", environment?.isOnline ? "bg-ok" : "bg-muted-foreground")}
          />
        </Button>
      </DropdownMenuTrigger>
      <DropdownMenuContent side="right" align="start">
        {environments.map((e) => (
          <DropdownMenuItem key={e.id} onSelect={() => void open(e.id)}>
            <span aria-hidden className={cn("size-2 shrink-0 rounded-full", e.isOnline ? "bg-ok" : "bg-muted-foreground/50")} />
            {e.name}
          </DropdownMenuItem>
        ))}
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

/**
 * The user's own settings, the language and theme, folding the sidebar and signing out, in a menu on their name at the
 * bottom of the sidebar.
 */
function UserMenu({ rail, pathname, onNavigate }: { rail: boolean; pathname: string; onNavigate: () => void }) {
  const { t } = useTranslation();
  const navigate = useNavigate();
  const { data: me } = useQuery(meQuery);
  const logout = useLogoutMutation();
  const [, setRail] = useStoredState(sidebarRailState);
  const name = me?.userName ?? t("layout.nav.account");
  const mine = pathname === "/me" || pathname.startsWith("/me/");
  const go = (to: "/me" | "/me/discord" | "/me/tokens" | "/me/appearance") => {
    onNavigate();
    void navigate({ to });
  };

  return (
    <DropdownMenu>
      <DropdownMenuTrigger asChild>
        <button
          type="button"
          className={cn(
            "hover:bg-sidebar-accent/60 focus-visible:ring-sidebar-ring flex w-full items-center gap-3 rounded-lg p-2 text-left outline-none focus-visible:ring-2",
            mine && "bg-sidebar-accent",
            rail && "w-auto p-1",
          )}
          aria-label={rail ? t("layout.nav.userMenu", { name }) : undefined}
          title={rail ? name : undefined}
        >
          <span aria-hidden className="bg-primary text-primary-foreground grid size-8 shrink-0 place-items-center rounded-full text-sm font-semibold uppercase">
            {name.slice(0, 1)}
          </span>
          {!rail && (
            <span className="grid min-w-0 flex-1">
              <span className="truncate text-sm font-semibold">{name}</span>
              <span className="text-muted-foreground truncate text-xs">{me?.isAdmin ? t("layout.nav.administrator") : t("layout.nav.mine")}</span>
            </span>
          )}
          {!rail && <ChevronsUpDownIcon className="text-muted-foreground size-4 shrink-0" aria-hidden />}
        </button>
      </DropdownMenuTrigger>
      <DropdownMenuContent side={rail ? "right" : "top"} align={rail ? "end" : "start"} className="w-60">
        <DropdownMenuLabel className="grid">
          <span className="truncate">{name}</span>
          <span className="text-muted-foreground text-xs font-normal">{me?.isAdmin ? t("layout.nav.administrator") : t("layout.nav.mine")}</span>
        </DropdownMenuLabel>
        <DropdownMenuSeparator />
        <DropdownMenuItem onSelect={() => go("/me")}>
          <UserIcon />
          {t("layout.nav.account")}
        </DropdownMenuItem>
        <DropdownMenuItem onSelect={() => go("/me/discord")}>
          <DiscordIcon />
          {t("layout.nav.discord")}
        </DropdownMenuItem>
        <DropdownMenuItem onSelect={() => go("/me/tokens")}>
          <TokenIcon />
          {t("layout.nav.tokens")}
        </DropdownMenuItem>
        <DropdownMenuItem onSelect={() => go("/me/appearance")}>
          <PaletteIcon />
          {t("layout.nav.appearance")}
        </DropdownMenuItem>
        <div className="flex items-center gap-1 px-1 py-1">
          <LanguageSwitcher />
          <ThemeToggle />
        </div>
        <DropdownMenuSeparator />
        <DropdownMenuItem className="hidden md:flex" onSelect={() => setRail(!rail)}>
          {rail ? <PanelLeftOpenIcon /> : <PanelLeftCloseIcon />}
          {rail ? t("layout.nav.expand") : t("layout.nav.collapse")}
          <DropdownMenuShortcut>Ctrl B</DropdownMenuShortcut>
        </DropdownMenuItem>
        <DropdownMenuItem
          disabled={logout.isPending}
          onSelect={() =>
            logout.mutate(undefined, {
              onSuccess: () => {
                onNavigate();
                void navigate({ to: "/login" });
              },
            })
          }
        >
          <LogOutIcon />
          {t("layout.signOut")}
        </DropdownMenuItem>
      </DropdownMenuContent>
    </DropdownMenu>
  );
}

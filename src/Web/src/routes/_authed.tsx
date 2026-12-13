import { useQuery } from "@tanstack/react-query";
import { Link, Outlet, createFileRoute, redirect, useParams } from "@tanstack/react-router";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { isUnauthorized } from "@/api/client";
import { environmentsQuery, meQuery } from "@/api/queries";
import { MenuIcon } from "@/components/icons";
import { SidebarContent } from "@/components/layout/app-sidebar";
import { HubProvider } from "@/components/live/hub-provider";
import { JumpDialog } from "@/components/search/jump-dialog";
import { LiveIndicator } from "@/components/live/live-indicator";
import { Button } from "@/components/ui/button";
import { Sheet, SheetContent, SheetDescription, SheetTitle, SheetTrigger } from "@/components/ui/sheet";
import { Brand } from "@/components/layout/brand";
import { ConnectionError } from "@/components/layout/connection-error";
import { sidebarRailState, useStoredState } from "@/features/navigation/sidebar";
import { environmentLink } from "@/features/navigation/paths";
import { cn } from "@/lib/utils";

/**
 * Every page that needs a signed-in user lives under this pathless layout. A 401 from /api/me sends the
 * user to /login, which brings them back here afterwards.
 */
export const Route = createFileRoute("/_authed")({
  beforeLoad: async ({ context, location }) => {
    let me;
    try {
      me = await context.queryClient.ensureQueryData(meQuery);
    } catch (error) {
      if (isUnauthorized(error)) {
        throw redirect({ to: "/login", search: { redirect: location.href } });
      }

      throw error;
    }

    // An administrator who must set up two-factor first (ADR-0019): the aggregator refuses everything else anyway.
    if (me.twoFactorSetupRequired && location.pathname !== "/me/security") {
      throw redirect({ to: "/me/security" });
    }

    return { me };
  },
  component: AuthedLayout,
  // Without /api/me nothing below can show; a lost connection gets its own screen, not a blank one.
  errorComponent: ConnectionError,
});

function AuthedLayout() {
  const { t } = useTranslation();
  const [menuOpen, setMenuOpen] = useState(false);
  const [rail, setRail] = useStoredState(sidebarRailState);

  // Ctrl B (⌘ B) folds the sidebar into an icon rail and back, as in editors; not while typing.
  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      const target = event.target as HTMLElement | null;
      const typing = target?.isContentEditable || ["INPUT", "TEXTAREA", "SELECT"].includes(target?.tagName ?? "");
      if ((event.ctrlKey || event.metaKey) && !event.altKey && !event.shiftKey && event.key.toLowerCase() === "b" && !typing) {
        event.preventDefault();
        setRail(!sidebarRailState.get());
      }
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, [setRail]);

  return (
    <HubProvider>
      <div className={cn("min-h-svh", rail ? "md:pl-16" : "md:pl-64")}>
        {/* Wide screens: the sidebar stays in place while the page scrolls. Fixed to the viewport rather than sticky with
            a 100svh height: wherever that height differs from the visible one (zoom rounding, scrollbars, mobile toolbars),
            the end of the page pushed a sticky sidebar up by the difference. */}
        <aside className={cn("bg-sidebar fixed inset-y-0 left-0 z-30 hidden border-r md:block", rail ? "w-16" : "w-64")}>
          <SidebarContent rail={rail} />
        </aside>

        <div className="min-w-0">
          {/* Phones and narrow windows: a bar with the menu, which opens the same sidebar as a sheet. */}
          <header className="bg-background/95 sticky top-0 z-40 flex items-center gap-2 border-b px-2 py-2 backdrop-blur md:hidden">
            <Sheet open={menuOpen} onOpenChange={setMenuOpen}>
              <SheetTrigger asChild>
                <Button variant="ghost" size="icon" aria-label={t("layout.nav.menu")}>
                  <MenuIcon className="size-6" />
                </Button>
              </SheetTrigger>
              <SheetContent side="left" className="bg-sidebar w-72 gap-0 p-0" showCloseButton={false}>
                <SheetTitle className="sr-only">{t("layout.nav.menu")}</SheetTitle>
                <SheetDescription className="sr-only">{t("layout.nav.menuDescription")}</SheetDescription>
                <SidebarContent onNavigate={() => setMenuOpen(false)} />
              </SheetContent>
            </Sheet>
            <Link to="/" className="text-base">
              <Brand />
            </Link>
            <span className="ml-auto flex items-center gap-2 pr-2">
              <EnvironmentChip />
              <LiveIndicator />
            </span>
          </header>

          <main className="mx-auto w-full max-w-6xl p-4 sm:p-6 lg:p-8">
            <Outlet />
          </main>
          <JumpDialog />
        </div>
      </div>
    </HubProvider>
  );
}

/** The phone bar's reminder of which environment the page is in, linked to its overview; nothing outside one. */
function EnvironmentChip() {
  const env = useParams({ strict: false }).env;
  const environment = useQuery({ ...environmentsQuery, enabled: env !== undefined }).data?.find((e) => e.slug === env);
  if (env === undefined) {
    return null;
  }

  return (
    <Link {...environmentLink(env)} className="hover:bg-muted inline-flex items-center gap-1.5 rounded-full border px-2.5 py-0.5 text-xs font-semibold">
      <span aria-hidden className={cn("size-1.5 rounded-full", environment?.isOnline ? "bg-ok" : "bg-muted-foreground")} />
      {environment?.name ?? env}
    </Link>
  );
}

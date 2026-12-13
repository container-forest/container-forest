import { createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { InstallCard } from "@/components/pwa/install-card";
import { BackdropCard, PaletteCard } from "@/components/seasons/season-card";

export const Route = createFileRoute("/_authed/me/appearance")({
  component: AppearanceScreen,
});

/** How the panel looks in this browser: the colour theme and the seasonal backdrop. Nothing here goes to the server. */
function AppearanceScreen() {
  const { t } = useTranslation();

  return (
    <>
      <p className="text-muted-foreground text-sm">{t("appearance.description")}</p>
      <InstallCard />
      <BackdropCard />
      {/* Last: the theme mushrooms' meadow closes the page. */}
      <PaletteCard />
    </>
  );
}

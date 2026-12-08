import { useQuery } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { useTranslation } from "react-i18next";
import { meQuery } from "@/api/queries";
import { HomeSearch } from "@/components/home/home-search";
import { useHomeData } from "@/components/home/use-home-data";
import { Dialog, DialogContent, DialogDescription, DialogTitle } from "@/components/ui/dialog";

// The sidebar's "Jump to" button opens the dialog through this, without a context around the whole layout.
const jumpEvents = new EventTarget();

export function openJumpDialog(): void {
  jumpEvents.dispatchEvent(new Event("open"));
}

/** Ctrl K (⌘ K) anywhere: the Home search as a dialog. Its data loads only while it is open. */
export function JumpDialog() {
  const { t } = useTranslation();
  const [open, setOpen] = useState(false);

  useEffect(() => {
    const onKey = (event: KeyboardEvent) => {
      if ((event.ctrlKey || event.metaKey) && !event.altKey && !event.shiftKey && event.key.toLowerCase() === "k") {
        event.preventDefault();
        setOpen((o) => !o);
      }
    };
    const onOpen = () => setOpen(true);
    window.addEventListener("keydown", onKey);
    jumpEvents.addEventListener("open", onOpen);
    return () => {
      window.removeEventListener("keydown", onKey);
      jumpEvents.removeEventListener("open", onOpen);
    };
  }, []);

  return (
    <Dialog open={open} onOpenChange={setOpen}>
      <DialogContent className="top-[15vh] translate-y-0 gap-0 overflow-hidden p-0 sm:max-w-2xl" showCloseButton={false}>
        <DialogTitle className="sr-only">{t("jump.title")}</DialogTitle>
        <DialogDescription className="sr-only">{t("jump.description")}</DialogDescription>
        {open && <JumpSearch onPick={() => setOpen(false)} />}
      </DialogContent>
    </Dialog>
  );
}

function JumpSearch({ onPick }: { onPick: () => void }) {
  const { data: me } = useQuery(meQuery);
  const { data, latest } = useHomeData({ fetchAgents: true });
  return <HomeSearch data={data} latest={latest} isAdmin={me?.isAdmin ?? false} inline onPick={onPick} />;
}

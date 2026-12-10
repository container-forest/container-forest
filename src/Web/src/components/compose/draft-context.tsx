import { useBlocker } from "@tanstack/react-router";
import { type ReactNode, createContext, useContext, useMemo, useState } from "react";
import { useTranslation } from "react-i18next";
import { type Draft, draftChanges, withContent, withoutFile } from "@/features/compose/draft";

interface ComposeDraft {
  draft: Draft | undefined;
  /** Sets a file's new text, or deletes it with null; `original` is its text at `base`, null for a new file. */
  set: (base: string, path: string, original: string | null, content: string | null) => void;
  /** Drops one file's edits. */
  discard: (path: string) => void;
  clear: () => void;
}

const Context = createContext<ComposeDraft | undefined>(undefined);

/**
 * Holds the Compose tab's uncommitted edits across its views. Leaving the tab, or the page, with edits asks first:
 * they exist nowhere else.
 */
export function ComposeDraftProvider({ basePath, children }: { basePath: string; children: ReactNode }) {
  const { t } = useTranslation();
  const [draft, setDraft] = useState<Draft>();
  const dirty = draftChanges(draft).length > 0;
  useBlocker({
    shouldBlockFn: ({ next }) => !next.pathname.startsWith(basePath) && !window.confirm(t("compose.edit.leave")),
    enableBeforeUnload: dirty,
    disabled: !dirty,
  });

  const value = useMemo<ComposeDraft>(
    () => ({
      draft,
      set: (base, path, original, content) => setDraft((current) => withContent(current, base, path, original, content)),
      discard: (path) => setDraft((current) => (current ? withoutFile(current, path) : undefined)),
      clear: () => setDraft(undefined),
    }),
    [draft],
  );
  return <Context.Provider value={value}>{children}</Context.Provider>;
}

export function useComposeDraft(): ComposeDraft {
  const value = useContext(Context);
  if (!value) throw new Error("useComposeDraft is used outside ComposeDraftProvider.");
  return value;
}

import { Suspense, lazy } from "react";
import { useTranslation } from "react-i18next";
import type { CodeEditorProps } from "./code-editor";

// CodeMirror is only downloaded when someone edits (ADR-0028).
const CodeEditor = lazy(() => import("./code-editor"));

/** The code editor, loaded on first use; a note stands in while it loads. */
export function LazyCodeEditor(props: CodeEditorProps) {
  const { t } = useTranslation();
  return (
    <Suspense fallback={<p className="text-muted-foreground min-h-64 rounded-md border p-3 text-sm">{t("compose.edit.loadingEditor")}</p>}>
      <CodeEditor {...props} />
    </Suspense>
  );
}

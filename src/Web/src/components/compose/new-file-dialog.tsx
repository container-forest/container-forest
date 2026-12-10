import { useState } from "react";
import { useTranslation } from "react-i18next";
import { ErrorText } from "@/components/form-messages";
import { Button } from "@/components/ui/button";
import { Dialog, DialogContent, DialogDescription, DialogFooter, DialogHeader, DialogTitle } from "@/components/ui/dialog";
import { Input } from "@/components/ui/input";
import { Label } from "@/components/ui/label";
import { newPathProblem } from "@/features/compose/draft";
import type { StackFile } from "@/features/compose/model";

/** Asks for the path of a new file in the stack directory; it is created empty in the draft. */
export function NewFileDialog({
  open,
  onOpenChange,
  files,
  directory,
  initial,
  onCreate,
}: {
  open: boolean;
  onOpenChange: (open: boolean) => void;
  /** The files in git and in the draft. */
  files: readonly StackFile[];
  /** The stack's directory in the repository, for the hint. */
  directory: string;
  initial: string;
  onCreate: (path: string) => void;
}) {
  const { t } = useTranslation();
  const [path, setPath] = useState(initial);
  const [touched, setTouched] = useState(false);
  const problem = newPathProblem(path, files);

  const change = (next: boolean) => {
    if (next) {
      setPath(initial);
      setTouched(false);
    }
    onOpenChange(next);
  };

  return (
    <Dialog open={open} onOpenChange={change}>
      <DialogContent>
        <form
          className="grid gap-4"
          onSubmit={(event) => {
            event.preventDefault();
            setTouched(true);
            if (!problem) onCreate(path);
          }}
        >
          <DialogHeader>
            <DialogTitle>{t("compose.edit.newFile.title")}</DialogTitle>
            <DialogDescription>{t("compose.edit.newFile.description", { directory: directory || "." })}</DialogDescription>
          </DialogHeader>
          <div className="grid gap-2">
            <Label htmlFor="new-file-path">{t("compose.edit.newFile.path")}</Label>
            <Input
              id="new-file-path"
              className="font-mono"
              autoFocus
              autoComplete="off"
              spellCheck={false}
              placeholder="config/app.conf"
              value={path}
              aria-invalid={touched && problem !== undefined}
              onChange={(event) => setPath(event.target.value)}
            />
            <div aria-live="polite">{touched && problem && <ErrorText>{t(`compose.edit.newFile.problem.${problem}`)}</ErrorText>}</div>
          </div>
          <DialogFooter>
            <Button type="button" variant="outline" onClick={() => change(false)}>
              {t("compose.edit.newFile.cancel")}
            </Button>
            <Button type="submit">{t("compose.edit.newFile.create")}</Button>
          </DialogFooter>
        </form>
      </DialogContent>
    </Dialog>
  );
}

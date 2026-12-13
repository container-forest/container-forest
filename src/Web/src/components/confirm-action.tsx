import type { ComponentProps, ReactNode } from "react";
import { useTranslation } from "react-i18next";
import {
  AlertDialog,
  AlertDialogAction,
  AlertDialogCancel,
  AlertDialogContent,
  AlertDialogDescription,
  AlertDialogFooter,
  AlertDialogHeader,
  AlertDialogTitle,
  AlertDialogTrigger,
} from "@/components/ui/alert-dialog";
import { Button } from "@/components/ui/button";

/**
 * A button for an action that takes something away, asking first. The dialog closes on confirmation; the
 * caller shows progress and errors next to the button, where they stay after the dialog is gone.
 */
export function ConfirmAction({
  children,
  title,
  description,
  confirmLabel,
  disabled,
  label,
  variant = "outline",
  size,
  open,
  onOpenChange,
  onConfirm,
}: {
  /** The button's content; without it the dialog has no button and opens through `open` (from a menu item). */
  children?: ReactNode;
  open?: boolean;
  onOpenChange?: (open: boolean) => void;
  title: string;
  description: string;
  confirmLabel: string;
  disabled?: boolean;
  /** Accessible name and tooltip for a button that shows only an icon. */
  label?: string;
  variant?: ComponentProps<typeof Button>["variant"];
  size?: ComponentProps<typeof Button>["size"];
  onConfirm: () => void;
}) {
  const { t } = useTranslation();

  return (
    <AlertDialog open={open} onOpenChange={onOpenChange}>
      {children !== undefined && (
        <AlertDialogTrigger asChild>
          <Button variant={variant} size={size} disabled={disabled} aria-label={label} title={label}>
            {children}
          </Button>
        </AlertDialogTrigger>
      )}
      <AlertDialogContent>
        <AlertDialogHeader>
          <AlertDialogTitle>{title}</AlertDialogTitle>
          <AlertDialogDescription>{description}</AlertDialogDescription>
        </AlertDialogHeader>
        <AlertDialogFooter>
          <AlertDialogCancel>{t("users.cancel")}</AlertDialogCancel>
          <AlertDialogAction variant="destructive" onClick={onConfirm}>
            {confirmLabel}
          </AlertDialogAction>
        </AlertDialogFooter>
      </AlertDialogContent>
    </AlertDialog>
  );
}

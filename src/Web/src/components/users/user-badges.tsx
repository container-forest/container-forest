import { useTranslation } from "react-i18next";
import type { User } from "@/api/users";
import { ShieldIcon } from "@/components/icons";
import { StatePill } from "@/components/layout/state-pill";
import { formatShortDateTime } from "@/lib/format";
import { cn } from "@/lib/utils";
import { userStatus } from "@/lib/users";

/** Active is the usual case and stays plain text; a lockout says until when. */
export function UserStatusBadge({ user, now }: { user: User; now: Date }) {
  const { t, i18n } = useTranslation();
  const status = userStatus(user, now);

  if (status === "locked" && user.lockedOutUntil) {
    return <StatePill tone="bad">{t("users.lockedUntil", { when: formatShortDateTime(user.lockedOutUntil, i18n.resolvedLanguage) })}</StatePill>;
  }
  return status === "deactivated" ? <StatePill tone="idle">{t("users.status.deactivated")}</StatePill> : <span className="text-sm">{t("users.status.active")}</span>;
}

/** Whether the user signs in with an authenticator code (ADR-0019). */
export function UserTwoFactorBadge({ user }: { user: User }) {
  const { t } = useTranslation();

  if (!user.isActive) {
    return <span className="text-muted-foreground">—</span>;
  }
  return user.twoFactorEnabled ? (
    <StatePill tone="ok" title={t("users.twoFactor")}>
      <ShieldIcon className="size-3.5" aria-hidden />
      {t("users.twoFactorOn")}
    </StatePill>
  ) : (
    <StatePill tone="warn" title={t("users.twoFactorOffHint")}>
      {t("users.twoFactorOff")}
    </StatePill>
  );
}

export function UserKindBadge({ user }: { user: User }) {
  const { t } = useTranslation();

  return <StatePill tone={user.isAdmin ? "ok" : "idle"}>{user.isAdmin ? t("users.kind.admin") : t("users.kind.user")}</StatePill>;
}

const avatarTones = ["bg-primary", "bg-ok", "bg-warn", "bg-bad", "bg-[var(--ansi-5)]", "bg-[var(--ansi-6)]"];

/** A round letter in a colour picked from the name, the same on every screen. */
export function UserAvatar({ name, className }: { name: string; className?: string }) {
  let hash = 0;
  for (const char of name) {
    hash = (hash * 31 + char.charCodeAt(0)) >>> 0;
  }
  return (
    <span
      aria-hidden
      className={cn(
        "text-background inline-flex size-6 shrink-0 items-center justify-center rounded-full text-xs font-bold uppercase",
        avatarTones[hash % avatarTones.length],
        className,
      )}
    >
      {name.slice(0, 1)}
    </span>
  );
}

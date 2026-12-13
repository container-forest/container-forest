/** A date and time in the panel's language, e.g. "October 2, 2026 at 2:05 PM". */
export function formatDateTime(value: string, language: string | undefined): string {
  return new Intl.DateTimeFormat(language, { dateStyle: "long", timeStyle: "short" }).format(new Date(value));
}

/** A short date and time without the year, e.g. "6 Dec, 21:14": banners, titles, short lists. */
export function formatShortDateTime(value: string, language: string | undefined): string {
  return new Intl.DateTimeFormat(language, { day: "numeric", month: "short", hour: "2-digit", minute: "2-digit" }).format(new Date(value));
}

/** A date in the panel's language, for columns. */
export function formatDate(value: string, language: string | undefined): string {
  return new Intl.DateTimeFormat(language, { dateStyle: "medium" }).format(new Date(value));
}

/** A date and time to the second, for logs where the order of close events matters. */
export function formatTimestamp(value: string, language: string | undefined): string {
  return new Intl.DateTimeFormat(language, { dateStyle: "medium", timeStyle: "medium" }).format(new Date(value));
}

/** How long ago, in the panel's language: "5 minutes ago", "yesterday"; over a week ago, the date. */
export function formatAgo(value: string, now: Date, language: string | undefined): string {
  const seconds = Math.round((new Date(value).getTime() - now.getTime()) / 1000);
  const format = new Intl.RelativeTimeFormat(language, { numeric: "auto" });
  const abs = Math.abs(seconds);
  if (abs < 60) {
    return format.format(0, "second");
  }
  if (abs < 3600) {
    return format.format(Math.round(seconds / 60), "minute");
  }
  if (abs < 86_400) {
    return format.format(Math.round(seconds / 3600), "hour");
  }
  if (abs < 7 * 86_400) {
    return format.format(Math.round(seconds / 86_400), "day");
  }
  return formatDate(value, language);
}

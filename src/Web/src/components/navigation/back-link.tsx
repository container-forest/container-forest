import { Link } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { ArrowLeftIcon } from "@/components/icons";
import { Button } from "@/components/ui/button";
import { type BackLinkTarget, originLink, parseOrigin } from "@/features/navigation/back";

export interface Back {
  link: BackLinkTarget;
  label: string;
}

/** The back link at the top of a detail page: muted text, or a ghost button on the container and environment pages. */
export function BackLink({ link, label, variant = "text" }: Back & { variant?: "text" | "button" }) {
  if (variant === "button") {
    return (
      <Button asChild variant="ghost" size="sm" className="-ml-2">
        <Link {...link}>
          <ArrowLeftIcon data-icon="inline-start" />
          {label}
        </Link>
      </Button>
    );
  }

  return (
    <Link {...link} className="text-muted-foreground hover:text-foreground flex w-fit items-center gap-1 text-sm">
      <ArrowLeftIcon className="size-4" />
      {label}
    </Link>
  );
}

/**
 * The back link to the page named by the `from` search param, or `fallback` (the page's own list) without one.
 * `page` is the open page's environment slug and, on a deployment, its stack's name.
 */
export function useBack(from: string | undefined, page: { env?: string; stack?: string }, fallback: Back): Back {
  return useOriginBack(from, page) ?? fallback;
}

/** The link back to the page named by the `from` search param; undefined without one (the breadcrumbs lead up instead). */
export function useOriginBack(from: string | undefined, page: { env?: string; stack?: string }): Back | undefined {
  const { t } = useTranslation();
  const link = originLink(parseOrigin(from), page);

  switch (link?.to) {
    case "/env/$env/stacks/$stack":
      return { link, label: t("navigation.backTo", { name: link.params.stack }) };
    case "/env/$env/unmanaged/$stackName":
      return { link, label: t("navigation.backTo", { name: link.params.stackName }) };
    case "/audit":
      return { link, label: t("navigation.backToAudit") };
    default:
      return undefined;
  }
}

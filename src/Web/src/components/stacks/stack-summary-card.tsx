import { useQuery } from "@tanstack/react-query";
import { Link, type LinkProps } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { imagePoliciesQuery } from "@/api/queries";
import { ChevronRightIcon } from "@/components/icons";
import { useEnvironmentSlug } from "@/components/navigation/use-environment-slug";
import { Card, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { type Stack, visibleStackTabs } from "@/features/stacks/model";
import { cn } from "@/lib/utils";

/**
 * How the stack is deployed, one row per setting that leads to its tab: the stack overview's right column. A row shows
 * only for a tab the user can open.
 */
export function StackSummaryCard({ stack }: { stack: Stack }) {
  const { t } = useTranslation();
  const env = useEnvironmentSlug();
  const tabs = visibleStackTabs(stack);
  const images = useQuery({ ...imagePoliciesQuery(stack.id), enabled: tabs.includes("automation") });
  const automation = { to: "/env/$env/stacks/$stack/automation", params: { env, stack: stack.name } } as const;
  const policy = { to: "/env/$env/stacks/$stack/policy", params: { env, stack: stack.name } } as const;
  const settings = { to: "/env/$env/stacks/$stack/settings", params: { env, stack: stack.name } } as const;
  const policyCount = images.data?.policies.length ?? 0;
  const onOff = (on: boolean) => ({ text: t(on ? "stack.summary.on" : "stack.summary.off"), tone: on ? "on" : "off" }) as const;

  const rows: { key: string; label: string; value: { text: string; tone?: "on" | "off" }; link: LinkProps; show: boolean }[] = [
    { key: "push", label: t("stack.summary.deployOnPush"), value: onOff(stack.deployOnPush), link: automation, show: tabs.includes("automation") },
    { key: "restart", label: t("stack.summary.restartOnFileChange"), value: onOff(stack.restartOnFileChange), link: automation, show: tabs.includes("automation") },
    {
      key: "hook",
      label: t("stack.summary.deployHook"),
      value: stack.hasDeployHook ? { text: t("stack.summary.set") } : { text: t("stack.summary.notSet"), tone: "off" },
      link: automation,
      show: tabs.includes("automation"),
    },
    {
      key: "images",
      label: t("stack.summary.imageUpdates"),
      value: policyCount > 0 ? { text: t("stack.summary.images", { n: policyCount }) } : { text: t("stack.summary.off"), tone: "off" },
      link: automation,
      show: tabs.includes("automation") && images.isSuccess,
    },
    {
      key: "signed",
      label: t("stack.summary.signedCommits"),
      value: stack.requireSignedCommits ? { text: t("stack.summary.required"), tone: "on" } : { text: t("stack.summary.off"), tone: "off" },
      link: settings,
      show: tabs.includes("settings"),
    },
    {
      key: "policy",
      label: t("stack.summary.composePolicy"),
      value: stack.policyUnrestricted
        ? { text: t("stack.summary.unrestricted") }
        : stack.policyAllowances.length > 0
          ? { text: t("stack.summary.allowances", { n: stack.policyAllowances.length }) }
          : { text: t("stack.summary.defaults"), tone: "off" },
      link: policy,
      show: tabs.includes("policy"),
    },
  ];

  const shown = rows.filter((row) => row.show);
  if (shown.length === 0) {
    return null;
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("stack.summary.title")}</CardTitle>
      </CardHeader>
      <CardContent>
        <ul className="grid">
          {shown.map((row) => (
            <li key={row.key} className="border-border/60 border-b last:border-b-0">
              <Link {...row.link} className="group flex items-center gap-2.5 py-2.5">
                <span className="text-muted-foreground group-hover:text-foreground flex-1">{row.label}</span>
                <b
                  className={cn(
                    "font-semibold whitespace-nowrap",
                    row.value.tone === "on" && "text-ok",
                    row.value.tone === "off" && "text-muted-foreground font-normal",
                  )}
                >
                  {row.value.text}
                </b>
                <ChevronRightIcon aria-hidden className="text-muted-foreground size-4" />
              </Link>
            </li>
          ))}
        </ul>
      </CardContent>
    </Card>
  );
}

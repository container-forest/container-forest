import { type UseQueryResult, useQuery } from "@tanstack/react-query";
import { Link } from "@tanstack/react-router";
import { useState } from "react";
import { useTranslation } from "react-i18next";
import { Area, AreaChart } from "recharts";
import { type MetricsRange, stackMetricsQuery, unmanagedStackMetricsQuery } from "@/api/queries";
import { ChevronDownIcon, Loader2Icon } from "@/components/icons";
import { StackMetricsView, UnmanagedStackMetricsView } from "@/components/metrics/metrics-views";
import { useEnvironmentSlug } from "@/components/navigation/use-environment-slug";
import { Button } from "@/components/ui/button";
import { Card, CardAction, CardContent, CardHeader, CardTitle } from "@/components/ui/card";
import { type ChartConfig, ChartContainer } from "@/components/ui/chart";
import { DropdownMenu, DropdownMenuContent, DropdownMenuRadioGroup, DropdownMenuRadioItem, DropdownMenuTrigger } from "@/components/ui/dropdown-menu";
import { type ContainerSeries, type StackMetrics, formatBytes, formatPercent, last, metricsRanges, seriesColors, stackRows } from "@/features/metrics/model";
import { containerMetricsLink } from "@/features/navigation/paths";
import { cn } from "@/lib/utils";

type Measure = "cpu" | "memory";

/**
 * A stack's resource usage at a glance on its overview: CPU or memory of its containers stacked over the range, and a
 * legend with each one's latest value that opens the container's Metrics tab. Network, disk and volumes unfold below.
 */
export function StackUsageCard(props: { stackId: string } | { environmentId: string; stackName: string }) {
  const { t } = useTranslation();
  const [range, setRange] = useState<MetricsRange>("1h");
  const [measure, setMeasure] = useState<Measure>("memory");
  const [details, setDetails] = useState(false);
  const managed = "stackId" in props;
  const query = useQuery(
    managed
      ? stackMetricsQuery(props.stackId, range)
      : unmanagedStackMetricsQuery(props.environmentId, props.stackName, range),
  ) as UseQueryResult<StackMetrics>;

  return (
    <Card>
      <CardHeader>
        <CardTitle>{t("metrics.title")}</CardTitle>
        <CardAction className="flex items-center gap-2">
          <div role="radiogroup" aria-label={t("metrics.measure")} className="border-border inline-flex rounded-lg border p-0.5">
            {(["cpu", "memory"] as const).map((m) => (
              <button
                key={m}
                type="button"
                role="radio"
                aria-checked={measure === m}
                onClick={() => setMeasure(m)}
                className={cn(
                  "rounded-md px-2.5 py-0.5 text-xs font-semibold transition-colors",
                  measure === m ? "bg-border text-foreground" : "text-muted-foreground hover:text-foreground",
                )}
              >
                {t(`metrics.${m}`)}
              </button>
            ))}
          </div>
          <DropdownMenu>
            <DropdownMenuTrigger asChild>
              <Button variant="outline" size="sm" aria-label={t("metrics.range")}>
                {t(`metrics.ranges.${range}`)}
                <ChevronDownIcon data-icon="inline-end" />
              </Button>
            </DropdownMenuTrigger>
            <DropdownMenuContent align="end">
              <DropdownMenuRadioGroup value={range} onValueChange={(v) => setRange(v as MetricsRange)}>
                {metricsRanges.map((r) => (
                  <DropdownMenuRadioItem key={r} value={r}>
                    {t(`metrics.ranges.${r}`)}
                  </DropdownMenuRadioItem>
                ))}
              </DropdownMenuRadioGroup>
            </DropdownMenuContent>
          </DropdownMenu>
        </CardAction>
      </CardHeader>
      <CardContent className="grid gap-3">
        {query.isPending ? (
          <p className="text-muted-foreground flex items-center gap-2 text-sm">
            <Loader2Icon className="animate-spin" />
            {t("metrics.loadingUsage")}
          </p>
        ) : query.isError ? (
          <p className="text-muted-foreground text-sm">{t("metrics.errors.load")}</p>
        ) : query.data.containers.length === 0 ? (
          <p className="text-muted-foreground text-sm">{t("metrics.noStackData")}</p>
        ) : (
          <UsageBody series={query.data.containers} measure={measure} />
        )}
        <button
          type="button"
          aria-expanded={details}
          onClick={() => setDetails(!details)}
          className="text-primary flex w-fit items-center gap-1 text-[13px] font-semibold"
        >
          {t(details ? "metrics.hideDetails" : "metrics.showDetails")}
          <ChevronDownIcon className={cn("size-4 transition-transform", details && "rotate-180")} />
        </button>
        {details &&
          (managed ? (
            <StackMetricsView stackId={props.stackId} range={range} />
          ) : (
            <UnmanagedStackMetricsView environmentId={props.environmentId} stackName={props.stackName} range={range} />
          ))}
      </CardContent>
    </Card>
  );
}

function UsageBody({ series, measure }: { series: readonly ContainerSeries[]; measure: Measure }) {
  const { t } = useTranslation();
  const env = useEnvironmentSlug();
  const value = (s: ContainerSeries) => (measure === "cpu" ? s.cpu : s.memory);
  const format = measure === "cpu" ? formatPercent : formatBytes;
  const { rows, keys } = stackRows(series, value);
  const swatch = (i: number) => {
    const color = seriesColors[i % seriesColors.length]!;
    return { backgroundColor: `light-dark(${color.light}, ${color.dark})` };
  };
  const config: ChartConfig = Object.fromEntries(
    keys.map((k, i) => {
      const color = seriesColors[i % seriesColors.length]!;
      return [k.key, { label: k.name ?? t("metrics.other"), theme: { light: color.light, dark: color.dark } }];
    }),
  );
  const latest = (name: string | null) =>
    name === null
      ? series.filter((s) => !keys.some((k) => k.name === s.name)).reduce((sum, s) => sum + (last(value(s)) ?? 0), 0)
      : (last(value(series.find((s) => s.name === name)!)) ?? 0);
  const total = series.reduce((sum, s) => sum + (last(value(s)) ?? 0), 0);
  const limit = measure === "memory" ? series.reduce((sum, s) => sum + (last(s.memoryLimit) ?? 0), 0) : 0;

  return (
    <div className="grid gap-2">
      <p className="text-muted-foreground text-xs">
        {limit > 0
          ? t("metrics.stackTotalOf", { total: format(total), limit: format(limit) })
          : t("metrics.stackTotal", { total: format(total) })}
      </p>
      <div className="grid items-start gap-4 sm:grid-cols-[1fr_minmax(12rem,auto)]">
        <ChartContainer config={config} className="aspect-auto h-28 w-full">
          <AreaChart data={rows} margin={{ top: 4, right: 0, left: 0, bottom: 0 }}>
            {keys.map((k) => (
              <Area
                key={k.key}
                dataKey={k.key}
                type="monotone"
                stackId="all"
                stroke={`var(--color-${k.key})`}
                fill={`var(--color-${k.key})`}
                fillOpacity={0.55}
                strokeWidth={1.5}
                isAnimationActive={false}
              />
            ))}
          </AreaChart>
        </ChartContainer>
        <div className="grid gap-1">
          <ul className="grid gap-1.5 text-[13px]">
            {keys.map((k, i) => (
              <li key={k.key}>
                {k.name === null ? (
                  <span className="flex items-center gap-2.5">
                    <span aria-hidden className="size-2.5 rounded-[3px]" style={swatch(i)} />
                    <span className="text-muted-foreground flex-1 truncate">{t("metrics.other")}</span>
                    <b className="tabular-nums">{format(latest(null))}</b>
                  </span>
                ) : (
                  <Link {...containerMetricsLink(env, k.name)} className="hover:bg-muted -mx-1.5 flex items-center gap-2.5 rounded-md px-1.5 py-0.5">
                    <span aria-hidden className="size-2.5 rounded-[3px]" style={swatch(i)} />
                    <span className="flex-1 truncate">{k.name}</span>
                    <b className="tabular-nums">{format(latest(k.name))}</b>
                  </Link>
                )}
              </li>
            ))}
          </ul>
          <p className="text-muted-foreground text-xs">{t("metrics.legendHint")}</p>
        </div>
      </div>
    </div>
  );
}

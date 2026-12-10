import { useQuery, useSuspenseQuery } from "@tanstack/react-query";
import { Link, Outlet, createFileRoute } from "@tanstack/react-router";
import { useTranslation } from "react-i18next";
import { stackFileChangesQuery, stackQuery } from "@/api/queries";
import { ComposeDraftProvider } from "@/components/compose/draft-context";
import { cn } from "@/lib/utils";

export const Route = createFileRoute("/_authed/env/$env/stacks/$stack/compose")({
  component: ComposeLayout,
});

const viewPaths = {
  files: "/env/$env/stacks/$stack/compose",
  changes: "/env/$env/stacks/$stack/compose/changes",
  services: "/env/$env/stacks/$stack/compose/services",
} as const;

/**
 * The stack's Compose tab: its files in git at the deployed commit, what the branch head would change, and the
 * services with what they mount. Each view is a route, switched by pills under the tabs; edits made in the Files view
 * stay while switching between them.
 */
function ComposeLayout() {
  const { t } = useTranslation();
  const { stackId } = Route.useRouteContext();
  const { env, stack: name } = Route.useParams();
  const { data: stack } = useSuspenseQuery(stackQuery(stackId));
  const changes = useQuery({ ...stackFileChangesQuery(stackId), enabled: !stack.isSystem });
  const ahead = changes.data?.commits.length ?? 0;

  if (stack.isSystem) return null;

  return (
    <div className="grid min-w-0 gap-4">
      <nav aria-label={t("compose.views.label")} className="flex flex-wrap gap-2">
        {(Object.keys(viewPaths) as (keyof typeof viewPaths)[]).map((view) => (
          <Link
            key={view}
            to={viewPaths[view]}
            params={{ env, stack: name }}
            activeOptions={{ exact: true, includeSearch: false }}
            className={cn(
              "focus-visible:ring-ring/50 inline-flex h-[30px] items-center gap-1.5 rounded-full border px-3 text-[13px] font-semibold transition-colors outline-none focus-visible:ring-3",
              "text-muted-foreground hover:text-foreground hover:bg-muted",
              "data-[status=active]:border-primary/55 data-[status=active]:bg-primary/[0.18] data-[status=active]:text-foreground",
            )}
          >
            {t(`compose.views.${view}`)}
            {view === "changes" && ahead > 0 && (
              <span className="bg-warn/20 text-warn rounded-full px-1.5 text-[11px] leading-4 font-semibold tabular-nums">
                {changes.data?.moreCommits ? `${ahead}+` : ahead}
              </span>
            )}
          </Link>
        ))}
      </nav>
      <ComposeDraftProvider basePath={`/env/${env}/stacks/${name}/compose`}>
        <Outlet />
      </ComposeDraftProvider>
    </div>
  );
}

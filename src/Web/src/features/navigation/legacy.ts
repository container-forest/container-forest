import type { QueryClient } from "@tanstack/react-query";
import { redirect } from "@tanstack/react-router";
import { environmentsQuery, stackQuery } from "@/api/queries";
import { chooseEnvironment, readRememberedEnvironment } from "@/features/navigation/model";
import type { Environment } from "@/features/containers/model";

/**
 * Old URLs addressed environments, stacks and deployments by id (`/stacks?environment=<id>`, `/stacks/<id>`,
 * `/deployments/<id>`). Their routes stay as redirects to the paths that replaced them, so bookmarks and links in
 * chats keep working (docs/design/web-panel.md#urls).
 */

/** The slug of the environment an old URL named, or of the one the user would open now when it named none. */
export async function environmentSlugFor(queryClient: QueryClient, environmentId: string | undefined): Promise<string | undefined> {
  const environments: Environment[] = await queryClient.ensureQueryData(environmentsQuery);
  const id = chooseEnvironment(environments, environmentId, readRememberedEnvironment());
  return environments.find((e) => e.id === id)?.slug;
}

/** The environment slug and name of a managed stack by its id; a stack the user cannot see goes to the start page. */
export async function stackPathFor(queryClient: QueryClient, stackId: string): Promise<{ env: string; stack: string }> {
  const stack = await queryClient.ensureQueryData(stackQuery(stackId)).catch(() => undefined);
  const env = stack === undefined ? undefined : await environmentSlugFor(queryClient, stack.environmentId);
  if (stack === undefined || env === undefined) {
    throw redirect({ to: "/", replace: true });
  }

  return { env, stack: stack.name };
}

import { queryOptions } from "@tanstack/react-query";
import type { AuditQuery } from "@/features/audit/model";
import { type LogLine, MAX_LINES, mergeLines, nextSince, shouldRetryLoad } from "@/features/container-logs/model";
import { api, unwrap } from "./client";

// The single source of query keys: components use these factories, never inline keys.

export const meQuery = queryOptions({
  queryKey: ["me"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/me", { signal })),
  staleTime: 60_000,
});

/** The aggregator's version; agents older than it are behind. An upgrade restarts the aggregator, which refetches everything. */
export const aggregatorInfoQuery = queryOptions({
  queryKey: ["info"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/info", { signal })),
  staleTime: 10 * 60_000,
});

/** Whether backups run and how the latest ones went (ADR-0014). Administrators only. */
export const backupStatusQuery = queryOptions({
  queryKey: ["backup", "status"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/backup", { signal })),
});

/** The backup settings, where each value comes from; never the secret itself. Administrators only. */
export const backupSettingsQuery = queryOptions({
  queryKey: ["backup", "settings"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/settings/backup", { signal })),
});

/** The terminals open on the aggregator (ADR-0022), who holds them and where. Administrators only. */
export const openTerminalsQuery = queryOptions({
  queryKey: ["terminals"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/terminals", { signal })),
});

/** Whether the signed-in user's account is linked to a Discord account. */
export const discordLinkQuery = queryOptions({
  queryKey: ["me", "discord"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/me/discord", { signal })),
});

/** Ways to sign in the aggregator offers; anonymous, for the login screen. */
export const signInMethodsQuery = queryOptions({
  queryKey: ["auth", "methods"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/auth/methods", { signal })),
  staleTime: Infinity,
});

/** The signed-in user's two-factor authentication (ADR-0019). */
export const twoFactorQuery = queryOptions({
  queryKey: ["me", "two-factor"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/me/two-factor", { signal })),
});

/** Whether administrators must have two-factor authentication. Administrators only. */
export const signInSettingsQuery = queryOptions({
  queryKey: ["settings", "sign-in"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/settings/sign-in", { signal })),
});

/** The signed-in user's passkeys, oldest first. */
export const passkeysQuery = queryOptions({
  queryKey: ["me", "passkeys"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/me/passkeys", { signal })),
});

/** Whether adding a passkey needs a fresh confirmation; not for an account with nothing to confirm with. */
export const passkeyConfirmationQuery = queryOptions({
  queryKey: ["me", "passkeys", "needs-confirmation"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/me/passkeys/needs-confirmation", { signal })),
});

/** The signed-in user's commit signing keys, newest first (ADR-0011). */
export const signingKeysQuery = queryOptions({
  queryKey: ["me", "signing-keys"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/me/signing-keys", { signal })),
});

/** The stack's image policies (ADR-0015), whether the user may change them, and the latest update commits. */
export const imagePoliciesQuery = (stackId: string) =>
  queryOptions({
    queryKey: ["stacks", stackId, "image-policies"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/stacks/{id}/image-policies", { params: { path: { id: stackId } }, signal })),
  });

/** The stack's sops files at a commit of its branch, the head by default (ADR-0020). Paths and keys only, no content. */
export const stackSecretsKey = (stackId: string) => ["stacks", stackId, "secrets"] as const;

export const stackSecretsQuery = (stackId: string, commit?: string) =>
  queryOptions({
    queryKey: [...stackSecretsKey(stackId), commit ?? "head"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/stacks/{id}/secrets", { params: { path: { id: stackId }, query: { commit } }, signal })),
  });

/** The stack's files in git (the Compose tab): a deployment event makes all of them stale. */
export const stackFilesKey = (stackId: string) => ["stacks", stackId, "files"] as const;

/** The stack directory's files and its compose outline at a commit: the deployed one by default. */
export const stackFilesQuery = (stackId: string, commit?: string) =>
  queryOptions({
    queryKey: [...stackFilesKey(stackId), "tree", commit ?? "deployed"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/stacks/{id}/files", { params: { path: { id: stackId }, query: { commit } }, signal })),
    staleTime: 60_000,
  });

/** One file's text at a commit; sops files and binary files come without text. */
export const stackFileContentQuery = (stackId: string, path: string, commit: string) =>
  queryOptions({
    queryKey: [...stackFilesKey(stackId), "content", commit, path],
    queryFn: async ({ signal }) =>
      unwrap(
        await api.GET("/api/stacks/{id}/files/content", { params: { path: { id: stackId }, query: { path, commit } }, signal }),
      ),
    // Content at a commit never changes.
    staleTime: Infinity,
  });

/** What the branch head changes against the deployed commit, and what deploying it would do. */
export const stackFileChangesQuery = (stackId: string) =>
  queryOptions({
    queryKey: [...stackFilesKey(stackId), "changes"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/stacks/{id}/files/changes", { params: { path: { id: stackId } }, signal })),
    staleTime: 60_000,
  });

/** The deployed files that differ on the host: asks the agent, so it is not retried and kept for a while. */
export const stackFileDriftQuery = (stackId: string) =>
  queryOptions({
    queryKey: [...stackFilesKey(stackId), "drift"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/stacks/{id}/files/drift", { params: { path: { id: stackId } }, signal })),
    staleTime: 5 * 60_000,
    retry: false,
  });

/** The commits on the stack's branch that changed one of its secret files, newest first. */
export const stackSecretHistoryQuery = (stackId: string, path: string) =>
  queryOptions({
    queryKey: [...stackSecretsKey(stackId), "history", path],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/stacks/{id}/secrets/history", { params: { path: { id: stackId }, query: { path } }, signal })),
  });

/** The aggregator's own signing keys for update commits, newest first. Administrators only. */
export const aggregatorSigningKeysQuery = queryOptions({
  queryKey: ["system", "signing-key"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/system/signing-key", { signal })),
});

/** Polling of registries for image updates. Administrators only. */
export const imageUpdateSettingsQuery = queryOptions({
  queryKey: ["settings", "image-updates"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/settings/image-updates", { signal })),
});

/** Another user's signing keys. Administrators only. */
export const userSigningKeysQuery = (userId: string) =>
  queryOptions({
    queryKey: ["users", userId, "signing-keys"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/users/{userId}/signing-keys", { params: { path: { userId } }, signal })),
  });

/** Another user's passkeys. Administrators only. */
export const userPasskeysQuery = (userId: string) =>
  queryOptions({
    queryKey: ["users", userId, "passkeys"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/users/{userId}/passkeys", { params: { path: { userId } }, signal })),
  });

/** The signed-in user's API tokens, newest first; never the tokens themselves. */
export const apiTokensQuery = queryOptions({
  queryKey: ["me", "tokens"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/me/tokens", { signal })),
});

/** Another user's API tokens, newest first. Administrators only. */
export const userApiTokensQuery = (userId: string) =>
  queryOptions({
    queryKey: ["users", userId, "tokens"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/users/{userId}/tokens", { params: { path: { userId } }, signal })),
  });

/** A CLI login waiting for the signed-in user's decision; 404 once decided or expired. */
export const cliAuthorizationQuery = (userCode: string) =>
  queryOptions({
    queryKey: ["cli-authorizations", userCode],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/cli/authorizations/{userCode}", { params: { path: { userCode } }, signal })),
    retry: false,
  });

/** Environments the signed-in user may see, with their agents' status, in name order. */
export const environmentsQuery = queryOptions({
  queryKey: ["environments"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/environments", { signal })),
});

/** Containers of one environment as its agent reports them right now; fails with 503 while the agent is offline. */
export const containersQuery = (environmentId: string) =>
  queryOptions({
    queryKey: ["environments", environmentId, "containers"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/environments/{id}/containers", { params: { path: { id: environmentId } }, signal })),
  });

/** docker inspect of one container for its Details tab; environment variables by name only. */
export const containerDetailsQuery = (environmentId: string, container: string) =>
  queryOptions({
    queryKey: ["environments", environmentId, "containers", container, "details"],
    queryFn: async ({ signal }) =>
      unwrap(
        await api.GET("/api/environments/{id}/containers/{containerId}/details", {
          params: { path: { id: environmentId, containerId: container } },
          signal,
        }),
      ),
  });

/**
 * The end of a container's log, oldest first. The first load asks for the last `tail` lines; every refetch asks
 * only for lines since the newest one already loaded and appends them, so auto-refresh does not reload the tail.
 * A different `tail` is a different query and starts over.
 */
export const containerLogsQuery = (environmentId: string, container: string, tail: number) =>
  queryOptions({
    queryKey: ["environments", environmentId, "containers", container, "logs", tail],
    queryFn: async ({ client, queryKey, signal }): Promise<LogLine[]> => {
      const path = { id: environmentId, containerId: container };
      const loaded = client.getQueryData<LogLine[]>(queryKey);
      const since = loaded === undefined ? null : nextSince(loaded);
      if (loaded === undefined || since === null) {
        const response = unwrap(
          await api.GET("/api/environments/{id}/containers/{containerId}/logs", { params: { path, query: { tail } }, signal }),
        );
        return response.lines;
      }

      const response = unwrap(
        await api.GET("/api/environments/{id}/containers/{containerId}/logs", {
          params: { path, query: { tail: MAX_LINES, since } },
          signal,
        }),
      );
      return mergeLines(loaded, response.lines, since);
    },
    retry: shouldRetryLoad,
  });

/** Age keys of one environment, newest first; only the public parts. */
/** The registered recovery keys (ADR-0024) of every environment and of those the user sees, removed ones included. */
export const recoveryKeysQuery = queryOptions({
  queryKey: ["recovery-keys"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/recovery-keys", { signal })),
});

export const ageKeysQuery = (environmentId: string) =>
  queryOptions({
    queryKey: ["environments", environmentId, "age-keys"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/environments/{id}/age-keys", { params: { path: { id: environmentId } }, signal })),
  });

/** Registry logins of one environment, by server; never the passwords. Administrators only. */
/** The compose policy of an environment (ADR-0012); whoever sees the environment reads it. */
export const composePolicyQuery = (environmentId: string) =>
  queryOptions({
    queryKey: ["environments", environmentId, "compose-policy"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/environments/{id}/compose-policy", { params: { path: { id: environmentId } }, signal })),
  });

/** The environment's deployed stacks checked against its current compose policy. */
export const composePolicyReportQuery = (environmentId: string) =>
  queryOptions({
    queryKey: ["environments", environmentId, "compose-policy", "report"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/environments/{id}/compose-policy/report", { params: { path: { id: environmentId } }, signal })),
  });

/** Roles on an environment and its stacks; for those who administer the environment. */
export const environmentRolesQuery = (environmentId: string) =>
  queryOptions({
    queryKey: ["environments", environmentId, "role-assignments"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/environments/{id}/role-assignments", { params: { path: { id: environmentId } }, signal })),
  });

export const registryCredentialsQuery = (environmentId: string) =>
  queryOptions({
    queryKey: ["environments", environmentId, "registry-credentials"],
    queryFn: async ({ signal }) =>
      unwrap(
        await api.GET("/api/environments/{id}/registry-credentials", { params: { path: { id: environmentId } }, signal }),
      ),
  });

/** All users, by name. Administrators only. */
export const usersQuery = queryOptions({
  queryKey: ["users"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/users", { signal })),
});

/** One user with their roles. Administrators only. */
export const userQuery = (id: string) =>
  queryOptions({
    queryKey: ["users", id],
    queryFn: async ({ signal }) => unwrap(await api.GET("/api/users/{id}", { params: { path: { id } }, signal })),
  });

/** One page of the audit log for the filters, newest first. Administrators only. */
export const auditQuery = (query: AuditQuery) =>
  queryOptions({
    queryKey: ["audit", query],
    queryFn: async ({ signal }) => unwrap(await api.GET("/api/audit", { params: { query }, signal })),
  });

/** Git repositories stacks are deployed from, by name. Administrators and editors only. */
export const repositoriesQuery = queryOptions({
  queryKey: ["repositories"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/repositories", { signal })),
});

/**
 * Connections to git servers (ADR-0006): administrators see all of them, editors those allowed in their
 * environments, to add repositories under them.
 */
export const gitConnectionsQuery = queryOptions({
  queryKey: ["git-connections"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/git-connections", { signal })),
});

/** Stacks of one environment the signed-in user may see, by name. */
export const stacksQuery = (environmentId: string) =>
  queryOptions({
    queryKey: ["environments", environmentId, "stacks"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/environments/{id}/stacks", { params: { path: { id: environmentId } }, signal })),
  });

/** Compose projects run by hand on the environment's host (ADR-0016); asks the agent. */
export const unmanagedStacksQuery = (environmentId: string) =>
  queryOptions({
    queryKey: ["environments", environmentId, "unmanaged-stacks"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/environments/{id}/unmanaged-stacks", { params: { path: { id: environmentId } }, signal })),
  });

/**
 * Deployments across every stack the user sees, for the home page: the newest ones and the latest of each stack.
 * Deployment events make it stale.
 */
export const deploymentOverviewQuery = queryOptions({
  queryKey: ["deployments", "overview"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/deployments/overview", { params: { query: { recent: 8 } }, signal })),
});

/** One stack with what the user may do with it. */
export const stackQuery = (id: string) =>
  queryOptions({
    queryKey: ["stacks", id],
    queryFn: async ({ signal }) => unwrap(await api.GET("/api/stacks/{id}", { params: { path: { id } }, signal })),
  });

/**
 * How far the stack's branch is ahead of the deployed commit. The aggregator fetches the branch for it, so the key
 * stays out of `["stacks", …]`, which live updates make stale often; a new deployed commit is a new key.
 */
export const stackBranchQuery = (stackId: string, deployedCommit: string | null | undefined) =>
  queryOptions({
    queryKey: ["stack-branch", stackId, deployedCommit ?? null],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/stacks/{id}/branch", { params: { path: { id: stackId } }, signal })),
    staleTime: 2 * 60_000,
    retry: false,
  });

/** The stack's latest deployments, newest first (at most 50). */
export const deploymentsQuery = (stackId: string) =>
  queryOptions({
    queryKey: ["stacks", stackId, "deployments"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/stacks/{id}/deployments", { params: { path: { id: stackId } }, signal })),
  });

/** Notification channels, by name. Administrators only. */
export const notificationChannelsQuery = queryOptions({
  queryKey: ["notification-channels"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/notification-channels", { signal })),
});

/** One channel's rules, oldest first. Administrators only. */
export const notificationRulesQuery = (channelId: string) =>
  queryOptions({
    queryKey: ["notification-channels", channelId, "rules"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/notification-channels/{id}/rules", { params: { path: { id: channelId } }, signal })),
  });

/** The latest notifications, newest first; `limit` is 1 to 500. Administrators only. */
export const notificationsQuery = (limit: number) =>
  queryOptions({
    queryKey: ["notifications", limit],
    queryFn: async ({ signal }) => unwrap(await api.GET("/api/notifications", { params: { query: { limit } }, signal })),
  });

/** One deployment with its log. */
export const deploymentQuery = (id: string) =>
  queryOptions({
    queryKey: ["deployments", id],
    queryFn: async ({ signal }) => unwrap(await api.GET("/api/deployments/{id}", { params: { path: { id } }, signal })),
  });

/**
 * The id of a stack's deployment by its number within the stack (the panel's URLs carry the number). The pair never
 * changes, so it is asked once; the deployment itself is then `deploymentQuery`, which live updates keep fresh.
 */
export const deploymentIdByNumberQuery = (stackId: string, number: number) =>
  queryOptions({
    queryKey: ["stacks", stackId, "deployment-numbers", number],
    staleTime: Infinity,
    queryFn: async ({ signal }) =>
      unwrap(
        await api.GET("/api/stacks/{id}/deployments/{number}", { params: { path: { id: stackId, number } }, signal }),
      ).id,
  });

/** Ranges the metrics graphs offer; the aggregator picks raw samples, minutes or hours for each (ADR-0017). */
export type MetricsRange = "15m" | "1h" | "6h" | "24h" | "7d" | "30d" | "90d";

/** Raw ranges change every agent interval, longer ones once a minute at most. */
function metricsRefetch(range: MetricsRange): number {
  return range === "15m" || range === "1h" ? 10_000 : 60_000;
}

/** One container's usage over a range, with the deployments of its stack as markers. */
export const containerMetricsQuery = (environmentId: string, container: string, range: MetricsRange) =>
  queryOptions({
    queryKey: ["metrics", "environments", environmentId, "containers", container, range],
    queryFn: async ({ signal }) =>
      unwrap(
        await api.GET("/api/environments/{id}/containers/{containerId}/metrics", {
          params: { path: { id: environmentId, containerId: container }, query: { range } },
          signal,
        }),
      ),
    refetchInterval: metricsRefetch(range),
  });

/** A managed stack's containers over a range, its volumes and deployments. */
export const stackMetricsQuery = (stackId: string, range: MetricsRange) =>
  queryOptions({
    queryKey: ["metrics", "stacks", stackId, range],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/stacks/{id}/metrics", { params: { path: { id: stackId }, query: { range } }, signal })),
    refetchInterval: metricsRefetch(range),
  });

/** An unmanaged stack's containers over a range (a role on the whole environment); the same shape as a managed stack's. */
export const unmanagedStackMetricsQuery = (environmentId: string, stackName: string, range: MetricsRange) =>
  queryOptions({
    queryKey: ["metrics", "environments", environmentId, "unmanaged-stacks", stackName, range],
    queryFn: async ({ signal }) =>
      unwrap(
        await api.GET("/api/environments/{id}/unmanaged-stacks/{name}/metrics", {
          params: { path: { id: environmentId, name: stackName }, query: { range } },
          signal,
        }),
      ),
    refetchInterval: metricsRefetch(range),
  });

/** The host (with a role on the whole environment) and per-stack sums over a range. */
export const environmentMetricsQuery = (environmentId: string, range: MetricsRange) =>
  queryOptions({
    queryKey: ["metrics", "environments", environmentId, range],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/environments/{id}/metrics", { params: { path: { id: environmentId }, query: { range } }, signal })),
    refetchInterval: metricsRefetch(range),
  });

/** The latest sample of an environment: the tables next to the graphs. */
export const currentMetricsQuery = (environmentId: string) =>
  queryOptions({
    queryKey: ["metrics", "environments", environmentId, "current"],
    queryFn: async ({ signal }) =>
      unwrap(await api.GET("/api/environments/{id}/metrics/current", { params: { path: { id: environmentId } }, signal })),
    refetchInterval: 10_000,
  });

/** Retention and alert thresholds of resource usage. Administrators only. */
export const metricsSettingsQuery = queryOptions({
  queryKey: ["settings", "metrics"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/settings/metrics", { signal })),
});

/** The parts of container-forest on every host and the current self-update run (ADR-0027). Administrators only. */
export const systemUpdateQuery = queryOptions({
  queryKey: ["system-update"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/system/update", { signal })),
});

/** What can be installed, from GitHub; the aggregator keeps it a few minutes. */
export const systemReleasesQuery = queryOptions({
  queryKey: ["system-update", "releases"],
  queryFn: async ({ signal }) => unwrap(await api.GET("/api/system/update/releases", { signal })),
  staleTime: 5 * 60_000,
});

/** The active self-update run, or the newest finished one; null before the first. */
export const updateRunQuery = queryOptions({
  queryKey: ["system-update", "run"],
  queryFn: async ({ signal }) => {
    const { data, error, response } = await api.GET("/api/system/update/run", { signal });
    if (response.status === 404) {
      return null;
    }

    return unwrap({ data, error, response });
  },
});

import { useMutation, useQueryClient } from "@tanstack/react-query";
import { api, unwrap } from "./client";
import { deploymentsQuery, stackFilesKey, stackQuery } from "./queries";
import type { EditStackFilesRequest } from "@/features/compose/draft";

/** Commits the Compose tab's edits (ADR-0028), or with dryRun only says what the commit would change. A commit is deployed. */
export function useEditStackFilesMutation(stackId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    gcTime: 0,
    mutationFn: async (request: EditStackFilesRequest) =>
      unwrap(await api.PUT("/api/stacks/{id}/files", { params: { path: { id: stackId } }, body: request })),
    onSuccess: (result) =>
      result.committed
        ? Promise.all([
            queryClient.invalidateQueries({ queryKey: stackFilesKey(stackId) }),
            queryClient.invalidateQueries({ queryKey: deploymentsQuery(stackId).queryKey }),
            queryClient.invalidateQueries({ queryKey: stackQuery(stackId).queryKey }),
          ])
        : undefined,
  });
}

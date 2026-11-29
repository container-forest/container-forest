import { useMutation, useQueryClient } from "@tanstack/react-query";
import { api, unwrap } from "./client";
import { deploymentsQuery, stackSecretsKey } from "./queries";
import type { components } from "./schema.gen";

export type RevealSecretRequest = components["schemas"]["RevealSecretRequest"];
export type EditSecretRequest = components["schemas"]["EditSecretRequest"];

// A stack's secrets in the panel (ADR-0020). Revealed plain text and edits are secrets: the mutations keep nothing
// after use (gcTime 0), and the plain text lives only in the state of the component that shows it.

/** Decrypts one file at a commit; the request carries a fresh identity confirmation. */
export function useRevealSecretMutation(stackId: string) {
  return useMutation({
    gcTime: 0,
    mutationFn: async (request: RevealSecretRequest) =>
      unwrap(await api.POST("/api/stacks/{id}/secrets/reveal", { params: { path: { id: stackId } }, body: request })),
  });
}

/** Encrypts and commits an edit, or with dryRun only says what the commit would change. A commit is deployed. */
export function useEditSecretMutation(stackId: string) {
  const queryClient = useQueryClient();
  return useMutation({
    gcTime: 0,
    mutationFn: async (request: EditSecretRequest) =>
      unwrap(await api.PUT("/api/stacks/{id}/secrets", { params: { path: { id: stackId } }, body: request })),
    onSuccess: (result) =>
      result.committed
        ? Promise.all([
            queryClient.invalidateQueries({ queryKey: stackSecretsKey(stackId) }),
            queryClient.invalidateQueries({ queryKey: deploymentsQuery(stackId).queryKey }),
          ])
        : undefined,
  });
}

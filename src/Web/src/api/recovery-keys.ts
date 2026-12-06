import { useMutation, useQueryClient } from "@tanstack/react-query";
import { api, unwrap } from "./client";
import type { components } from "./schema.gen";
import { recoveryKeysQuery } from "./queries";

export type RegisterRecoveryKeyRequest = components["schemas"]["RegisterRecoveryKeyRequest"];
export type ReencryptionRequest = components["schemas"]["ReencryptionRequestBody"];

/** Registers a public key with a fresh identity confirmation (ADR-0024). */
export function useRegisterRecoveryKeyMutation() {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: async (request: RegisterRecoveryKeyRequest) => unwrap(await api.POST("/api/recovery-keys", { body: request })),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: recoveryKeysQuery.queryKey }),
  });
}

export function useRemoveRecoveryKeyMutation() {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: async ({ id, confirmation }: { id: string; confirmation: string }) =>
      unwrap(await api.POST("/api/recovery-keys/{id}/remove", { params: { path: { id } }, body: { confirmation } })),
    onSuccess: () => queryClient.invalidateQueries({ queryKey: recoveryKeysQuery.queryKey }),
  });
}

/** A dry run or a run of the re-encryption; the result says per repository branch what changed. */
export function useReencryptMutation() {
  return useMutation({
    mutationFn: async (request: ReencryptionRequest) => unwrap(await api.POST("/api/reencryptions", { body: request })),
  });
}

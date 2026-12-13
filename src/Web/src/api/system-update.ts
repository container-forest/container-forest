import { useMutation, useQueryClient } from "@tanstack/react-query";
import { api, unwrap } from "./client";
import { systemUpdateQuery, updateRunQuery } from "./queries";
import type { components } from "./schema.gen";

export type UpdateRun = components["schemas"]["UpdateRunResponse"];
export type UpdateRunItem = components["schemas"]["UpdateRunItemResponse"];
export type SystemHost = components["schemas"]["SystemHostResponse"];
export type SystemComponentInfo = components["schemas"]["SystemComponentResponse"];
export type SystemComponent = components["schemas"]["SystemComponent"];
export type UpdateChannel = components["schemas"]["UpdateChannel"];
export type StartUpdateRunRequest = components["schemas"]["StartUpdateRunRequest"];
export type SystemReleases = components["schemas"]["SystemReleasesResponse"];

/** Every change of a run answers with the run: it replaces the polled copy at once. */
function useRunMutation<T>(request: (variables: T) => Promise<UpdateRun>) {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: request,
    onSuccess: (run) => {
      queryClient.setQueryData(updateRunQuery.queryKey, run);
      void queryClient.invalidateQueries({ queryKey: systemUpdateQuery.queryKey, exact: true });
    },
  });
}

/** Plans a run; nothing changes on the hosts until its first step starts. */
export function useStartUpdateRunMutation() {
  return useRunMutation(async (body: StartUpdateRunRequest) => unwrap(await api.POST("/api/system/update/runs", { body })));
}

/** Starts the current step, or tries again what failed in it. */
export function useStartUpdateStepMutation() {
  return useRunMutation(async ({ id, uploadBackup }: { id: string; uploadBackup?: boolean }) =>
    unwrap(await api.POST("/api/system/update/runs/{id}/step", { params: { path: { id } }, body: { uploadBackup: uploadBackup ?? false } })),
  );
}

export function useAdvanceUpdateRunMutation() {
  return useRunMutation(async (id: string) => unwrap(await api.POST("/api/system/update/runs/{id}/advance", { params: { path: { id } } })));
}

export function useSkipUpdateItemMutation() {
  return useRunMutation(async ({ id, sequence }: { id: string; sequence: number }) =>
    unwrap(await api.POST("/api/system/update/runs/{id}/items/{sequence}/skip", { params: { path: { id, sequence } } })),
  );
}

export function useCancelUpdateRunMutation() {
  return useRunMutation(async (id: string) => unwrap(await api.POST("/api/system/update/runs/{id}/cancel", { params: { path: { id } } })));
}

export function useCompleteUpdateRunMutation() {
  return useRunMutation(async ({ id, deleteBackup }: { id: string; deleteBackup: boolean }) =>
    unwrap(await api.POST("/api/system/update/runs/{id}/complete", { params: { path: { id } }, body: { deleteBackup } })),
  );
}

export function useDeleteUpdateBackupMutation() {
  return useRunMutation(async (id: string) =>
    unwrap(await api.POST("/api/system/update/runs/{id}/delete-backup", { params: { path: { id } } })),
  );
}

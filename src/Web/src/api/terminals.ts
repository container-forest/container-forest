import { useMutation, useQueryClient } from "@tanstack/react-query";
import { api, unwrap } from "./client";
import { openTerminalsQuery } from "./queries";

/** An administrator closes someone's terminal: an exec is hung up, an attach detaches. */
export function useCloseTerminalMutation() {
  const queryClient = useQueryClient();

  return useMutation({
    mutationFn: async (terminalId: string) =>
      unwrap(await api.DELETE("/api/terminals/{terminalId}", { params: { path: { terminalId } } })),
    onSettled: () => queryClient.invalidateQueries({ queryKey: openTerminalsQuery.queryKey }),
  });
}

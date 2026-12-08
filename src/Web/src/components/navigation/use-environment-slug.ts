import { useParams } from "@tanstack/react-router";

/** The slug of the environment the open page is in; only for components shown under `/env/$env`. */
export function useEnvironmentSlug(): string {
  return useParams({ from: "/_authed/env/$env" }).env;
}

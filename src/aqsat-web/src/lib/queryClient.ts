import { QueryClient } from "@tanstack/react-query";

/** Server state for the risk feature (docs Phase 2A §22) — TanStack Query is already a dependency.
 * One shared client, default stale time 30s so tab switches don't refetch the whole dashboard.
 *
 * Lives in its own module (rather than being created in main.tsx) so non-React code — the auth
 * store's logout / organization switch — can clear cached server state too. Otherwise the caches
 * are keyed by endpoint only and the next organization's screens would read the previous one's
 * cached payload. */
export const queryClient = new QueryClient({
  defaultOptions: { queries: { staleTime: 30_000, retry: 1 } },
});

import { MutationCache, QueryCache, QueryClient } from "@tanstack/react-query";
import {
  ApiRequestError,
  isImpersonationRevokedError,
  isTenantDeactivatedError,
} from "@/lib/api-client";
import { editionSurface } from "@/lib/edition-surface";

// The terminal-route paths and the router arrive from the entry via configureEditionSurface, not from an
// import: this module is shared by both entries, and statically importing `@/routes` dragged the whole
// SaaS route table — including every billing screen — into the private bundle.
function handleGlobalError(error: unknown) {
  const surface = editionSurface();
  const routes = surface.terminalRoutes ?? {};
  const current = surface.getCurrentPath?.();
  if (!surface.navigate || current === undefined) return;

  // Both terminal states share the same shape: once they trip, *every* request fails the same way, so
  // this hook fires from many queries/mutations at once. We route from the first occurrence and no-op the
  // rest by guarding on the current location. The dead token is intentionally NOT cleared here — clearing
  // flips isAuthenticated false and lets ProtectedRoute race us to /login; the terminal pages clear it on
  // their "Back to sign in" action.
  if (isTenantDeactivatedError(error)) {
    const path = routes.tenantDeactivated;
    if (!path || current === path) return;
    surface.navigate(path, { replace: true });
    return;
  }

  if (isImpersonationRevokedError(error)) {
    const path = routes.impersonationEnded;
    if (!path || current === path) return;
    // Surface the dev-only rejection reason on the page when present; prod
    // blanks it, so the page copy must stand on its own without it.
    const reason =
      error instanceof ApiRequestError && typeof error.problem?.reason === "string"
        ? error.problem.reason
        : undefined;
    surface.navigate(path, { replace: true, state: { reason } });
  }
}

export const queryClient = new QueryClient({
  queryCache: new QueryCache({ onError: handleGlobalError }),
  mutationCache: new MutationCache({ onError: handleGlobalError }),
  defaultOptions: {
    queries: {
      retry: (failureCount, error) => {
        if (error instanceof ApiRequestError && (error.status === 401 || error.status === 403)) {
          return false;
        }
        return failureCount < 2;
      },
      staleTime: 30_000,
      refetchOnWindowFocus: false,
    },
  },
});

import type { NavSpec } from "@/components/layout/nav-data";
// Type-only: the palette imports this module at runtime, so a value import here would be a cycle. The
// type is erased, which is exactly what lets the entry hand the palette fully-typed commands.
import type { ActionItem } from "@/components/command-palette/command-palette-dialog";
import type { ReactNode } from "react";

/**
 * What the running entry declares about itself, set once before React mounts.
 *
 * This is NOT an edition switch read at request time and it is NOT a feature flag: nothing branches on
 * `"private" === edition` anywhere in the app. Each entry hands its own entry points to a plain
 * parameter — the SaaS `main.tsx` registers the billing screens and the terminal-state banners, the
 * private `main.private.tsx` registers none of them — and the module that would otherwise have to import
 * both variants reads what was handed to it.
 *
 * The reason it exists at all is a bundling fact: `lib/query-client.ts` and `app-shell.tsx` are shared by
 * both entries, and before this they statically imported the SaaS route table and the billing banner.
 * That pulled every screen the private delivery is supposed to prove it does not contain straight into
 * its initial chunk. `scripts/check-private-bundle.mjs` is what caught it.
 */
export type TerminalRoutes = {
  /** Where a deactivated-tenant 403 sends the user. Absent on a build with no deactivation guard. */
  tenantDeactivated?: string;
  /** Where a revoked impersonation grant sends the user. Absent without an admin app to impersonate from. */
  impersonationEnded?: string;
};

/**
 * What the palette hands to an entry's command factory: its own namespace-bound translator and its
 * navigate-and-close helper. Passing them in keeps the command definitions out of the shared component
 * while still using the palette's real behaviour rather than a reimplementation of it.
 */
export type PaletteContext = {
  t: (key: string) => string;
  go: (path: string) => () => void;
};

export type EditionSurface = {
  /** Sidebar / mobile-nav entries appended to the `operations` section. */
  navExtras?: NavSpec[];
  /** Sidebar / mobile-nav entries appended to the `system` section. */
  systemNavExtras?: NavSpec[];
  /** Banners rendered above the shell (subscription expiry, impersonation). */
  banners?: ReactNode;
  /** Commands appended to the palette's navigation group. Absent on a build with no billing screens. */
  paletteCommands?: (ctx: PaletteContext) => ActionItem[];
  /** Route paths that exist in this build's route table, for the global error handler. */
  terminalRoutes?: TerminalRoutes;
  /** Wired by the entry to the data router: read the current path (the error handler runs outside React). */
  getCurrentPath?: () => string;
  /** Wired by the entry to the data router: navigate. */
  navigate?: (to: string, options?: { replace?: boolean; state?: unknown }) => void;
};

let surface: EditionSurface = {};

/** Called once, by the entry, before `createRoot(...).render`. */
export function configureEditionSurface(next: EditionSurface): void {
  surface = next;
}

/**
 * Merges in what becomes known later — the data router is created in `routes.tsx`, after the entry module
 * has run — without discarding what the entry registered.
 */
export function extendEditionSurface(patch: EditionSurface): void {
  surface = { ...surface, ...patch };
}

export function editionSurface(): EditionSurface {
  return surface;
}

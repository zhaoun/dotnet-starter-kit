import enCommon from "@/locales/en-US/common.private.json";
import enAuth from "@/locales/en-US/auth.private.json";
import enNotifications from "@/locales/en-US/notifications.json";

type Catalog = Record<string, string>;

/**
 * The private/on-prem catalog registry. `vite.private.config.ts` aliases `@/locales/catalogs` here, so
 * this is a build-time substitution and not a runtime switch.
 *
 * It exists because a translation file is part of the delivered artifact. Three things are removed, and
 * each removal is about bytes that ship, not about what renders:
 *
 *   * `common` / `commandPalette` / `settings` use `.private` variants with the subscription, wallet,
 *     invoice, expiry-banner, impersonation-banner and tenant-deactivated keys stripped. Filtering at
 *     runtime would not help — the full JSON would still be in the bundle — so the variants are separate
 *     files generated from the originals, and `scripts/check-private-bundle.mjs` asserts the result.
 *   * `subscription` is absent entirely: its screens and endpoints are not in this edition.
 *   * `overview` is absent: the private landing page uses the billing-free `system` catalog, so loading
 *     the SaaS overview catalog would ship billing strings for nothing.
 *
 * `auth` and `notifications` are unchanged — nothing in them is edition-specific.
 */
export const eagerCatalogs = {
  common: enCommon,
  auth: enAuth,
  notifications: enNotifications,
} satisfies Record<string, Catalog>;

export const lazyCatalogs = {
  settings: () => import("@/locales/en-US/settings.private.json"),
  identity: () => import("@/locales/en-US/identity.json"),
  activity: () => import("@/locales/en-US/activity.json"),
  catalog: () => import("@/locales/en-US/catalog.json"),
  tickets: () => import("@/locales/en-US/tickets.json"),
  files: () => import("@/locales/en-US/files.json"),
  audits: () => import("@/locales/en-US/audits.json"),
  commandPalette: () => import("@/locales/en-US/commandPalette.private.json"),
  system: () => import("@/locales/en-US/system.json"),
  chat: () => import("@/locales/en-US/chat.json"),
  health: () => import("@/locales/en-US/health.json"),
  // Modules.Ai is Core plane: the assistant ships in both editions, so its catalog is not stripped.
  ai: () => import("@/locales/en-US/ai.json"),
  extensions: () => import("@/locales/en-US/extensions.json"),
} satisfies Record<string, () => Promise<{ default: Catalog }>>;

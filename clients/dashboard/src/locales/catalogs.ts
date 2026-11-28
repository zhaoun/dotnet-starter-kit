import enCommon from "@/locales/en-US/common.json";
import enAuth from "@/locales/en-US/auth.json";
import enNotifications from "@/locales/en-US/notifications.json";

type Catalog = Record<string, string>;

// en-US catalogs the app shell renders with (layout, sign-in, banners, notification bell). They
// ship in the main bundle so the first paint never waits on a catalog.
export const eagerCatalogs = {
  common: enCommon,
  auth: enAuth,
  notifications: enNotifications,
} satisfies Record<string, Catalog>;

// en-US catalogs only route pages use. Each is its own small chunk, loaded by loadNamespaces()
// in parallel with the page's chunk (see `lazyNamed` in src/routes.tsx), so the page never
// renders before its text is there.
//
// To add a namespace: add its en-US JSON here (or to eagerCatalogs when the shell uses it) and
// list it on the routes that use it. `resources`, the namespace list and the t() key types all
// derive from these two maps. Its pt-BR file (optional) is picked up by src/locales/pt-BR.ts; a
// namespace or key pt-BR lacks renders in English through fallbackChain.
export const lazyCatalogs = {
  settings: () => import("@/locales/en-US/settings.json"),
  identity: () => import("@/locales/en-US/identity.json"),
  overview: () => import("@/locales/en-US/overview.json"),
  subscription: () => import("@/locales/en-US/subscription.json"),
  activity: () => import("@/locales/en-US/activity.json"),
  catalog: () => import("@/locales/en-US/catalog.json"),
  tickets: () => import("@/locales/en-US/tickets.json"),
  files: () => import("@/locales/en-US/files.json"),
  audits: () => import("@/locales/en-US/audits.json"),
  commandPalette: () => import("@/locales/en-US/commandPalette.json"),
  system: () => import("@/locales/en-US/system.json"),
  chat: () => import("@/locales/en-US/chat.json"),
  health: () => import("@/locales/en-US/health.json"),
  ai: () => import("@/locales/en-US/ai.json"),
  extensions: () => import("@/locales/en-US/extensions.json"),
} satisfies Record<string, () => Promise<{ default: Catalog }>>;

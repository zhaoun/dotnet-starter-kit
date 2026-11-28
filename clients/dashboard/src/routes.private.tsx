import { lazy, Suspense, type ComponentType } from "react";
import { createBrowserRouter, Navigate } from "react-router-dom";
import { useTranslation } from "react-i18next";
import { AppShell } from "@/components/layout/app-shell";
import { ProtectedRoute } from "@/auth/protected-route";
import { RouteError } from "@/components/route-error";
import { Skeleton } from "@/components/ui/skeleton";
import { cn } from "@/lib/cn";
import { loadNamespaces, type LazyNamespace } from "@/i18n";
import { extendEditionSurface } from "@/lib/edition-surface";

// ─────────────────────────────────────────────────────────────────────────
// PRIVATE route table.
//
// The shape is the SaaS one — same lazyNamed helper, same shell, same guards — minus four things, and
// each absence is load-bearing rather than cosmetic:
//
//   * subscription / wallet / invoices / invoice-detail — the billing module is not in this build
//   * tenant-deactivated — the deactivation guard is platform middleware this build does not contain
//   * impersonation-ended — there is no vendor admin app to hand a token to this one
//   * the SaaS overview page — it renders billing usage widgets
//
// A route that is not imported here is not in the emitted bundle, which is what
// scripts/check-private-bundle.mjs asserts against the built output.
// ─────────────────────────────────────────────────────────────────────────

function lazyNamed<T extends Record<string, unknown>, K extends keyof T>(
  importer: () => Promise<T>,
  name: K,
  namespaces: readonly LazyNamespace[] = [],
) {
  return lazy(async () => {
    const [mod] = await Promise.all([importer(), loadNamespaces(namespaces)]);
    return { default: mod[name] as ComponentType<unknown> };
  });
}

// Private sign-in: no tenant field, no demo-account picker. See src/pages/private/login.tsx.
const LoginPage = lazyNamed(() => import("@/pages/private/login"), "LoginPage");
const ForgotPasswordPage = lazyNamed(
  () => import("@/pages/private/forgot-password"),
  "ForgotPasswordPage",
);
const ResetPasswordPage = lazyNamed(
  () => import("@/pages/auth/reset-password"),
  "ResetPasswordPage",
);
const ConfirmEmailPage = lazyNamed(
  () => import("@/pages/auth/confirm-email"),
  "ConfirmEmailPage",
);

const PrivateOverviewPage = lazyNamed(
  () => import("@/pages/private/overview"),
  "PrivateOverviewPage",
  ["system"],
);
const LicensePage = lazyNamed(() => import("@/pages/private/license"), "LicensePage", ["system"]);
const SystemPage = lazyNamed(() => import("@/pages/private/system"), "SystemPage", ["system"]);
const SandboxMonitoringPage = lazyNamed(
  () => import("@/pages/private/sandbox-monitoring"),
  "SandboxMonitoringPage",
  ["system"],
);
const ExtensionsPage = lazyNamed(() => import("@/pages/private/extensions"), "ExtensionsPage", ["extensions"]);
const BackupPage = lazyNamed(() => import("@/pages/private/backup"), "BackupPage", ["system"]);

const ActivityPage = lazyNamed(() => import("@/pages/activity"), "ActivityPage", ["activity", "audits"]);
const BrandsPage = lazyNamed(() => import("@/pages/catalog/brands"), "BrandsPage", ["catalog"]);
const CategoriesPage = lazyNamed(() => import("@/pages/catalog/categories"), "CategoriesPage", ["catalog"]);
const ProductsPage = lazyNamed(() => import("@/pages/catalog/products"), "ProductsPage", ["catalog"]);
const ProductDetailPage = lazyNamed(() => import("@/pages/catalog/product-detail"), "ProductDetailPage", ["catalog", "files"]);
const NotFoundPage = lazyNamed(() => import("@/pages/not-found"), "NotFoundPage");
const SettingsLayout = lazyNamed(() => import("@/pages/settings/settings-layout"), "SettingsLayout", ["settings"]);
const ProfileSettings = lazyNamed(() => import("@/pages/settings/profile"), "ProfileSettings", ["settings", "files"]);
const SecuritySettings = lazyNamed(() => import("@/pages/settings/security"), "SecuritySettings", ["settings"]);
const BrandingSettings = lazyNamed(() => import("@/pages/settings/branding"), "BrandingSettings", ["settings"]);
const AppearanceSettings = lazyNamed(() => import("@/pages/settings/appearance"), "AppearanceSettings", ["settings"]);
const NotificationsSettings = lazyNamed(() => import("@/pages/settings/notifications"), "NotificationsSettings", ["settings"]);
const ApiKeysSettings = lazyNamed(() => import("@/pages/settings/api-keys"), "ApiKeysSettings", ["settings"]);
const HealthPage = lazyNamed(() => import("@/pages/health"), "HealthPage", ["health"]);
const AuditsPage = lazyNamed(() => import("@/pages/audits"), "AuditsPage", ["audits"]);
const TicketsPage = lazyNamed(() => import("@/pages/tickets/tickets"), "TicketsPage", ["tickets"]);
const TicketDetailPage = lazyNamed(() => import("@/pages/tickets/ticket-detail"), "TicketDetailPage", ["tickets"]);
const TrashPage = lazyNamed(() => import("@/pages/system/trash"), "TrashPage", ["system"]);
const SessionsPage = lazyNamed(() => import("@/pages/system/sessions"), "SessionsPage", ["system"]);
const UsersPage = lazyNamed(() => import("@/pages/identity/users"), "UsersPage", ["identity"]);
const UserDetailPage = lazyNamed(() => import("@/pages/identity/user-detail"), "UserDetailPage", ["identity"]);
const RolesPage = lazyNamed(() => import("@/pages/identity/roles"), "RolesPage", ["identity"]);
const RoleDetailPage = lazyNamed(() => import("@/pages/identity/role-detail"), "RoleDetailPage", ["identity"]);
const GroupsPage = lazyNamed(() => import("@/pages/identity/groups"), "GroupsPage", ["identity"]);
const GroupDetailPage = lazyNamed(() => import("@/pages/identity/group-detail"), "GroupDetailPage", ["identity"]);
const MyFilesPage = lazyNamed(() => import("@/pages/files/my-files"), "MyFilesPage", ["files"]);
const ChatPage = lazyNamed(() => import("@/pages/chat/chat-page"), "ChatPage", ["chat"]);
// Modules.Ai is Core plane — the assistant is delivered in both editions, so it is declared here
// too rather than handed to the shell by the SaaS entry.
const AiPage = lazyNamed(() => import("@/pages/ai"), "AiPage", ["ai"]);

function RouteFallback() {
  const { t } = useTranslation("common");
  return (
    <div className={cn("space-y-6 fsh-enter")} role="status" aria-busy="true">
      <span className="sr-only">{t("list.loading")}</span>
      <div className="space-y-2">
        <Skeleton className="h-3 w-24" />
        <Skeleton className="h-8 w-64" />
        <Skeleton className="h-3 w-96 max-w-full" />
      </div>
      <Skeleton className="h-32 w-full rounded-[20px]" />
    </div>
  );
}

function withSuspense(node: React.ReactNode) {
  return <Suspense fallback={<RouteFallback />}>{node}</Suspense>;
}

export const router = createBrowserRouter([
  {
    path: "/login",
    element: withSuspense(<LoginPage />),
    errorElement: <RouteError />,
  },
  {
    path: "/forgot-password",
    element: withSuspense(<ForgotPasswordPage />),
    errorElement: <RouteError />,
  },
  {
    path: "/reset-password",
    element: withSuspense(<ResetPasswordPage />),
    errorElement: <RouteError />,
  },
  {
    path: "/confirm-email",
    element: withSuspense(<ConfirmEmailPage />),
    errorElement: <RouteError />,
  },
  {
    element: <ProtectedRoute />,
    errorElement: <RouteError />,
    children: [
      {
        element: <AppShell />,
        errorElement: <RouteError />,
        children: [
          { index: true, element: withSuspense(<PrivateOverviewPage />) },
          { path: "license", element: withSuspense(<LicensePage />) },
          { path: "system", element: withSuspense(<SystemPage />) },
          { path: "system/sandbox", element: withSuspense(<SandboxMonitoringPage />) },
          { path: "system/extensions", element: withSuspense(<ExtensionsPage />) },
          { path: "backup", element: withSuspense(<BackupPage />) },
          { path: "activity", element: withSuspense(<ActivityPage />) },
          { path: "system/health", element: withSuspense(<HealthPage />) },
          { path: "system/audits", element: withSuspense(<AuditsPage />) },
          { path: "system/trash", element: withSuspense(<TrashPage />) },
          { path: "system/sessions", element: withSuspense(<SessionsPage />) },
          { path: "files", element: withSuspense(<MyFilesPage />) },
          { path: "chat", element: withSuspense(<ChatPage />) },
          { path: "chat/:channelId", element: withSuspense(<ChatPage />) },
          { path: "ai", element: withSuspense(<AiPage />) },
          { path: "tickets", element: withSuspense(<TicketsPage />) },
          { path: "tickets/:ticketId", element: withSuspense(<TicketDetailPage />) },
          { path: "identity", element: <Navigate to="/identity/users" replace /> },
          { path: "identity/users", element: withSuspense(<UsersPage />) },
          { path: "identity/users/:userId", element: withSuspense(<UserDetailPage />) },
          { path: "identity/roles", element: withSuspense(<RolesPage />) },
          { path: "identity/roles/:roleId", element: withSuspense(<RoleDetailPage />) },
          { path: "identity/groups", element: withSuspense(<GroupsPage />) },
          { path: "identity/groups/:groupId", element: withSuspense(<GroupDetailPage />) },
          { path: "catalog", element: <Navigate to="/catalog/brands" replace /> },
          { path: "catalog/brands", element: withSuspense(<BrandsPage />) },
          { path: "catalog/categories", element: withSuspense(<CategoriesPage />) },
          { path: "catalog/products", element: withSuspense(<ProductsPage />) },
          {
            path: "catalog/products/:productId",
            element: withSuspense(<ProductDetailPage />),
          },
          {
            path: "settings",
            element: withSuspense(<SettingsLayout />),
            children: [
              { index: true, element: <Navigate to="profile" replace /> },
              { path: "profile", element: withSuspense(<ProfileSettings />) },
              { path: "security", element: withSuspense(<SecuritySettings />) },
              { path: "appearance", element: withSuspense(<AppearanceSettings />) },
              { path: "branding", element: withSuspense(<BrandingSettings />) },
              { path: "notifications", element: withSuspense(<NotificationsSettings />) },
              { path: "api-keys", element: withSuspense(<ApiKeysSettings />) },
            ],
          },
        ],
      },
    ],
  },
  { path: "*", element: withSuspense(<NotFoundPage />) },
]);

// Same contract as the SaaS router: query-client reaches routing through the surface, so this file is not
// imported by shared code. The private entry registered no terminal routes, so a deactivated-tenant or
// revoked-impersonation error simply has nowhere to go — and no middleware in this build can produce one.
extendEditionSurface({
  navigate: (to, options) => {
    void router.navigate(to, options);
  },
  getCurrentPath: () => router.state.location.pathname,
});

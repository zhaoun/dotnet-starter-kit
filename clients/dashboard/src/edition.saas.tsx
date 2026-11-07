import { CreditCard, Receipt, Wallet } from "lucide-react";
import { ExpiryBanner } from "@/components/layout/expiry-banner";
import { ImpersonationBanner } from "@/components/layout/impersonation-banner";
import type { NavSpec } from "@/components/layout/nav-data";
import { configureEditionSurface } from "@/lib/edition-surface";

/**
 * The SaaS entry's contribution to the shared shell. Imported for its side effects as the FIRST import
 * of `main.tsx` — ES module imports evaluate in source order, which is what makes this run before
 * `@/App` pulls in the modules that read the surface.
 *
 * Everything registered here is a SaaS affordance the on-prem build has neither a backend for nor a screen
 * for: subscription expiry (the billing module plus the tenant validity middleware) and vendor
 * impersonation (the admin app). Registering them here instead of importing them inside `app-shell.tsx`
 * and `nav-data.ts` is what keeps those shared modules from dragging the billing screens into the private
 * bundle.
 */
const saasNavExtras: NavSpec[] = [
  { to: "/subscription", labelKey: "nav.subscription", icon: CreditCard, perm: "Permissions.Billing.View" },
  { to: "/wallet", labelKey: "nav.wallet", icon: Wallet, perm: "Permissions.Billing.View" },
  { to: "/invoices", labelKey: "nav.invoices", icon: Receipt, perm: "Permissions.Billing.View" },
];

configureEditionSurface({
  banners: (
    <>
      <ImpersonationBanner />
      <ExpiryBanner />
    </>
  ),
  navExtras: saasNavExtras,
  paletteCommands: ({ t, go }) => [
    {
      id: "nav-invoices",
      label: t("nav.invoices.label"),
      hint: t("nav.invoices.hint"),
      Icon: Receipt,
      keywords: t("keywords.nav-invoices").split(" "),
      perform: go("/invoices"),
      perm: "Permissions.Billing.View",
    },
  ],
  terminalRoutes: {
    tenantDeactivated: "/tenant-deactivated",
    impersonationEnded: "/impersonation-ended",
  },
});

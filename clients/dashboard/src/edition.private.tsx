import { Boxes, Puzzle } from "lucide-react";
import type { ParseKeys } from "i18next";
import { configureEditionSurface } from "@/lib/edition-surface";

const MANAGE_EXTENSIONS = "Permissions.System.AiExtensions.Manage";

// Private-only navigation. This key exists only in the private `common` variants; the assertion keeps the
// shared NavSpec contract typed against the SaaS source catalog without shipping this label to SaaS.
const sandboxNavLabel = "nav.sandboxMonitoring" as ParseKeys<"common">;

// Imported by main.private.tsx before the shared shell evaluates nav-data.ts. The SaaS entry never imports
// this module, so neither these routes nor their navigation entries can leak into that edition.
configureEditionSurface({
  systemNavExtras: [
    {
      to: "/system/sandbox",
      labelKey: sandboxNavLabel,
      icon: Boxes,
      perm: "Permissions.System.Sandbox.View",
    },
    {
      to: "/system/extensions",
      labelKey: "nav.extensions",
      icon: Puzzle,
      perm: MANAGE_EXTENSIONS,
    },
  ],
});

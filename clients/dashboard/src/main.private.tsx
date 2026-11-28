// Side-effect import first: registers private-only navigation before the shared shell reads nav-data.ts.
import "@/edition.private";
import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { App } from "@/App.private";
import { env, loadRuntimeConfig } from "@/env";
import { initI18n } from "@/i18n";
import "@/styles/globals.css";

// Private/on-prem entry. Deliberately does NOT import the impersonation handoff: the admin app that
// would hand it a token is not part of this delivery, and importing the helper would pull the
// cross-app session stash into the bundle.
await loadRuntimeConfig();

// i18n boots AFTER config so fallbackLng can read the per-deployment default; the persisted/detected
// locale still wins over it.
await initI18n(env.defaultLanguage);

const rootElement = document.getElementById("root");
if (!rootElement) {
  throw new Error("Root element '#root' not found");
}

createRoot(rootElement).render(
  <StrictMode>
    <App />
  </StrictMode>,
);

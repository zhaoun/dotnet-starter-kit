import { defineConfig, loadEnv, type Plugin } from "vite";
import react from "@vitejs/plugin-react";
import tailwindcss from "@tailwindcss/vite";
import fs from "node:fs";
import path from "node:path";

// PRIVATE / on-prem build of the SAME dashboard codebase.
//
// Why a second config instead of a second app: the private edition reuses every core screen
// (identity, files, chat, tickets, catalog, audits, sessions, settings, health) and only differs in
// which routes exist, which runtime config is served, and what the entry imports. A separate app would
// fork all of that shared UI.
//
// Why this is a build boundary rather than a runtime switch: `index.private.html` reaches only
// `src/main.private.tsx`, which reaches only `src/routes.private.tsx`. Nothing that is never imported is
// bundled, so the subscription / wallet / invoice / tenant screens are absent from the emitted
// JavaScript — assertable with `scripts/check-private-bundle.mjs`, not merely "hidden".
export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), "");
  const apiBase = env.VITE_API_BASE_URL ?? "https://localhost:7040";

  // Dev only, same trick as the SaaS config: serve the runtime config with apiBase pointed straight at
  // the private API so SSE / SignalR do not hold connections on the Vite origin.
  const devDirectApiConfig: Plugin = {
    name: "fsh-private-dev-direct-api-config",
    apply: "serve",
    configureServer(server) {
      server.middlewares.use((req, _res, next) => {
        // Vite's dev HTML fallback defaults to index.html (the SaaS entry). The production build pins
        // index.private.html through rolldownOptions.input; mirror that choice in dev so private routes
        // and route-mocked tests exercise the private router rather than silently booting SaaS.
        const [pathname, query] = (req.url ?? "").split("?");
        if (
          req.method === "GET" &&
          req.headers.accept?.includes("text/html") &&
          !pathname.startsWith("/@") &&
          !pathname.startsWith("/src/") &&
          !pathname.startsWith("/node_modules/") &&
          !path.extname(pathname)
        ) {
          req.url = `/index.private.html${query ? `?${query}` : ""}`;
        }
        next();
      });
      server.middlewares.use((req, res, next) => {
        const url = req.url ?? "";
        if (url !== "/config.json" && !url.startsWith("/config.json?")) {
          next();
          return;
        }
        let base: Record<string, unknown> = {};
        try {
          base = JSON.parse(
            fs.readFileSync(path.resolve(import.meta.dirname, "public.private/config.json"), "utf8"),
          ) as Record<string, unknown>;
        } catch {
          // Fall back to defaults if the file is missing/unreadable.
        }
        res.setHeader("Content-Type", "application/json");
        res.setHeader("Cache-Control", "no-store");
        res.end(JSON.stringify({ ...base, apiBase }));
      });
    },
  };

  return {
    plugins: [devDirectApiConfig, react(), tailwindcss()],
    resolve: {
      // Insertion order matters: Vite turns this object into an ordered alias list, and the catalog
      // specifier must be claimed before the general "@" prefix.
      //
      // The catalog registry is the one thing an edition must decide at build time: a translation file for
      // a screen this build does not ship is still bytes in the delivered artifact. Everything else the
      // private build omits, it omits by not importing.
      alias: {
        "@/locales/catalogs": path.resolve(import.meta.dirname, "src/locales/catalogs.private.ts"),
        "@/locales/pt-BR": path.resolve(import.meta.dirname, "src/locales/pt-BR.private.ts"),
        "@/locales/zh-CN": path.resolve(import.meta.dirname, "src/locales/zh-CN.private.ts"),
        "@": path.resolve(import.meta.dirname, "./src"),
      },
    },
    // A separate public dir: the SaaS artifact ships demoMode/defaultTenant in its config.json, and
    // those are not values a private deployment should ever serve even briefly.
    publicDir: path.resolve(import.meta.dirname, "public.private"),
    build: {
      outDir: path.resolve(import.meta.dirname, "dist.private"),
      emptyOutDir: true,
      // Explicit, and it stays explicit: the private artifact is delivered to a customer network and
      // must not carry a path back to our sources. The SaaS build leaves this at the Vite default.
      sourcemap: false,
      rolldownOptions: {
        input: path.resolve(import.meta.dirname, "index.private.html"),
        output: {
          codeSplitting: {
            groups: [
              { name: "vendor", test: /node_modules[\\/]/, tags: ["$initial"], priority: 2 },
              { name: "app", tags: ["$initial"], priority: 1 },
            ],
          },
        },
      },
      chunkSizeWarningLimit: 600,
    },
    server: {
      port: 5175,
      strictPort: true,
      proxy: {
        "/api": { target: apiBase, changeOrigin: true, secure: false, ws: true },
        "/openapi": { target: apiBase, changeOrigin: true, secure: false },
        "/scalar": { target: apiBase, changeOrigin: true, secure: false },
        "/health": { target: apiBase, changeOrigin: true, secure: false },
      },
    },
  };
});

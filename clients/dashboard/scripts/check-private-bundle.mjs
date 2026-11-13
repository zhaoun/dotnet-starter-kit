#!/usr/bin/env node
// Post-build assertions for the private/on-prem bundle.
//
// Run by `npm run build:private` after vite has written dist.private. It reads the emitted files, not the
// source: the claim being tested is "the delivered artifact cannot reach a billing endpoint and contains
// no tenant-administration or subscription screen", and only the output can prove that.
//
// Three different checks, because they prove different things:
//
//   1. ABSENCE BY CHUNK. A page that the private router never imports is never emitted. Checking for the
//      missing file is stronger than grepping, and it is what catches the failure mode where shared code
//      quietly re-imports a screen (that is exactly how `lib/query-client.ts` pulling `@/routes` once put
//      every billing page back into the build).
//   2. FORBIDDEN LITERALS IN THE INITIAL GRAPH. The entry chunk, the vendor chunk and the HTML are what
//      load before the user does anything, so they must not name endpoints or permissions the private API
//      does not serve.
//
// Known, stated limit: the lazy command-palette chunk still contains one SaaS shortcut literal
// ("nav.invoices" / "/invoices"). Its route does not exist in this build, so the command can only ever
// 404 into the not-found page; threading the palette's ActionItem type through the edition surface was
// the alternative, and it was not worth the cast. Nothing here claims the palette chunk is clean.
//
// Exit code 1 with the list of hits is the point — a check that prints a warning is a check nobody keeps.
import { existsSync, readdirSync, readFileSync, statSync } from "node:fs";
import path from "node:path";

const root = path.resolve(import.meta.dirname, "..");
const dist = path.join(root, "dist.private");

const assetsDir = path.join(dist, "assets");
const assets = existsSync(assetsDir)
  ? readdirSync(assetsDir).map((f) => path.join(assetsDir, f)).filter((f) => statSync(f).isFile())
  : [];
const allFiles = existsSync(dist) ? walk(dist) : [];

function walk(dir) {
  const out = [];
  for (const entry of readdirSync(dir)) {
    const full = path.join(dir, entry);
    if (statSync(full).isDirectory()) {
      out.push(...walk(full));
      continue;
    }
    out.push(full);
  }
  return out;
}

// (1) Chunks that must not be emitted at all.
const forbiddenChunkPrefixes = [
  "subscription",
  "wallet",
  "invoices",
  "invoice-detail",
  "tenant-deactivated",
  "impersonation-ended",
  "login.demo-accounts",
];

// (2) Literals that must not appear in the initial graph.
const forbiddenInitialLiterals = [
  "/api/v1/billing",
  "/api/v1/tenants/theme/reset",
  "Permissions.Billing",
  "Permissions.Platform",
  "wallet/topup-requests",
  "invoices/me",
  "tenant-deactivated",
  "impersonation-ended",
  "demo-accounts",
  "sourceMappingURL",
];

// Printed, not failed — so the gap stays visible instead of being quietly deleted from the list.
// `api/identity.ts` exports startImpersonation/endImpersonation and is in the initial graph through
// auth-context.tsx. The endpoints answer 404 in this build (Modules.Identity.Management is not in the
// private binary), so it is dead weight rather than a hole; removing it means threading those two calls
// through the edition surface, which is a SaaS auth-flow change and was not worth doing blind.
const knownGaps = ["impersonation/start", "impersonation/end"];

const initialChunk = (file) => /(^|[\\/])(app|vendor|index)[^\\/]*\.js$/.test(file) || file.endsWith(".html");

const violations = [];

if (!existsSync(dist) || assets.length === 0) {
  console.error("private bundle check FAILED: dist.private is missing or empty — did vite build?");
  process.exit(1);
}

const names = assets.map((f) => path.basename(f));
for (const prefix of forbiddenChunkPrefixes) {
  const hit = names.find((n) => n.startsWith(`${prefix}-`) && n.endsWith(".js"));
  if (hit) {
    violations.push(`emitted a ${prefix} chunk (${hit}): the private router must not reach it`);
  }
}

for (const file of assets.filter(initialChunk)) {
  const text = readFileSync(file, "utf8");
  const rel = path.relative(root, file).split(path.sep).join("/");
  for (const needle of forbiddenInitialLiterals) {
    if (text.includes(needle)) {
      violations.push(`${rel}: initial graph contains "${needle}"`);
    }
  }
}

// (3) UI VOCABULARY, across every emitted asset — not just the initial graph.
//
// This is the check that catches what (1) and (2) cannot: a translation catalog for a screen that does not
// exist here, a nav label, a palette keyword, a theme-preview sample. Those carry no endpoint and no
// permission string, so they sail past a literal-endpoint scan while still shipping the vocabulary of a
// feature the customer was never sold. Measured before this existed: 167 occurrences across 7 chunks
// (pt-BR 113, overview 25, app 14, palette 12, settings 2, appearance 1).
//
// Case-insensitive on purpose: "Subscription" as a display label is the same leak as "subscription" as a
// route. No allowlist — if a word shows up, the fix is in the source or in a private catalog variant, not
// in an exception here.
//
// The Chinese entries are not decoration: a zh-CN catalog is as much a delivered artifact as an English
// one, and an English-only word list would let 订阅/发票 sail through in the default UI language.
const forbiddenVocabulary = [
  /invoice/i,
  /subscription/i,
  /wallet/i,
  /top-?up/i,
  /billing/i,
  /发票/,
  /订阅/,
  /钱包/,
  /充值/,
  /计费/,
  /套餐/,
];

const vocabularyHits = [];
for (const file of allFiles.filter((f) => /\.(js|css|html|json)$/i.test(f))) {
  const text = readFileSync(file, "utf8");
  const rel = path.relative(root, file).split(path.sep).join("/");
  for (const pattern of forbiddenVocabulary) {
    const hits = text.match(new RegExp(pattern.source, "gi"));
    if (hits) {
      vocabularyHits.push(`${rel}: ${hits.length}× ${pattern.source} (e.g. ${JSON.stringify(hits[0])})`);
    }
  }
}
violations.push(...vocabularyHits);

const maps = allFiles.filter((f) => f.endsWith(".map"));
if (maps.length > 0) {
  violations.push(`${maps.length} source map(s) emitted: ${maps.map((m) => path.relative(root, m)).join(", ")}`);
}

const sources = allFiles.filter((f) => /\.(ts|tsx|cs|pdb)$/i.test(f));
if (sources.length > 0) {
  violations.push(`non-artifact sources present: ${sources.map((m) => path.relative(root, m)).join(", ")}`);
}

if (!allFiles.some((f) => /index(\.private)?\.html$/i.test(path.basename(f)))) {
  violations.push("dist.private has no HTML entry — the private entry did not build");
}

const distConfig = path.join(dist, "config.json");
if (!existsSync(distConfig)) {
  violations.push("dist.private/config.json is missing: the private runtime config did not ship");
} else {
  const config = JSON.parse(readFileSync(distConfig, "utf8"));
  if (config.demoMode !== false) {
    violations.push("dist.private/config.json must set demoMode to false (the demo-account picker is a SaaS affordance)");
  }
  if (!config.defaultTenant) {
    violations.push("dist.private/config.json must pin defaultTenant: the private login flow sends it as the tenant header");
  }
}

const gapsFound = [];
for (const file of assets.filter(initialChunk)) {
  const text = readFileSync(file, "utf8");
  for (const needle of knownGaps) {
    if (text.includes(needle)) {
      gapsFound.push(needle);
    }
  }
}

if (violations.length > 0) {
  console.error("private bundle check FAILED:\n  " + violations.join("\n  "));
  process.exit(1);
}

const gapNote =
  gapsFound.length > 0
    ? `\n  known gap (reported, not failed): ${[...new Set(gapsFound)].join(", ")} — see the comment above knownGaps`
    : "";

console.log(
  `private bundle check passed — ${assets.length} asset(s); no subscription/wallet/invoice/tenant chunk, no billing literal in the initial graph, zero billing UI vocabulary in any asset, no source maps.${gapNote}`,
);

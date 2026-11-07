// The private edition's pt-BR bundle. `vite.private.config.ts` aliases `@/locales/pt-BR` here.
//
// Same reasoning as catalogs.private.ts, one level down: the SaaS aggregator globs EVERY pt-BR catalog
// eagerly, so a namespace whose screens this edition does not ship would still be delivered as bytes.
// The negations drop those namespaces outright; the second glob supplies filtered replacements for the
// three namespaces that are shared but carry billing keys (common / commandPalette / settings).
//
// A namespace absent here renders in English through the fallback chain, which is the documented
// behaviour for a missing pt-BR catalog — so dropping one degrades gracefully rather than breaking.
const files = import.meta.glob<Record<string, string>>(
  [
    "./pt-BR/*.json",
    "!./pt-BR/subscription.json",
    "!./pt-BR/overview.json",
    "!./pt-BR/common.json",
    "!./pt-BR/commandPalette.json",
    "!./pt-BR/settings.json",
    "!./pt-BR/auth.json",
  ],
  { eager: true, import: "default" },
);

const replacements = import.meta.glob<Record<string, string>>(
  [
    "./pt-BR.private/common.json",
    "./pt-BR.private/commandPalette.json",
    "./pt-BR.private/settings.json",
    "./pt-BR.private/auth.json",
  ],
  { eager: true, import: "default" },
);

function namespaceOf(file: string, prefix: string): string {
  return file.slice(prefix.length, -".json".length);
}

export default {
  ...Object.fromEntries(
    Object.entries(files).map(([file, catalog]) => [namespaceOf(file, "./pt-BR/"), catalog]),
  ),
  ...Object.fromEntries(
    Object.entries(replacements).map(([file, catalog]) => [namespaceOf(file, "./pt-BR.private/"), catalog]),
  ),
};

// The private edition's zh-CN bundle. `vite.private.config.ts` aliases `@/locales/zh-CN` here.
//
// Same reasoning as pt-BR.private.ts: the SaaS aggregator globs EVERY zh-CN catalog eagerly, so a
// namespace this edition does not ship would still be delivered as bytes. The negations drop those
// namespaces outright; the second glob supplies the billing-free replacements for the four
// namespaces that are shared but carry billing vocabulary (common / commandPalette / settings / auth).
//
// A namespace absent here renders in English through the fallback chain, which is the documented
// behaviour for a missing translation catalog — so dropping one degrades gracefully rather than
// breaking.
const files = import.meta.glob<Record<string, string>>(
  [
    "./zh-CN/*.json",
    "!./zh-CN/subscription.json",
    "!./zh-CN/overview.json",
    "!./zh-CN/common.json",
    "!./zh-CN/commandPalette.json",
    "!./zh-CN/settings.json",
    "!./zh-CN/auth.json",
  ],
  { eager: true, import: "default" },
);

const replacements = import.meta.glob<Record<string, string>>(
  [
    "./zh-CN.private/common.json",
    "./zh-CN.private/commandPalette.json",
    "./zh-CN.private/settings.json",
    "./zh-CN.private/auth.json",
  ],
  { eager: true, import: "default" },
);

function namespaceOf(file: string, prefix: string): string {
  return file.slice(prefix.length, -".json".length);
}

export default {
  ...Object.fromEntries(
    Object.entries(files).map(([file, catalog]) => [namespaceOf(file, "./zh-CN/"), catalog]),
  ),
  ...Object.fromEntries(
    Object.entries(replacements).map(([file, catalog]) => [namespaceOf(file, "./zh-CN.private/"), catalog]),
  ),
};

import { readdirSync, readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { expect, test } from "@playwright/test";

// en-US is the source catalog; everything else is a translation of it. A key a translation lacks is
// read from en-US at runtime (fallback-chain.spec.ts), so what breaks the UI is the other
// direction — a translated key nothing renders (an orphan, usually a renamed or deleted en-US key)
// — and a translation whose placeholders drift from the English.
const localeDir = (locale: string) =>
  fileURLToPath(new URL(`../../src/locales/${locale}`, import.meta.url));

const load = (locale: string, ns: string): Record<string, string> =>
  JSON.parse(readFileSync(`${localeDir(locale)}/${ns}.json`, "utf8"));

// A contributor who adds a namespace without a translation ships no file at all for it.
const loadTranslation = (locale: string, ns: string): Record<string, string> => {
  try {
    return load(locale, ns);
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code === "ENOENT") return {};
    throw error;
  }
};

const catalogFiles = (locale: string): string[] =>
  readdirSync(localeDir(locale))
    .filter((f) => f.endsWith(".json"))
    .map((f) => f.replace(/\.json$/, ""))
    .sort();

// One entry per shipped namespace. Add new namespaces here as each wave lands.
const NAMESPACES = ["common", "auth", "settings", "identity", "overview", "subscription", "activity", "catalog", "tickets", "files", "audits", "commandPalette", "notifications", "system", "chat", "health", "ai", "extensions"];

// en-US keeps an `{ns}.private.json` beside the SaaS catalog for every namespace the on-prem
// edition ships with billing keys removed. Those are edition variants, not namespaces, so the
// completeness check looks past them; the private-aggregate tests below read them by name.
const NAMESPACE_FILE = (name: string): boolean => !name.endsWith(".private");
const PRIVATE_VARIANTS = ["common", "auth", "settings", "commandPalette"];

// The two translations are held to different bars. pt-BR may lag behind en-US — a key it lacks
// renders in English, which is the documented behaviour. zh-CN is the shipped deployment default,
// so a key it lacks would drop English mid-sentence in the default UI; it has to be complete.
const translations = [
  { tag: "pt-BR", complete: false },
  { tag: "zh-CN", complete: true },
] as const;

// The variables a value interpolates. i18next resolves `{{name}}` and `{{count, number}}` alike, so
// the variable name is taken up to the first comma and the formatter ignored.
const placeholders = (value: string): string[] =>
  [...value.matchAll(/{{\s*([^},]+?)\s*(?:,[^}]*)?}}/g)].map((m) => m[1]).sort();

test.describe("i18n catalog parity", () => {
  // The list above is hand-maintained, so it can drift from what actually ships: a namespace
  // file added without an entry here escapes every parity assertion below. This is the
  // completeness check that makes the hand-maintained list safe to keep.
  test("the namespace list covers every catalog file on disk", () => {
    expect(catalogFiles("en-US").filter(NAMESPACE_FILE)).toEqual([...NAMESPACES].sort());
  });

  for (const { tag, complete } of translations) {
    test(`every ${tag} catalog file has an en-US counterpart`, () => {
      expect(catalogFiles(tag).filter((ns) => !NAMESPACES.includes(ns))).toEqual([]);
    });

    for (const ns of NAMESPACES) {
      test(`${ns}: ${tag} has no key en-US lacks`, () => {
        const en = load("en-US", ns);
        const orphans = Object.keys(loadTranslation(tag, ns)).filter((key) => !(key in en));
        expect(orphans).toEqual([]);
      });

      if (complete) {
        test(`${ns}: ${tag} covers every en-US key`, () => {
          const en = load("en-US", ns);
          const translated = loadTranslation(tag, ns);
          expect(Object.keys(en).filter((key) => !(key in translated))).toEqual([]);
        });
      }

      test(`${ns}: en-US and ${tag} interpolate the same variables`, () => {
        const en = load("en-US", ns);
        const other = loadTranslation(tag, ns);
        const divergent = Object.keys(en)
          .filter((key) => typeof en[key] === "string" && typeof other[key] === "string")
          .map((key) => ({ key, source: placeholders(en[key]), target: placeholders(other[key]) }))
          .filter(({ source, target }) => source.join("|") !== target.join("|"));

        expect(divergent).toEqual([]);
      });
    }
  }

  // The private edition's zh-CN catalogs are derived from the SaaS ones, so a drift between the
  // derived file and its en-US private counterpart means the on-prem build either ships a key the
  // screens never render or falls back to English on a screen it does ship.
  for (const ns of PRIVATE_VARIANTS) {
    test(`${ns}.private: zh-CN keys match the en-US private variant exactly`, () => {
      const expected = Object.keys(load("en-US", `${ns}.private`));
      const actual = Object.keys(loadTranslation("zh-CN.private", ns));
      expect(actual).toEqual(expected);
    });
  }
});

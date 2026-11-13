import { expect, test } from "@playwright/test";
import { readdirSync, readFileSync } from "node:fs";
import path from "node:path";

// en-US is the source catalog; everything else is a translation of it. Read via fs (cwd = the admin
// app dir) to avoid ESM JSON import-attribute rules.
const readCatalog = (locale: string, ns: string): Record<string, string> =>
  JSON.parse(readFileSync(path.resolve("src/locales", locale, `${ns}.json`), "utf8"));

// A contributor who adds a namespace without a translation ships no file at all for it.
const readTranslation = (locale: string, ns: string): Record<string, string> => {
  try {
    return readCatalog(locale, ns);
  } catch (error) {
    if ((error as NodeJS.ErrnoException).code === "ENOENT") return {};
    throw error;
  }
};

const catalogFiles = (locale: string): string[] =>
  readdirSync(path.resolve("src/locales", locale))
    .filter((f) => f.endsWith(".json"))
    .map((f) => f.replace(/\.json$/, ""))
    .sort();

const namespaces = ["common", "nav", "auth", "settings", "sessions", "users", "roles", "impersonation", "billing", "tenants", "webhooks", "audits", "notifications", "health", "ai", "dashboard"];

// The two translations are held to different bars. pt-BR may lag behind en-US — a key it lacks
// renders in English, which is the documented behaviour (fallback-chain.spec.ts). zh-CN is the
// shipped deployment default, so a key it lacks would drop English mid-sentence in the default UI;
// it has to be complete.
const translations = [
  { tag: "pt-BR", complete: false },
  { tag: "zh-CN", complete: true },
] as const;

// The variables a value interpolates.
const placeholders = (value: string): string[] =>
  [...value.matchAll(/{{\s*([^},]+?)\s*(?:,[^}]*)?}}/g)].map((m) => m[1]).sort();

test.describe("catalog parity", () => {
  // The list above is hand-maintained, so it can drift from what actually ships: a namespace
  // file added without an entry here escapes every parity assertion below. This is the
  // completeness check that makes the hand-maintained list safe to keep.
  test("the namespace list covers every catalog file on disk", () => {
    expect(catalogFiles("en-US")).toEqual([...namespaces].sort());
  });

  for (const { tag, complete } of translations) {
    test(`every ${tag} catalog file has an en-US counterpart`, () => {
      expect(catalogFiles(tag).filter((ns) => !namespaces.includes(ns))).toEqual([]);
    });

    for (const ns of namespaces) {
      test(`${ns}: ${tag} has no key en-US lacks`, () => {
        const en = readCatalog("en-US", ns);
        const orphans = Object.keys(readTranslation(tag, ns)).filter((key) => !(key in en));
        expect(orphans).toEqual([]);
      });

      if (complete) {
        test(`${ns}: ${tag} covers every en-US key`, () => {
          const en = readCatalog("en-US", ns);
          const translated = readTranslation(tag, ns);
          expect(Object.keys(en).filter((key) => !(key in translated))).toEqual([]);
        });
      }

      // A translation that drops or renames an interpolation renders the placeholder as literal
      // text ("你好, {{name}}") or silently loses the value, and neither shows up as a missing key.
      // i18next resolves `{{name}}` and `{{count, number}}` alike, so the variable name is taken up
      // to the first comma and the formatter ignored.
      test(`${ns}: en-US and ${tag} interpolate the same variables`, () => {
        const en = readCatalog("en-US", ns);
        const other = readTranslation(tag, ns);
        const divergent = Object.keys(en)
          .filter((key) => typeof en[key] === "string" && typeof other[key] === "string")
          .map((key) => ({ key, source: placeholders(en[key]), target: placeholders(other[key]) }))
          .filter(({ source, target }) => source.join("|") !== target.join("|"));

        expect(divergent).toEqual([]);
      });
    }
  }
});

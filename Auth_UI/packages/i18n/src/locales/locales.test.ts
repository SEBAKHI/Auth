import { describe, expect, it } from "vitest"

import { ar } from "./ar"
import { en } from "./en"
import { fa } from "./fa"
import { fr } from "./fr"
import { tr } from "./tr"
import { ur } from "./ur"
import { zh } from "./zh"

/**
 * Guards catalog parity: every locale must mirror en.ts exactly (the
 * TranslationResources type enforces this at compile time too — this test
 * exists so a failure lists the offending keys) and must keep the same
 * {{placeholder}} tokens so interpolation never silently breaks.
 */

type Tree = Record<string, unknown>

const locales: Record<string, Tree> = { ar, tr, fr, zh, ur, fa }

function collectKeys(obj: Tree, prefix = ""): string[] {
  return Object.entries(obj).flatMap(([key, value]) => {
    const path = prefix ? `${prefix}.${key}` : key
    return typeof value === "string"
      ? [path]
      : collectKeys(value as Tree, path)
  })
}

function leafAt(obj: Tree, path: string): string | undefined {
  let node: unknown = obj
  for (const part of path.split(".")) {
    if (typeof node !== "object" || node === null) return undefined
    node = (node as Tree)[part]
  }
  return typeof node === "string" ? node : undefined
}

function placeholders(value: string): string[] {
  return [...value.matchAll(/\{\{(\w+)\}\}/g)].map((m) => m[1]).sort()
}

/** An i18next plural form's suffix: CLDR's six categories. */
const PLURAL_FORM = /_(zero|one|two|few|many|other)$/

/**
 * The placeholders a key must keep. In a plural form {{count}} is the form's own to show or leave out:
 * i18next passes it whatever the text says, and a language writes some forms as a word (Arabic's
 * "ثانيتين", two seconds), so only the other placeholders must match.
 */
function placeholdersOf(key: string, value: string): string[] {
  const all = placeholders(value)
  return PLURAL_FORM.test(key) ? all.filter((name) => name !== "count") : all
}

const enKeys = collectKeys(en as Tree)

describe("plural forms", () => {
  // A plural key carries all six CLDR forms in en, so every locale, which mirrors en, can write each
  // form its language uses: Arabic uses all six (OI-329 F7).
  it("carry all six forms", () => {
    const families = new Set(enKeys.filter((key) => PLURAL_FORM.test(key)).map((key) => key.replace(PLURAL_FORM, "")))
    expect(families.size).toBeGreaterThan(0)
    const incomplete = [...families].filter((family) =>
      ["zero", "one", "two", "few", "many", "other"].some((form) => !enKeys.includes(`${family}_${form}`))
    )
    expect(incomplete).toEqual([])
  })
})

const applicationSources = import.meta.glob(
  [
    "../../../../apps/**/*.{ts,tsx}",
    "../../../../packages/**/*.{ts,tsx}",
    "!../../../../**/*.test.{ts,tsx}",
    "!../../../../**/*.d.ts",
  ],
  { eager: true, query: "?raw", import: "default" }
) as Record<string, string>

describe.each(Object.entries(locales))("locale %s", (_name, locale) => {
  const localeKeys = new Set(collectKeys(locale))

  it("contains every key from en", () => {
    const missing = enKeys.filter((key) => !localeKeys.has(key))
    expect(missing).toEqual([])
  })

  it("contains no keys absent from en", () => {
    const enSet = new Set(enKeys)
    const extra = [...localeKeys].filter((key) => !enSet.has(key))
    expect(extra).toEqual([])
  })

  it("preserves interpolation placeholders", () => {
    const broken = enKeys.filter((key) => {
      const enValue = leafAt(en as Tree, key)
      const localeValue = leafAt(locale, key)
      if (enValue === undefined || localeValue === undefined) return false
      return placeholdersOf(key, enValue).join(",") !== placeholdersOf(key, localeValue).join(",")
    })
    expect(broken).toEqual([])
  })
})

describe("Jwt:KeyId (S12)", () => {
  it("has no label in any language: every signing key is named by its thumbprint, never by a setting", () => {
    for (const tree of [en as Tree, ...Object.values(locales)]) {
      const keys = new Set(collectKeys(tree))
      expect(keys.has("systemSettings.jwt.keyId")).toBe(false)
      expect(keys.has("systemSettings.jwt.keyIdHint")).toBe(false)
    }
  })
})

describe("translation key usage", () => {
  it("defines every literal key passed to t() in application source", () => {
    const knownKeys = new Set(enKeys)
    const missing = new Set<string>()
    const literalTranslationCall = /\bt\(\s*["']([\w.-]+)["']/g

    for (const source of Object.values(applicationSources)) {
      for (const match of source.matchAll(literalTranslationCall)) {
        const key = match[1]
        // A plural family is called by its base key, with a count: i18next picks the form (OI-329 F7).
        if (!knownKeys.has(key) && !knownKeys.has(`${key}_other`)) missing.add(key)
      }
    }

    expect([...missing].sort()).toEqual([])
  })
})

describe("IP data attribution (S25)", () => {
  // CC BY 4.0 asks for the attribution as published: the two names, each the
  // text of its link, are the same in every language; only the sentence around
  // them is translated. A translation that drops a tag drops a link.
  it.each(Object.entries({ en, ...locales }))(
    "%s keeps both linked names exactly as published",
    (_, catalog) => {
      const line = leafAt(catalog, "auth.ipDataAttribution") ?? ""
      expect(line).toContain("<provider>IP Geolocation by DB-IP</provider>")
      expect(line).toContain("<license>CC BY 4.0</license>")
      expect(line.match(/<\/?[a-z]+>/g)).toHaveLength(4)
    }
  )
})

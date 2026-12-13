import { afterEach, describe, expect, it, vi } from "vitest"

/**
 * A language the caller prefers (the account bar's frames, for the language of the page
 * around them, OI-321): it comes ahead of the stored one and of an application's hint, one
 * bundle is fetched, the one shown, and nothing is stored. A hidden language still opens in
 * English. The module picks its language when imported, so each case imports it fresh.
 *
 * Deliberate break: have `initI18n` ignore `preferred` (the first case turns red).
 */

/** Records which language modules were imported, the strings and the date-fns locale alike. */
function trackImports() {
  const imported: string[] = []
  for (const [specifier, name] of [
    ["./locales/fr", "strings:fr"],
    ["./locales/ar", "strings:ar"],
    ["date-fns/locale/fr", "dates:fr"],
    ["date-fns/locale/ar", "dates:ar"],
  ] as const) {
    vi.doMock(specifier, async (importOriginal) => {
      imported.push(name)
      return importOriginal()
    })
  }
  return imported
}

afterEach(() => {
  window.sessionStorage.clear()
  window.localStorage.clear()
  window.history.replaceState(null, "", "/")
  document.documentElement.lang = ""
  document.documentElement.dir = ""
  vi.doUnmock("./locales/fr")
  vi.doUnmock("./locales/ar")
  vi.doUnmock("date-fns/locale/fr")
  vi.doUnmock("date-fns/locale/ar")
  vi.resetModules()
})

describe("initI18n with a preferred language", () => {
  it("opens in it over the stored one, fetches its bundle alone, and stores nothing", async () => {
    window.localStorage.setItem("auth.language", "fr")
    const imported = trackImports()

    const { initI18n } = await import("./index")
    const i18n = await initI18n("ar")

    expect(i18n.language).toBe("ar")
    expect(i18n.hasResourceBundle("ar", "translation")).toBe(true)
    expect(i18n.hasResourceBundle("fr", "translation")).toBe(false)
    expect(document.documentElement.lang).toBe("ar")
    expect(document.documentElement.dir).toBe("rtl")
    expect([...imported].sort()).toEqual(["dates:ar", "strings:ar"])
    expect(window.localStorage.getItem("auth.language")).toBe("fr")
  })

  it("comes ahead of an application's flow hint too", async () => {
    window.history.replaceState(null, "", "/login?ui_locales=fr")
    const { captureEntryHints } = await import("./flow-hints")
    captureEntryHints({ pendingRequest: null, clientId: null, continuation: "never" })

    const { initI18n } = await import("./index")
    const i18n = await initI18n("ar")

    expect(i18n.language).toBe("ar")
  })

  it("opens in English when it is hidden, and fetches nothing", async () => {
    window.localStorage.setItem("auth.languages.hidden", JSON.stringify(["ar"]))
    window.localStorage.setItem("auth.language", "fr")
    const imported = trackImports()

    const { initI18n } = await import("./index")
    const i18n = await initI18n("ar")

    expect(i18n.language).toBe("en")
    expect(document.documentElement.dir).toBe("ltr")
    expect(imported).toEqual([])
    expect(window.localStorage.getItem("auth.language")).toBe("fr")
  })

  it("leaves the order as it was when none is preferred", async () => {
    window.localStorage.setItem("auth.language", "fr")
    const imported = trackImports()

    const { initI18n } = await import("./index")
    const i18n = await initI18n(null)

    expect(i18n.language).toBe("fr")
    expect([...imported].sort()).toEqual(["dates:fr", "strings:fr"])
  })
})

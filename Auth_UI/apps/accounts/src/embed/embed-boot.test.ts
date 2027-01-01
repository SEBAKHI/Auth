import { afterEach, describe, expect, it, vi } from "vitest"

import { API_BASE_URL } from "@authsystem/api/env"

import type { ApplicationBranding, PlatformBranding } from "./embed-api"
import { applyBranding, embedThemePlan, keepPlatformHeaderSize } from "./embed-boot"

/**
 * Which appearance the bar's frames wear (OI-324): the application's own when it has one, as
 * its sign-in pages apply and cache it; the platform's otherwise; the platform's header icon
 * size in every case.
 *
 * Deliberate breaks: let the header icon size follow the application's appearance (the header
 * size case of `applyBranding` turns red); drop the forgetting of an application without an
 * appearance (the forget case turns red).
 */

const PLATFORM = { platformName: "AuthSystem", theme: { radius: "large", headerIconSize: "small" } } as PlatformBranding
const APP_THEME = {
  radius: "none",
  theme: { preset: "custom", light: "#0a7d32", dark: "#2fbf5f" },
  headerIconSize: "default",
}
const fulfilled = (value: ApplicationBranding | null): PromiseSettledResult<ApplicationBranding | null> => ({
  status: "fulfilled",
  value,
})
const PLATFORM_PLAN = { kind: "apply", scope: null, config: { radius: "large", headerIconSize: "small" } }

describe("embedThemePlan", () => {
  it("wears the application's own appearance as its sign-in pages do: its configuration, kept under its code", () => {
    expect(embedThemePlan(PLATFORM, "crm", fulfilled({ name: "Crm", theme: APP_THEME } as ApplicationBranding))).toMatchObject({
      kind: "apply",
      scope: "crm",
      config: { radius: "none", theme: { preset: "custom", light: "#0a7d32", dark: "#2fbf5f" }, headerIconSize: "default" },
    })
  })

  it("takes from the platform each choice the application leaves to it, and its saved ones without the platform's", () => {
    const application = fulfilled({ name: "Crm", theme: APP_THEME, themeOwnChoices: ["theme"] } as ApplicationBranding)
    const own = { preset: "custom", light: "#0a7d32", dark: "#2fbf5f" }
    expect(embedThemePlan(PLATFORM, "crm", application)).toMatchObject({
      kind: "apply",
      scope: "crm",
      // The header icon size is not one of them: its frame takes it apart (`keepPlatformHeaderSize`).
      config: { radius: "large", theme: own, headerIconSize: "default" },
    })
    const without = embedThemePlan(null, "crm", application)
    expect(without).toMatchObject({ kind: "apply", config: { radius: "none", theme: own } })
    expect(without).not.toHaveProperty("scope")
  })

  it.each([
    ["the page names no application", null, null],
    ["IAM does not know the application, or switched it off (404)", "nobody", fulfilled(null)],
    ["the application has no appearance of its own", "plain", fulfilled({ name: "Plain", theme: null } as ApplicationBranding)],
  ])("wears the platform's when %s", (_, clientId, application) => {
    expect(embedThemePlan(PLATFORM, clientId, application)).toMatchObject(PLATFORM_PLAN)
  })

  it("keeps the application's cached look, else the platform's, when its read failed or a panel made none", () => {
    for (const application of [{ status: "rejected", reason: new Error("429") } as const, null]) {
      expect(embedThemePlan(PLATFORM, "crm", application)).toMatchObject({ kind: "cached", scope: "crm", fallback: PLATFORM_PLAN })
    }
  })

  it("does without the platform's answer where it can", () => {
    expect(embedThemePlan(null, "crm", fulfilled({ name: "Crm", theme: APP_THEME } as ApplicationBranding))).toMatchObject({
      kind: "apply",
      scope: "crm",
    })
    expect(embedThemePlan(null, "plain", fulfilled({ name: "Plain", theme: null } as ApplicationBranding))).toBeNull()
    expect(embedThemePlan(null, null, null)).toBeNull()
  })
})

describe("keepPlatformHeaderSize", () => {
  afterEach(() => document.documentElement.removeAttribute("style"))

  it("sets the platform's header icon size on the document, the default while it is not known", () => {
    keepPlatformHeaderSize({ headerIconSize: "small" } as PlatformBranding["theme"])
    expect(document.documentElement.style.getPropertyValue("--header-button")).toBe("2.25rem")
    expect(document.documentElement.style.getPropertyValue("--header-icon")).toBe("1rem")
    keepPlatformHeaderSize(undefined)
    expect(document.documentElement.style.getPropertyValue("--header-button")).toBe("2.5rem")
  })
})

describe("applyBranding", () => {
  afterEach(() => {
    vi.unstubAllGlobals()
    window.localStorage.clear()
    document.documentElement.removeAttribute("style")
  })

  function serve(application: ApplicationBranding | null) {
    const fetchMock = vi.fn<(url: string, init?: RequestInit) => Promise<Response>>(async (url) => {
      const body = url.endsWith("/Platform/branding") ? PLATFORM : application
      return new Response(JSON.stringify(body ?? { code: "Application.NotFound" }), {
        status: body ? 200 : 404,
        headers: { "content-type": "application/json" },
      })
    })
    vi.stubGlobal("fetch", fetchMock)
    return fetchMock
  }

  it("keeps the platform's header icon size under the application's look", async () => {
    serve({ name: "Crm", theme: APP_THEME } as ApplicationBranding)
    await applyBranding("crm", false)
    expect(document.documentElement.style.getPropertyValue("--header-button")).toBe("2.25rem")
  })

  it("follows the platform's copy this browser keeps when the platform's read fails", async () => {
    const css = () => document.getElementById("platform-theme")?.textContent ?? ""
    serve({ name: "Crm", theme: APP_THEME, themeOwnChoices: ["theme"] } as ApplicationBranding)
    await applyBranding("crm", false)
    await vi.waitFor(() => expect(css()).toContain("--radius:0.875rem;"))

    document.getElementById("platform-theme")!.remove()
    vi.spyOn(console, "error").mockImplementation(() => {})
    vi.stubGlobal("fetch", async (url: string) =>
      url.endsWith("/Platform/branding")
        ? new Response(null, { status: 503 })
        : Response.json({ name: "Crm", theme: APP_THEME, themeOwnChoices: ["theme"] })
    )
    await applyBranding("crm", false)
    await vi.waitFor(() => expect(css()).toContain("--radius:0.875rem;"))
  })

  it("dresses a panel as its bar when the platform cannot be read and this browser remembers nothing", async () => {
    const css = () => document.getElementById("platform-theme")?.textContent ?? ""
    vi.spyOn(console, "error").mockImplementation(() => {})
    document.getElementById("platform-theme")?.remove()
    vi.stubGlobal("fetch", async (url: string) =>
      url.endsWith("/Platform/branding")
        ? new Response(null, { status: 503 })
        : Response.json({ name: "Crm", theme: APP_THEME, themeOwnChoices: ["theme"] })
    )
    await applyBranding("crm", false)
    await vi.waitFor(() => expect(css()).toContain("--radius:0;"))
    const bar = css()

    // Its own document: nothing of the bar's reaches it but what the browser keeps.
    document.getElementById("platform-theme")!.remove()
    await applyBranding("crm", true)
    await vi.waitFor(() => expect(css()).toBe(bar))
  })

  it("forgets the cached look of an application now known to have none", async () => {
    window.localStorage.setItem("auth.ui.theme-css:app:plain", JSON.stringify({ key: "k", css: "x", at: 1 }))
    serve({ name: "Plain", theme: null } as ApplicationBranding)
    await applyBranding("plain", false)
    expect(window.localStorage.getItem("auth.ui.theme-css:app:plain")).toBeNull()
  })

  it("reads the application's branding from the bar alone: a panel wears the look the bar cached", async () => {
    const fetchMock = serve({ name: "Crm", theme: APP_THEME } as ApplicationBranding)
    const asked = () => fetchMock.mock.calls.map(([url]) => url)
    await applyBranding("crm", true)
    expect(asked()).toEqual([`${API_BASE_URL}/api/v1/Platform/branding`])

    // Nor where the platform cannot be read, while this browser keeps its branding or the application's look.
    vi.spyOn(console, "error").mockImplementation(() => {})
    for (const kept of ["the platform's branding", "the application's look"]) {
      if (kept === "the application's look") {
        window.localStorage.clear()
        window.localStorage.setItem("auth.ui.theme-css:app:crm", JSON.stringify({ key: "k", css: "x", at: 1 }))
      }
      fetchMock.mockClear()
      fetchMock.mockResolvedValue(new Response(null, { status: 503 }))
      await applyBranding("crm", true)
      expect(asked(), kept).toEqual([`${API_BASE_URL}/api/v1/Platform/branding`])
    }
  })
})

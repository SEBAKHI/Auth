import { afterEach, describe, expect, it, vi } from "vitest"

/**
 * The side-effect module main.tsx imports second, right after zod-jitless, before
 * anything that reads the address: importing it reads the hints off the address
 * the tab arrived at and takes them off it, before anything else (the router
 * above all) reads that address.
 */
describe("capture-entry-hints", () => {
  afterEach(() => {
    window.sessionStorage.clear()
    window.history.replaceState(null, "", "/")
    vi.resetModules()
  })

  it("keeps the arrival's hints and leaves the address without them", async () => {
    window.history.replaceState(null, "", "/profile?ui_locales=fa&ui_theme=dark&tab=security")

    await import("./capture-entry-hints")
    const { readFlowHints } = await import("@authsystem/i18n/flow-hints")

    expect(readFlowHints()).toEqual({ language: "fa", theme: "dark" })
    expect(window.location.search).toBe("?tab=security")
  })

  it("notes the word of a phone app's sign-in for its request, and leaves it on the address", async () => {
    const search = `?client_id=shop&auth_request=${"a".repeat(64)}&sign_in_only=true`
    window.history.replaceState(null, "", `/login${search}&ui_locales=ar`)

    await import("./capture-entry-hints")
    const { getValidReturnTo } = await import("@authsystem/auth/return-to")
    const { isSignInOnly } = await import("@authsystem/auth/sign-in-only")

    expect(isSignInOnly(getValidReturnTo(search))).toBe(true)
    expect(window.location.search).toBe(search)
  })
})

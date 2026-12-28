import { beforeEach, describe, expect, it, vi } from "vitest"

vi.mock("@authsystem/api/env", () => ({
  API_BASE_URL: "https://api.example.com",
}))

const HANDLE = "a".repeat(64)
const OTHER = "b".repeat(64)
const REQUEST = `https://api.example.com/api/v1/auth/authorize/resume?client_id=shop&auth_request=${HANDLE}`
const LEGACY = "https://api.example.com/api/v1/auth/authorize?client_id=shop&state=xyz"
const ARRIVAL = `?client_id=shop&auth_request=${HANDLE}&sign_in_only=true`

// A page load each time: the word noted in memory goes with the document.
async function load() {
  vi.resetModules()
  return {
    ...(await import("./sign-in-only")),
    ...(await import("./return-to")),
  }
}

beforeEach(() => {
  window.sessionStorage.clear()
})

describe("the word of a phone app's sign-in", () => {
  it("holds for the request it came with, and for no other and for none", async () => {
    const { noteSignInOnly, isSignInOnly } = await load()

    noteSignInOnly(REQUEST, ARRIVAL)

    expect(isSignInOnly(REQUEST)).toBe(true)
    expect(isSignInOnly(REQUEST.replace(HANDLE, OTHER))).toBe(false)
    expect(isSignInOnly(null)).toBe(false)
  })

  it("holds for each of two requests opened in one tab", async () => {
    const { noteSignInOnly, isSignInOnly } = await load()
    const second = REQUEST.replace(HANDLE, OTHER)
    noteSignInOnly(REQUEST, ARRIVAL)
    noteSignInOnly(second, ARRIVAL.replace(HANDLE, OTHER))

    const back = await load()

    expect(isSignInOnly(REQUEST) && isSignInOnly(second)).toBe(true)
    expect(back.isSignInOnly(REQUEST) && back.isSignInOnly(second)).toBe(true)
  })

  it("follows the request on every accounts link, in both shapes, and only that request's", async () => {
    const { noteSignInOnly, toAccountsSearch, getValidReturnTo } = await load()

    noteSignInOnly(REQUEST, ARRIVAL)
    expect(toAccountsSearch(REQUEST)).toBe(ARRIVAL)
    expect(toAccountsSearch(REQUEST, { reason: "mfa_step_up", method: "code" })).toBe(
      `?client_id=shop&auth_request=${HANDLE}&reason=mfa_step_up&method=code&sign_in_only=true`
    )
    // The word is the page's: the request that goes back to the server never holds it.
    expect(getValidReturnTo(toAccountsSearch(REQUEST))).toBe(REQUEST)

    expect(toAccountsSearch(LEGACY)).toBe(`?returnTo=${encodeURIComponent(LEGACY)}`)
    noteSignInOnly(LEGACY, `?returnTo=${encodeURIComponent(LEGACY)}&sign_in_only=true`)
    expect(toAccountsSearch(LEGACY)).toBe(`?returnTo=${encodeURIComponent(LEGACY)}&sign_in_only=true`)
    expect(getValidReturnTo(toAccountsSearch(LEGACY))).toBe(LEGACY)
  })

  it("outlives a reload of a page without it, and keeps no request in the browser's storage", async () => {
    const first = await load()
    first.noteSignInOnly(REQUEST, ARRIVAL)

    const reloaded = await load()

    expect(reloaded.isSignInOnly(REQUEST)).toBe(true)
    expect(JSON.stringify({ ...window.sessionStorage })).not.toContain(HANDLE)
  })

  it.each([
    ["no word", `?client_id=shop&auth_request=${HANDLE}`],
    ["another value", `?client_id=shop&auth_request=${HANDLE}&sign_in_only=1`],
    ["an empty value", `?client_id=shop&auth_request=${HANDLE}&sign_in_only=`],
  ])("is an ordinary sign-in with %s", async (_name, search) => {
    const { noteSignInOnly, isSignInOnly, toAccountsSearch } = await load()

    noteSignInOnly(REQUEST, search)

    expect(isSignInOnly(REQUEST)).toBe(false)
    expect(toAccountsSearch(REQUEST)).toBe(`?client_id=shop&auth_request=${HANDLE}`)
  })

  it("means nothing without a request", async () => {
    const { noteSignInOnly, isSignInOnly } = await load()

    noteSignInOnly(null, "?sign_in_only=true")

    expect(isSignInOnly(null)).toBe(false)
    expect(window.sessionStorage.length).toBe(0)
  })

  it("still holds until the next page load where the browser keeps no storage", async () => {
    const { noteSignInOnly, isSignInOnly } = await load()
    const refuse = vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new DOMException("blocked", "SecurityError")
    })

    noteSignInOnly(REQUEST, ARRIVAL)
    refuse.mockRestore()

    expect(isSignInOnly(REQUEST)).toBe(true)
  })
})

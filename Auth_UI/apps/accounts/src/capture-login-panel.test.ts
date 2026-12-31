import { existsSync, readFileSync } from "node:fs"
import { dirname, join } from "node:path"

import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

vi.mock("@authsystem/api/env", () => ({ API_BASE_URL: "https://api.example.com" }))

import { getValidReturnTo } from "@authsystem/auth/return-to"
import {
  PANELLESS_APPLICATIONS_KEY,
  readPanellessApplication,
  rememberPanellessApplication,
} from "@authsystem/ui/panelless-applications"

/**
 * OI-348 (A): the side-effect module main.tsx imports before the router. The server's word that
 * an application hides its panel becomes what a visit that saw it would have kept, so the first
 * visit's first frame is right too. Breaks: read one word for the other; keep an unknown word;
 * keep it for a page that names no application; take the word off the address.
 */
const HANDLE = "0123456789abcdef".repeat(4)
const AUTHORIZE = "https://api.example.com/api/v1/auth/authorize?client_id=crm&response_type=code"

async function arriveAt(address: string) {
  window.history.replaceState(null, "", address)
  await import("./capture-login-panel")
}

beforeEach(() => window.localStorage.clear())
afterEach(() => {
  window.history.replaceState(null, "", "/")
  vi.resetModules()
})

describe("the server's word that an application hides its panel", () => {
  it.each([
    ["a stored request", `/login?client_id=crm&auth_request=${HANDLE}`],
    ["a legacy authorize request", `/register?returnTo=${encodeURIComponent(AUTHORIZE)}`],
    ["the organization step", `/create-organization?client_id=crm&auth_request=${HANDLE}`],
    ["the sign-out confirmation", "/logout?client_id=crm&state=xyz"],
    ["the signed-out page", "/signed-out?client_id=crm"],
    ["the expired request", "/sign-in-expired?client_id=crm"],
  ])("is kept for the application of %s, with its choice for the platform's logo", async (_page, address) => {
    await arriveAt(`${address}&login_panel=hidden`)
    expect(readPanellessApplication("crm")).toEqual({ clientId: "crm", platformLogoShown: true })

    // What the server says now replaces what an earlier visit saw.
    vi.resetModules()
    await arriveAt(`${address}&login_panel=hidden_no_logo`)
    expect(readPanellessApplication("crm")).toEqual({ clientId: "crm", platformLogoShown: false })
  })

  it.each([
    ["an unknown word", "/signed-out?client_id=crm&login_panel=none"],
    ["a word in another case", "/signed-out?client_id=crm&login_panel=Hidden"],
    ["an empty word", "/signed-out?client_id=crm&login_panel="],
    ["a page that names no application", "/signed-out?login_panel=hidden"],
    ["a client id a page of the flow does not read", "/login?client_id=crm&login_panel=hidden"],
  ])("does nothing for %s", async (_name, address) => {
    await arriveAt(address)
    expect(window.localStorage.getItem(PANELLESS_APPLICATIONS_KEY)).toBeNull()
  })

  it("leaves what an earlier visit saw alone when the address says nothing", async () => {
    rememberPanellessApplication({ clientId: "crm", platformLogoShown: true })
    await arriveAt("/signed-out?client_id=crm")
    expect(readPanellessApplication("crm")).toEqual({ clientId: "crm", platformLogoShown: true })
  })

  it("stays in the address, and out of the address the page resumes the request at", async () => {
    const address = `?client_id=crm&auth_request=${HANDLE}&login_panel=hidden`
    await arriveAt(`/login${address}`)

    expect(window.location.search).toBe(address)
    expect(getValidReturnTo(window.location.search)).toBe(
      `https://api.example.com/api/v1/auth/authorize/resume?client_id=crm&auth_request=${HANDLE}`
    )
  })

  it("is written with the server's own words", () => {
    // The one manual bridge between the two sides: a word renamed on one of them would only
    // bring the first visit's move back, and nothing would fail.
    const file = "Auth/Auth.Application/Features/Authentication/Common/LoginPanelQuery.cs"
    let dir = process.cwd()
    while (!existsSync(join(dir, file)) && dirname(dir) !== dir) dir = dirname(dir)
    const words = [...readFileSync(join(dir, file), "utf8").matchAll(/public const string \w+ = "(\w+)";/g)]
    expect(words.map(([, word]) => word)).toEqual(["login_panel", "hidden", "hidden_no_logo"])

    const page = readFileSync(join(__dirname, "capture-login-panel.ts"), "utf8")
    for (const [, word] of words) expect(page).toContain(`"${word}"`)
  })
})

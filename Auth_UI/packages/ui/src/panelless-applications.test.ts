import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import {
  forgetPanellessApplication,
  MAX_PANELLESS_APPLICATIONS,
  PANELLESS_APPLICATIONS_KEY,
  readPanellessApplication,
  rememberPanellessApplication,
} from "./panelless-applications"

/**
 * OI-348 (A): the applications this browser last saw without a panel. Breaks: drop the limit;
 * append instead of putting the newest first; let one application answer for another; read or
 * write storage without a guard.
 */
const seen = (clientId: string, platformLogoShown = true) => ({ clientId, platformLogoShown })
const stored = () => JSON.parse(window.localStorage.getItem(PANELLESS_APPLICATIONS_KEY) ?? "[]") as unknown

beforeEach(() => window.localStorage.clear())
afterEach(() => vi.restoreAllMocks())

describe("the applications last seen without a panel", () => {
  it("answers for the application it was told of, and for no other", () => {
    rememberPanellessApplication(seen("shop", false))

    expect(readPanellessApplication("shop")).toEqual(seen("shop", false))
    expect(readPanellessApplication("books")).toBeNull()
  })

  it("keeps five, the newest first, each once", () => {
    expect(MAX_PANELLESS_APPLICATIONS).toBe(5)
    for (const clientId of ["a", "b", "c", "d", "e"]) rememberPanellessApplication(seen(clientId))
    // Seen again, with another choice: it moves to the front and is not kept twice.
    rememberPanellessApplication(seen("a", false))
    rememberPanellessApplication(seen("f"))

    expect(stored()).toEqual([seen("f"), seen("a", false), seen("e"), seen("d"), seen("c")])
  })

  it("forgets one application and keeps the others, then leaves nothing behind", () => {
    rememberPanellessApplication(seen("shop"))
    rememberPanellessApplication(seen("books"))

    forgetPanellessApplication("shop")
    expect(stored()).toEqual([seen("books")])
    forgetPanellessApplication("books")
    expect(window.localStorage.getItem(PANELLESS_APPLICATIONS_KEY)).toBeNull()
  })

  it.each(["not json", "{}", "null", '["shop"]', '[null, {"clientId": "shop"}]'])(
    "reads %s, which another bundle or a person may have written, as nothing",
    (value) => {
      window.localStorage.setItem(PANELLESS_APPLICATIONS_KEY, value)
      expect(readPanellessApplication("shop")).toBeNull()
    }
  )

  it("fails nowhere in a browser that refuses its storage", () => {
    vi.spyOn(window, "localStorage", "get").mockImplementation(() => {
      throw new DOMException("denied", "SecurityError")
    })

    expect(() => rememberPanellessApplication(seen("shop"))).not.toThrow()
    expect(readPanellessApplication("shop")).toBeNull()
    expect(() => forgetPanellessApplication("shop")).not.toThrow()
  })
})

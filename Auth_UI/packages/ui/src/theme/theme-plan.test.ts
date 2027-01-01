import { describe, expect, it } from "vitest"

import { DEFAULT_THEME_CONFIG, OWN_CHOICE_NAMES, type ThemeConfig } from "./theme-config"
import { applicationPlan } from "./theme-plan"

/**
 * OI-353: what an application's pages show while the platform's appearance, which it follows
 * in some choices, is on its way, known, or out of reach. The pages' provider and the account
 * bar's frames both take their plan from here.
 */
describe("applicationPlan", () => {
  const platform: ThemeConfig = { ...DEFAULT_THEME_CONFIG, radius: "large", menuAccent: "bold" }
  const theme: ThemeConfig = { ...DEFAULT_THEME_CONFIG, radius: "small", theme: { preset: "violet" } }
  const some = { theme, own: ["theme" as const] }

  it("applies its own choices over the platform's, and remembers the result for its next first frame", () => {
    expect(applicationPlan("crm", some, platform)).toEqual({
      kind: "apply",
      config: { ...platform, theme: { preset: "violet" } },
      scope: "crm",
    })
  })

  it("shows what this browser remembers until the platform answers, or else the values it was saved with, whole", () => {
    const plan = applicationPlan("crm", some, undefined)
    expect(plan).toEqual({ kind: "cached", scope: "crm", fallback: { kind: "apply", config: theme } })
    // Not remembered: the next first frame is the platform's answer to give.
    expect((plan as { fallback: object }).fallback).not.toHaveProperty("scope")
  })

  it("shows the values it was saved with when the platform cannot be read, and does not remember them", () => {
    const plan = applicationPlan("crm", some, null)
    expect(plan).toEqual({ kind: "apply", config: theme })
    expect(plan).not.toHaveProperty("scope")
  })

  it("waits for nothing when every choice is its own", () => {
    for (const answer of [undefined, null, platform]) {
      expect(applicationPlan("crm", { theme, own: OWN_CHOICE_NAMES }, answer)).toEqual({
        kind: "apply",
        config: theme,
        scope: "crm",
      })
    }
  })
})

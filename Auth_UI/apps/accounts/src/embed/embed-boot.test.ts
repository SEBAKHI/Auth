import { describe, expect, it } from "vitest"

import type { ApplicationBranding, PlatformBranding } from "./embed-api"
import { embedThemePlan } from "./embed-boot"

/**
 * Which appearance the bar's frames wear (OI-324): the application's own when it has one,
 * with the platform's header icon size; the platform's otherwise.
 *
 * Deliberate break: take the header icon size from the application's appearance (the first
 * case turns red).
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

describe("embedThemePlan", () => {
  it("wears the application's own appearance, kept under its code, with the platform's header icon size", () => {
    expect(embedThemePlan(PLATFORM, "crm", fulfilled({ name: "Crm", theme: APP_THEME } as ApplicationBranding))).toMatchObject({
      kind: "apply",
      scope: "crm",
      config: {
        radius: "none",
        theme: { preset: "custom", light: "#0a7d32", dark: "#2fbf5f" },
        headerIconSize: "small",
      },
    })
  })

  it.each([
    ["the page names no application", null, null],
    ["IAM does not know the application, or switched it off (404)", "nobody", fulfilled(null)],
    ["the application has no appearance of its own", "plain", fulfilled({ name: "Plain", theme: null } as ApplicationBranding)],
  ])("wears the platform's when %s", (_, clientId, application) => {
    expect(embedThemePlan(PLATFORM, clientId, application)).toMatchObject({
      kind: "apply",
      scope: null,
      config: { radius: "large", headerIconSize: "small" },
    })
  })

  it("keeps the application's cached look, else the platform's, when its read failed", () => {
    expect(embedThemePlan(PLATFORM, "crm", { status: "rejected", reason: new Error("429") })).toMatchObject({
      kind: "cached",
      scope: "crm",
      fallback: { kind: "apply", scope: null, config: { radius: "large" } },
    })
  })

  it("keeps what is on the page when the platform's read failed", () => {
    expect(embedThemePlan(null, "crm", fulfilled({ name: "Crm", theme: APP_THEME } as ApplicationBranding))).toBeNull()
  })
})

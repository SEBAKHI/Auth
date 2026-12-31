import { describe, expect, it } from "vitest"

import { DEFAULT_THEME_CONFIG, type SizeChoice, type ThemeConfig } from "@authsystem/ui/theme/theme-config"

import { devicesToCorrect, heightProblem, isAppearanceSavable } from "./appearance-rules"

/**
 * OI-348 (B), G7 in the editor: on every device a table row is never lower than
 * a control. The API asks the same (PlatformTheme.Create, ThemeOptionalChoicesTests).
 */
const px = (value: number | null): SizeChoice => ({ preset: "custom", px: value })
const config = (choices: Partial<ThemeConfig>): ThemeConfig => ({ ...DEFAULT_THEME_CONFIG, ...choices })

describe("the heights that can be saved", () => {
  it("lets the shipped appearance through", () => {
    expect(isAppearanceSavable(DEFAULT_THEME_CONFIG)).toBe(true)
  })

  it.each([
    ["computer", { controlSize: px(50), tableRowHeight: px(49) }],
    ["tablet", { controlSizeTablet: px(50), tableRowHeightTablet: px(49) }],
    ["phone", { controlSizePhone: px(50), tableRowHeightPhone: px(49) }],
    // The control it follows is the computer's; the tablet's says nothing of a phone.
    ["phone", { controlSize: px(40), controlSizeTablet: px(30), tableRowHeightPhone: px(39) }],
  ] as const)("refuses a row set on a %s below that device's control", (device, choices) => {
    expect(heightProblem(config(choices), device, "row")).toBe("belowControls")
    expect(devicesToCorrect(config(choices))).toEqual([device])
    expect(isAppearanceSavable(config(choices))).toBe(false)
  })

  it("never refuses a row left as the computer's: it is raised to the control", () => {
    const tall = config({ controlSizePhone: px(56), controlSizeTablet: px(48) })
    expect(devicesToCorrect(tall)).toEqual([])
    expect(isAppearanceSavable(tall)).toBe(true)
  })

  it.each([
    ["tablet", "controlSizeTablet", "control", [27, 57, 30.5, null]],
    ["phone", "controlSizePhone", "control", [27, 57, 30.5, null]],
    ["tablet", "tableRowHeightTablet", "row", [31, 73, 40.5, null]],
    ["phone", "tableRowHeightPhone", "row", [31, 73, 40.5, null]],
  ] as const)("refuses a %s's %s outside its bounds or not a whole number", (device, slot, kind, values) => {
    for (const value of values) {
      const wrong = config({ [slot]: px(value) })
      expect(heightProblem(wrong, device, kind), String(value)).toBe("range")
      expect(devicesToCorrect(wrong), String(value)).toEqual([device])
    }
  })

  it("names every device to correct", () => {
    expect(
      devicesToCorrect(config({ controlSize: px(1), controlSizeTablet: px(2), tableRowHeightPhone: px(3) }))
    ).toEqual(["computer", "tablet", "phone"])
  })
})

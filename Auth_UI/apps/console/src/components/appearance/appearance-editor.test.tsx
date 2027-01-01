import { cleanup, render, screen, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import * as React from "react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"
import { currentColorHex } from "@authsystem/ui/theme/build-theme"
import { DEFAULT_THEME_CONFIG, type ThemeConfig } from "@authsystem/ui/theme/theme-config"

/**
 * OI-348 (B), OI-352: the choices added to the appearance editor, the colours of
 * cards, of their border and of the side menu, and the heights of each device. What a colour does to a
 * page is the engine's (build-theme.test.ts) and the browser's
 * (e2e/isolated/card-and-menu-colours.spec.ts); here is what the editor writes.
 */
vi.mock("@authsystem/ui/theme-provider", () => ({
  useTheme: () => ({ resolvedTheme: "light" }),
  useResolvedTheme: () => "light",
}))

import { AppearanceEditor } from "./appearance-editor"

let shown: ThemeConfig

function Editor({ start, offersShell }: { start: ThemeConfig; offersShell?: boolean }) {
  const [value, setValue] = React.useState(start)
  React.useEffect(() => {
    shown = value
  }, [value])
  return (
    <AppearanceEditor
      value={value}
      onChange={setValue}
      previewName="Example"
      previewScope="editor-test"
      offersShell={offersShell}
    />
  )
}

function open(choices: Partial<ThemeConfig> = {}, offersShell = true) {
  const start = { ...DEFAULT_THEME_CONFIG, ...choices }
  render(<Editor start={start} offersShell={offersShell} />)
  return start
}

const colour = (name: string) => screen.getByRole("combobox", { name })
async function choose(name: string, option: string) {
  await userEvent.click(colour(name))
  await userEvent.click(await screen.findByRole("option", { name: option }))
}
const group = (name: string) => screen.getByRole("radiogroup", { name })
const press = (name: string, option: string) =>
  userEvent.click(within(group(name)).getByRole("radio", { name: option }))
const previewCss = () =>
  [...document.head.querySelectorAll("style")]
    .map((element) => element.textContent ?? "")
    .find((text) => text.includes('[data-appearance-scope="editor-test"]'))

beforeEach(async () => {
  await i18n.changeLanguage("en")
})
afterEach(cleanup)

describe("the colours of cards, of their border and of the side menu", () => {
  const FIELDS = [
    ["card", "Card color", "Follows the base color"],
    ["cardBorder", "Card border color", "Follows the base color"],
    ["sidebar", "Side menu color", "Follows the base color"],
    ["sidebarActive", "Selected side menu item color", "Follows the side menu"],
  ] as const

  it.each(FIELDS)("%s follows until it is chosen, and follows again on request", async (role, name, follows) => {
    const start = open({ base: { preset: "custom", light: "#dbeafe", dark: "#0f172a" } })
    expect(colour(name)).toHaveTextContent(follows)

    // Custom starts from what is on screen in both modes: a mode nobody edits
    // keeps its colour, and never turns empty.
    await choose(name, "Custom")
    const seeded = {
      preset: "custom",
      light: currentColorHex(start, role, "light"),
      dark: currentColorHex(start, role, "dark"),
    }
    expect(seeded.light).not.toBe(seeded.dark)
    expect(shown).toEqual({ ...start, [role]: seeded })

    const field = colour(name).closest<HTMLElement>('[data-slot="field"]')!
    const light = within(field).getAllByRole("textbox", { name: "Light mode" })[0]
    await userEvent.clear(light)
    await userEvent.type(light, "#123456")
    expect(shown).toEqual({ ...start, [role]: { ...seeded, light: "#123456" } })

    await choose(name, follows)
    expect(shown).toEqual(start)
  })

  it("asks for the border's colour right under the cards'", () => {
    for (const offersShell of [true, false]) {
      open({}, offersShell)
      const names = screen.getAllByRole("combobox").map((element) => element.id)
      expect(names[names.indexOf("appearance-card") + 1]).toBe("appearance-cardBorder")
      cleanup()
    }
  })

  it("offers no registry name for them", async () => {
    open()
    await userEvent.click(colour("Card color"))
    expect((await screen.findAllByRole("option")).map((option) => option.textContent)).toEqual([
      "Follows the base color",
      "Custom",
    ])
  })

  it.each([
    ["card", "Card color"],
    ["sidebar", "Side menu color"],
  ] as const)("says how a %s colour reads where no text reads well on it, and only there", (role, name) => {
    // Light: one of the few colours on which the muted fill leaves no text at 4.5:1
    // (6 of 4,096 measured); dark: one that reads.
    open({ [role]: { preset: "custom", light: "#335566", dark: "#0f172a" } })
    const warning = within(colour(name).closest<HTMLElement>('[data-slot="field"]')!).getByRole("alert")
    expect(warning).toHaveTextContent(/In Light mode, .* reads at 4\.4:1, below the 4\.5:1/)
    expect(warning).not.toHaveTextContent("In Dark mode")
  })

  it("says nothing of a selected item's colour: its text is black or white, whichever reads", () => {
    open({ sidebarActive: { preset: "custom", light: "#6b7280", dark: "#777733" } })
    expect(screen.queryByRole("alert")).toBeNull()
  })

  it("says nothing of a border's colour: nothing is written in it", () => {
    open({ cardBorder: { preset: "custom", light: "#6b7280", dark: "#335566" } })
    expect(screen.queryByRole("alert")).toBeNull()
  })

  it("says which mode's charts hardly show on the card, measured on this appearance's own card", () => {
    const chart = { preset: "custom", light: "#fef9c3", dark: "#fef9c3" }
    const warning = () =>
      within(colour("Chart color").closest<HTMLElement>('[data-slot="field"]')!).queryByRole("alert")
    open({ chart })
    expect(warning()).toHaveTextContent(/In Light mode, charts in this color stand out from the card at 1\.0:1, below the 3:1/)
    expect(warning()).not.toHaveTextContent("In Dark mode")
    cleanup()
    // An application's editor, its card dark in light mode and pale in dark mode.
    open({ chart, card: { preset: "custom", light: "#0f172a", dark: "#dbeafe" } }, false)
    expect(warning()).toHaveTextContent("In Dark mode")
    expect(warning()).not.toHaveTextContent("In Light mode")
    cleanup()
    // Between 3:1 and the 4.5:1 of a text: enough for a mark.
    open({ chart: { preset: "custom", light: "#808080", dark: "#6b7280" } })
    expect(warning()).toBeNull()
  })

  it("starts a custom chart colour from the one its charts are drawn in", async () => {
    const start = open({ chart: { preset: "rose" } })
    await choose("Chart color", "Custom")
    const drawn = (mode: "light" | "dark") => currentColorHex(start, "chart", mode)
    expect(shown.chart).toEqual({ preset: "custom", light: drawn("light"), dark: drawn("dark") })
  })

  it("offers an application the cards alone: its pages have no side menu and no header", () => {
    open({}, false)
    expect(colour("Card color")).toBeVisible()
    expect(colour("Card border color")).toBeVisible()
    for (const name of ["Side menu color", "Selected side menu item color"]) {
      expect(screen.queryByRole("combobox", { name })).toBeNull()
    }
    expect(screen.queryByRole("radiogroup", { name: "Header icon size" })).toBeNull()
    // Nor does its preview show one; the platform's does, in both modes.
    expect(screen.queryAllByText("Dashboard")).toHaveLength(0)
    cleanup()
    open()
    expect(screen.getAllByText("Dashboard")).toHaveLength(2)
  })
})

it("offers nothing 'as the platform' in the platform's own editor", async () => {
  open()
  expect(screen.queryByText("As the platform")).toBeNull()
  expect(screen.queryByRole("radiogroup", { name: "Heights" })).toBeNull()
  for (const { id } of screen.getAllByRole("combobox")) {
    await userEvent.click(document.getElementById(id)!)
    expect((await screen.findAllByRole("option")).map((each) => each.textContent)).not.toContain("As the platform")
    await userEvent.keyboard("{Escape}")
  }
})

describe("the heights of each device", () => {
  const SLOTS = [
    ["Tablet", "Control height", "controlSizeTablet"],
    ["Tablet", "Table row height", "tableRowHeightTablet"],
    ["Phone", "Control height", "controlSizePhone"],
    ["Phone", "Table row height", "tableRowHeightPhone"],
    ["Computer", "Control height", "controlSize"],
    ["Computer", "Table row height", "tableRowHeight"],
  ] as const

  it.each(SLOTS)("%s, %s: written to its own place, and to no other", async (device, name, slot) => {
    const start = open()
    if (device !== "Computer") await press("Heights for", device)
    await press(name, "Comfortable")
    expect(shown).toEqual({ ...start, [slot]: { preset: "comfortable" } })
    if (device === "Computer") return
    await press(name, "As on the computer")
    expect(shown).toEqual(start)
  })

  it("offers 'as on the computer' on a tablet and a phone, never on the computer itself", async () => {
    open()
    const options = () => within(group("Control height")).getAllByRole("radio").map((option) => option.textContent)
    expect(options()).toEqual(["Compact", "Default", "Comfortable", "Custom"])
    await press("Heights for", "Phone")
    expect(options()).toEqual(["As on the computer", "Compact", "Default", "Comfortable", "Custom"])
    expect(within(group("Control height")).getByRole("radio", { name: "As on the computer" })).toBeChecked()
  })

  it("starts a custom height from the one in force on that device", async () => {
    open({ controlSize: { preset: "custom", px: 41 }, controlSizeTablet: { preset: "custom", px: 33 } })
    await press("Heights for", "Phone")
    await press("Control height", "Custom")
    expect(shown.controlSizePhone).toEqual({ preset: "custom", px: 41 })
  })

  it("draws the preview at the chosen device's heights, not at this window's", async () => {
    open({
      controlSize: { preset: "custom", px: 41 },
      tableRowHeight: { preset: "custom", px: 61 },
      controlSizeTablet: { preset: "custom", px: 33 },
      tableRowHeightPhone: { preset: "custom", px: 71 },
    })
    const heights = () =>
      ["control-height", "table-row-height"].map((name) =>
        Number(previewCss()!.match(new RegExp(`--${name}:([\\d.]+)rem`))![1]) * 16
      )
    expect(heights()).toEqual([41, 61])
    await press("Heights for", "Tablet")
    expect(heights()).toEqual([33, 61])
    await press("Heights for", "Phone")
    expect(heights()).toEqual([41, 71])
  })

  it("says which device keeps the appearance from being saved while another is on screen", async () => {
    open({ controlSizePhone: { preset: "custom", px: 50 }, tableRowHeightPhone: { preset: "custom", px: 40 } })
    expect(screen.getByRole("alert")).toHaveTextContent("Phone: a height there keeps you from saving.")
    await press("Heights for", "Phone")
    // On that device the reason itself stands under the height.
    expect(screen.getByRole("alert")).toHaveTextContent("Rows can't be lower than the controls (50 px).")
  })
})

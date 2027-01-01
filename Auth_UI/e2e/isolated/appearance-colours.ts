import AxeBuilder from "@axe-core/playwright"
import { expect, type Locator, type Page } from "@playwright/test"

import { buildThemeVars } from "../../packages/ui/src/theme/build-theme"
import { DEFAULT_THEME_CONFIG, toThemeConfig } from "../../packages/ui/src/theme/theme-config"
import { actionable, describeViolations } from "./axe-known-gaps"

/**
 * What the specs of the chosen colours share (OI-348 B, OI-352): the appearance the
 * API answers with, and the colours a person sees, read from the painted
 * element. A token's value says nothing of whether anything wears it.
 */

/** Test data, not styling: a pale and a dark colour for each mode, no two alike. */
export const PALE = { light: "#dbeafe", dark: "#fef3c7" }
export const DARK = { light: "#0f172a", dark: "#3b0764" }
export const MENU = { pale: { light: "#dcfce7", dark: "#fce7f3" }, dark: { light: "#14532d", dark: "#1e3a8a" } }
export const SELECTED = { light: "#b91c1c", dark: "#facc15" }
export const BORDER = { light: "#0d9488", dark: "#f59e0b" }

export const custom = (colours: { light: string; dark: string }) => ({ preset: "custom", ...colours })

/** An appearance as the API sends it, the shipped one but for `choices`. */
export function appearance(choices: Record<string, unknown> = {}) {
  return {
    base: { preset: "neutral" },
    theme: { preset: "neutral" },
    chart: { preset: "cyan" },
    radius: "default",
    menuAccent: "subtle",
    controlSize: { preset: "default" },
    tableRowHeight: { preset: "default" },
    headerIconSize: "default",
    ...choices,
  }
}

/** The shipped colours, for what a chosen one must not reach. */
export const SHIPPED = buildThemeVars(DEFAULT_THEME_CONFIG)

type Seen = { text: string; back: string; ratio: number; edge: number }

/**
 * An element's text and what stands behind it, as painted: every background
 * from the page down to it, laid over one another by a canvas, then the text
 * (`fill`, for text in a drawing) over that. Colours come back as `#rrggbb`;
 * `ratio` is the text's contrast with what is behind it, `edge` the border's.
 */
export function seen(locator: Locator): Promise<Seen> {
  return locator.evaluate((element) => {
    const canvas = document.createElement("canvas")
    canvas.width = canvas.height = 1
    const draw = canvas.getContext("2d", { willReadFrequently: true })!
    const lay = (colour: string) => {
      draw.fillStyle = colour
      draw.fillRect(0, 0, 1, 1)
      return [...draw.getImageData(0, 0, 1, 1).data.slice(0, 3)]
    }
    let back = lay("#ffffff")
    const above: Element[] = []
    for (let at: Element | null = element; at; at = at.parentElement) above.unshift(at)
    for (const each of above) back = lay(getComputedStyle(each).backgroundColor)
    const style = getComputedStyle(element)
    const text = lay(element instanceof SVGElement ? style.fill : style.color)
    lay(`rgb(${back.join(" ")})`)
    const border = lay(style.borderTopColor)
    const hex = (channels: number[]) => `#${channels.map((value) => value.toString(16).padStart(2, "0")).join("")}`
    const luminance = (channels: number[]) => {
      const [r, g, b] = channels.map((value) => {
        const share = value / 255
        return share <= 0.04045 ? share / 12.92 : ((share + 0.055) / 1.055) ** 2.4
      })
      return 0.2126 * r + 0.7152 * g + 0.0722 * b
    }
    const contrast = (channels: number[]) => {
      const [low, high] = [luminance(channels), luminance(back)].sort((a, b) => a - b)
      return (high + 0.05) / (low + 0.05)
    }
    return { text: hex(text), back: hex(back), ratio: contrast(text), edge: contrast(border) }
  })
}

/**
 * The thin line around an element, as painted: its border, which lies on its own
 * background, or its ring, which lies outside it, on what is behind.
 */
export function outline(locator: Locator): Promise<string> {
  return locator.evaluate((element) => {
    const draw = document.createElement("canvas").getContext("2d")!
    const lay = (colour: string) => {
      draw.fillStyle = colour
      draw.fillRect(0, 0, 1, 1)
    }
    const style = getComputedStyle(element)
    const bordered = style.borderTopWidth !== "0px"
    const line = bordered ? style.borderTopColor : /(\S+\([^)]*\)|#\w+) 0px 0px 0px 1px/.exec(style.boxShadow)?.[1]
    if (!line) throw new Error(`No line around it: ${style.boxShadow}`)
    const behind: Element[] = []
    for (let at = bordered ? element : element.parentElement; at; at = at.parentElement) behind.unshift(at)
    lay("#ffffff")
    for (const each of behind) lay(getComputedStyle(each).backgroundColor)
    lay(line)
    return `#${[...draw.getImageData(0, 0, 1, 1).data.slice(0, 3)].map((each) => each.toString(16).padStart(2, "0")).join("")}`
  })
}

/** What a CSS colour is on the screen, as `seen` writes it; of several, each laid over the one before. */
export const onScreen = (page: Page, ...colours: string[]) =>
  page.evaluate((values) => {
    const draw = document.createElement("canvas").getContext("2d")!
    for (const value of values) {
      draw.fillStyle = value
      draw.fillRect(0, 0, 1, 1)
    }
    return `#${[...draw.getImageData(0, 0, 1, 1).data.slice(0, 3)].map((each) => each.toString(16).padStart(2, "0")).join("")}`
  }, colours)

/** The colour of an appearance's buttons on the screen: the theme's own, as near to it as the engine writes one. */
export const primaryOf = (page: Page, theme: object, mode: "light" | "dark") =>
  onScreen(page, buildThemeVars(toThemeConfig(theme))[mode].primary)

/** A colour of the preset at a share of its strength, as `bg-muted/50` paints it. */
export const faint = (colour: string, percent: number) => colour.replace(")", ` / ${percent}%)`)

/** The suite's own measure of contrast (accessibility.spec.ts), with no exception added to it. */
export async function expectReadable(page: Page, scope?: string) {
  // A window that is still fading in shows its text at a part of its strength.
  await page.evaluate(() => Promise.all(document.getAnimations().map((animation) => animation.finished)))
  const axe = new AxeBuilder({ page }).withRules(["color-contrast"])
  if (scope) axe.include(scope)
  // The editor's preview is the administrator's colours, hidden from assistive technology.
  const results = await axe.exclude("[data-appearance-scope]").analyze()
  expect(actionable(results), describeViolations(results)).toEqual([])
}

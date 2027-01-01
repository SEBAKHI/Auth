import { createHash } from "node:crypto"
import { existsSync, readFileSync } from "node:fs"
import { dirname, join } from "node:path"

import { describe, expect, it } from "vitest"

import {
  ACCENT_COLOR_NAMES,
  BASE_COLOR_NAMES,
  CARD_TOKENS,
  CONTROL_HEIGHT,
  DEFAULT_THEME_CONFIG,
  HEADER_ICON_SIZES,
  HEADER_ICON_SIZE_PX,
  MENU_ACCENT_OPTIONS,
  OUTLINE_SHARE,
  RADIUS_OPTIONS,
  SHADES_APART,
  SIZE_STEPS,
  TABLE_ROW_HEIGHT,
  baseReadability,
  buildThemeVars,
  chartContrast,
  currentColorHex,
  inkFor,
  surfaceReadability,
  swatchColor,
  themeCss,
  themeNamesForBase,
  type ThemeConfig,
  type ThemeVars,
} from "./build-theme"
import { blendOver, contrastRatio, hexToOklch, oklchToHex, parseOklch, type Oklch } from "./oklch"
import { THEMES } from "./shadcn-themes"
import { THEME_ENGINE_VERSION, toThemeRequest } from "./theme-config"

function repoFile(relative: string): string {
  let dir = process.cwd()
  for (let i = 0; i < 8; i++) {
    const candidate = join(dir, relative)
    if (existsSync(candidate)) {
      return readFileSync(candidate, "utf8")
        .replace(/^\uFEFF/, "")
        .replace(/\r\n/g, "\n")
    }
    dir = dirname(dir)
  }
  throw new Error(`${relative} not found above ${process.cwd()}`)
}

/** The `--name: value;` declarations of one top-level rule of preset.css. */
function presetBlock(selector: ":root" | ".dark" | "both" | ".bg-card"): Record<string, string> {
  const css = repoFile("Auth_UI/packages/ui/src/preset.css")
  // `:root` is declared together with `.light` (`:root,\n.light {`).
  const pattern = {
    ":root": "^:root,\\s*\\.light \\{",
    ".dark": "^\\.dark \\{",
    both: "^:root,\\s*\\.light,\\s*\\.dark \\{",
    // One rule for what is painted as a card and for what opens over the page.
    ".bg-card": "^\\.bg-card,\\s*\\.bg-popover \\{",
  }[selector]
  const start = css.search(new RegExp(pattern, "m"))
  expect(start, `${selector} block in preset.css`).toBeGreaterThanOrEqual(0)
  const body = css.slice(start, css.indexOf("}", start))
  const vars: Record<string, string> = {}
  for (const match of body.matchAll(/--([a-z0-9-]+):\s*([^;]+);/g)) {
    vars[match[1]] = match[2].trim()
  }
  return vars
}

const custom = (light: string, dark: string) => ({
  preset: "custom",
  light,
  dark,
})

/** A token as a browser paints it: eight bits a channel. */
const seenAs = (value: string): Oklch =>
  hexToOklch(value.startsWith("#") ? value : oklchToHex(parseOklch(value)!))

// Eight steps a channel: 512 colours, corners and mid-tones included.
const CHANNEL = [0, 36, 73, 109, 146, 182, 219, 255].map((v) => v.toString(16).padStart(2, "0"))
const GRID = CHANNEL.flatMap((r) => CHANNEL.flatMap((g) => CHANNEL.map((b) => `#${r}${g}${b}`)))

describe("buildThemeVars — the shadcn merge", () => {
  it("renders exactly preset.css for the default settings", () => {
    // The shipped look and the "nobody has customised anything" settings are
    // one decision written twice. This is the test that keeps them one.
    const { light, dark } = buildThemeVars(DEFAULT_THEME_CONFIG)
    const root = presetBlock(":root")
    const darkBlock = presetBlock(".dark")

    // The tokens nobody has chosen a colour for, named after the ones they
    // follow, in both modes.
    const {
      "tab-foreground": tabText,
      "tab-active": activeTab,
      "tab-active-foreground": activeTabText,
      ...followers
    } = presetBlock("both")

    expect(Object.keys(root).length).toBeGreaterThan(30)
    expect(Object.keys(followers).length).toBeGreaterThan(10)
    expect(light).toEqual({ ...root, ...followers })
    expect(dark).toEqual({ ...darkBlock, ...followers })
    // Never an administrator's choice, so preset.css alone declares them.
    expect([activeTab, activeTabText]).toEqual(["var(--card)", "var(--card-foreground)"])
    expect(tabText).toBe("color-mix(in oklab, var(--foreground) 60%, transparent)")
  })

  it("overlays the theme on the base and the chart colour on both", () => {
    const { light, dark } = buildThemeVars({
      ...DEFAULT_THEME_CONFIG,
      base: { preset: "stone" },
      theme: { preset: "amber" },
      chart: { preset: "rose" },
    })
    const stone = THEMES.find((t) => t.name === "stone")!.cssVars
    const amber = THEMES.find((t) => t.name === "amber")!.cssVars
    const rose = THEMES.find((t) => t.name === "rose")!.cssVars

    expect(light.background).toBe(stone.light.background)
    expect(light.border).toBe(stone.light.border)
    expect(light.primary).toBe(amber.light.primary)
    expect(dark.primary).toBe(amber.dark.primary)
    expect(dark["sidebar-primary"]).toBe(amber.dark["sidebar-primary"])
    expect(light["chart-1"]).toBe(rose.light["chart-1"])
    expect(dark["chart-5"]).toBe(rose.dark["chart-5"])
    // A chart colour lends its charts only, never its primary or sidebar.
    expect(dark.sidebar).toBe(stone.dark.sidebar)
  })

  it("copies primary into accent for the bold menu accent", () => {
    const { light, dark } = buildThemeVars({
      ...DEFAULT_THEME_CONFIG,
      theme: { preset: "blue" },
      menuAccent: "bold",
    })
    expect(light.accent).toBe(light.primary)
    expect(light["accent-foreground"]).toBe(light["primary-foreground"])
    expect(dark.accent).toBe(dark.primary)
  })

  it("writes a non-default radius once, on the light (root) block", () => {
    const { light, dark } = buildThemeVars({ ...DEFAULT_THEME_CONFIG, radius: "large" })
    expect(light.radius).toBe("0.875rem")
    expect(dark.radius).toBeUndefined()
    expect(buildThemeVars({ ...DEFAULT_THEME_CONFIG, radius: "none" }).light.radius).toBe("0")
  })

  it.each(SIZE_STEPS.map((step) => [step]))(
    "writes the %s control and row heights once, on the light (root) block",
    (step) => {
      const { light, dark } = buildThemeVars({
        ...DEFAULT_THEME_CONFIG,
        controlSize: { preset: step },
        tableRowHeight: { preset: step },
      })
      expect(light["control-height"]).toBe(`${CONTROL_HEIGHT.steps[step] / 16}rem`)
      expect(light["table-row-height"]).toBe(`${TABLE_ROW_HEIGHT.steps[step] / 16}rem`)
      expect(dark["control-height"]).toBeUndefined()
      expect(dark["table-row-height"]).toBeUndefined()
    }
  )

  it("writes a custom height in rem, exactly", () => {
    const { light } = buildThemeVars({
      ...DEFAULT_THEME_CONFIG,
      controlSize: { preset: "custom", px: 30 },
      tableRowHeight: { preset: "custom", px: 61 },
    })
    expect(light["control-height"]).toBe("1.875rem")
    expect(light["table-row-height"]).toBe("3.8125rem")
  })

  it.each([
    { px: null },
    { px: 27 },
    { px: 57 },
    { px: 33.5 },
  ])("draws a custom control height it cannot use ($px) as the default", ({ px }) => {
    // A number field being typed passes through here on its way to valid.
    const { light } = buildThemeVars({
      ...DEFAULT_THEME_CONFIG,
      controlSize: { preset: "custom", px },
    })
    expect(light["control-height"]).toBe("2.25rem")
  })

  it("falls back to the default base for an unknown name rather than rendering nothing", () => {
    const { light } = buildThemeVars({
      ...DEFAULT_THEME_CONFIG,
      base: { preset: "not-a-colour" },
    })
    expect(light.background).toBe("oklch(1 0 0)")
  })
})

describe("custom colours", () => {
  it("makes the chosen colour the page background, exactly", () => {
    const { light, dark } = buildThemeVars({
      ...DEFAULT_THEME_CONFIG,
      base: custom("#1e3a8a", "#fef3c7"),
      theme: { preset: "blue" },
    })
    expect(oklchToHex(parseOklch(light.background)!)).toBe("#1e3a8a")
    expect(oklchToHex(parseOklch(dark.background)!)).toBe("#fef3c7")
  })

  it("lays shadcn's own ladder on white, so white reproduces Neutral's surfaces", () => {
    const { light } = buildThemeVars({ ...DEFAULT_THEME_CONFIG, base: custom("#ffffff", "#0a0a0a") })
    const neutral = presetBlock(":root")
    for (const key of ["background", "foreground", "card", "muted", "accent", "border", "input", "ring", "sidebar"]) {
      expect(light[key], key).toBe(neutral[key])
    }
  })

  it("chooses the text by the colour, not by the mode", () => {
    // Navy picked for light mode still gets light text; cream picked for
    // dark mode gets dark text.
    const { light, dark } = buildThemeVars({
      ...DEFAULT_THEME_CONFIG,
      base: custom("#1e3a8a", "#fef3c7"),
    })
    expect(parseOklch(light.foreground)!.l).toBeGreaterThan(0.5)
    expect(parseOklch(dark.foreground)!.l).toBeLessThan(0.5)
  })

  it.each(["#ffffff", "#000000", "#1e3a8a", "#fef3c7", "#ff0000", "#00ff88", "#7c3aed", "#808080"])(
    "keeps body text on %s readable (WCAG AA) on the page and on cards",
    (hex) => {
      for (const mode of ["light", "dark"] as const) {
        const vars = buildThemeVars({ ...DEFAULT_THEME_CONFIG, base: custom(hex, hex) })[mode]
        const pair = (bg: string, fg: string) =>
          contrastRatio(parseOklch(vars[bg])!, parseOklch(vars[fg])!)
        expect(pair("background", "foreground"), `${mode} page`).toBeGreaterThanOrEqual(4.5)
        expect(pair("card", "card-foreground"), `${mode} card`).toBeGreaterThanOrEqual(4.5)
        expect(pair("muted", "accent-foreground"), `${mode} hover`).toBeGreaterThanOrEqual(4.5)
      }
    }
  )

  it("reports how well text reads, so a weak colour can be flagged before saving", () => {
    expect(baseReadability("#ffffff", "light")).toBeGreaterThanOrEqual(4.5)
    expect(baseReadability("#1e3a8a", "light")).toBeGreaterThanOrEqual(4.5)
    // A mid-tone leaves muted text nowhere to go: it is reported, not hidden.
    const midTone = baseReadability("#8a8a8a", "light")
    const vars = buildThemeVars({ ...DEFAULT_THEME_CONFIG, base: custom("#8a8a8a", "#8a8a8a") }).light
    expect(midTone).toBeCloseTo(
      Math.min(
        contrastRatio(parseOklch(vars.background)!, parseOklch(vars.foreground)!),
        contrastRatio(parseOklch(vars.card)!, parseOklch(vars["card-foreground"])!),
        contrastRatio(parseOklch(vars.muted)!, parseOklch(vars["accent-foreground"])!),
        contrastRatio(parseOklch(vars.muted)!, parseOklch(vars["muted-foreground"])!)
      ),
      5
    )
  })

  it("uses each mode's own pick", () => {
    const { light, dark } = buildThemeVars({
      ...DEFAULT_THEME_CONFIG,
      theme: custom("#2563eb", "#f59e0b"),
    })
    expect(parseOklch(light.primary)!.h).toBeCloseTo(hexToOklch("#2563eb").h, 0)
    expect(parseOklch(dark.primary)!.h).toBeCloseTo(hexToOklch("#f59e0b").h, 0)
    expect(light["sidebar-primary"]).toBe(light.primary)
  })

  it.each(["#ffff00", "#777777", "#000000", "#ffffff", "#00ff88", "#1e3a8a"])(
    "gives a custom primary %s readable text (WCAG AA)",
    (hex) => {
      const { light } = buildThemeVars({
        ...DEFAULT_THEME_CONFIG,
        theme: custom(hex, hex),
      })
      expect(
        contrastRatio(parseOklch(light.primary)!, parseOklch(light["primary-foreground"])!)
      ).toBeGreaterThanOrEqual(4.5)
    }
  )

  it("draws charts in the chosen colour exactly, each mode in its own, with shadcn's steps away from the card", () => {
    const { light, dark } = buildThemeVars({
      ...DEFAULT_THEME_CONFIG,
      chart: custom("#16a34a", "#d9468f"),
    })
    expect([light["chart-2"], dark["chart-2"]]).toEqual(["#16a34a", "#d9468f"])
    for (const [vars, way] of [[light, -1], [dark, 1]] as const) {
      const [first, chosen, ...rest] = [1, 2, 3, 4, 5].map((i) => seenAs(vars[`chart-${i}`]).l)
      expect(first - chosen).toBeCloseTo(-way * 0.115, 2)
      expect(rest.map((l) => l - chosen)).toEqual([0.105, 0.205, 0.285].map((step) => expect.closeTo(way * step, 2)))
    }
  })

  it.each(["light", "dark"] as const)("tells two neighbouring chart shades apart whatever the colour, black and white included (%s)", (mode) => {
    let turned = 0
    for (const colour of GRID) {
      const vars = buildThemeVars({ ...DEFAULT_THEME_CONFIG, chart: custom(colour, colour) })[mode]
      const shades = [1, 2, 3, 4, 5].map((i) => seenAs(vars[`chart-${i}`]))
      expect(vars["chart-2"]).toBe(colour)
      for (let i = 1; i < 5; i++) {
        expect(contrastRatio(shades[i - 1], shades[i]), `${colour}: ${i} and ${i + 1}`).toBeGreaterThanOrEqual(SHADES_APART)
      }
      expect(new Set([1, 2, 3, 4, 5].map((i) => vars[`chart-${i}`])).size, colour).toBe(5)
      // Ordered classes start at the chosen colour and go one way (chart-constants.ts).
      const steps = [2, 3, 4].map((i) => Math.sign(shades[i].l - shades[i - 1].l))
      expect(new Set(steps).size, colour).toBe(1)
      if (steps[0] > 0) turned++
    }
    expect(turned).toBeGreaterThan(0)
    expect(turned).toBeLessThan(GRID.length)
  })

  it.each(["light", "dark"] as const)("keeps every ordered class in sight of the shipped card (%s)", (mode) => {
    let measured = 0
    for (const colour of GRID) {
      const vars = buildThemeVars({ ...DEFAULT_THEME_CONFIG, chart: custom(colour, colour) })[mode]
      const [chosen, ...rest] = [2, 3, 4, 5].map((i) => contrastRatio(seenAs(vars.card), seenAs(vars[`chart-${i}`])))
      // Under 3:1 the editor warns of the colour itself.
      if (chosen < 3) continue
      measured++
      expect(Math.min(...rest), colour).toBeGreaterThanOrEqual(1.5)
    }
    expect(measured).toBeGreaterThan(GRID.length / 2)
  })

  it("takes chart shades away from the card on screen: a chosen one, or the one of a custom base", () => {
    for (const ground of ["card", "base"] as const) {
      const vars = buildThemeVars({
        ...DEFAULT_THEME_CONFIG,
        [ground]: custom("#0f172a", "#fef3c7"),
        chart: custom("#2f80c0", "#2f80c0"),
      })
      expect(seenAs(vars.light["chart-3"]).l, `${ground}, dark`).toBeGreaterThan(seenAs("#2f80c0").l)
      expect(seenAs(vars.dark["chart-3"]).l, `${ground}, pale`).toBeLessThan(seenAs("#2f80c0").l)
    }
  })

  it("shows a chart choice by the colour its charts draw, a shipped one too", () => {
    for (const mode of ["light", "dark"] as const) {
      for (const name of themeNamesForBase("neutral")) {
        const chart = { ...DEFAULT_THEME_CONFIG, chart: { preset: name } }
        const drawn = buildThemeVars(chart)[mode]["chart-2"]
        expect(swatchColor(name, "chart", mode), name).toBe(drawn)
        expect(currentColorHex(chart, "chart", mode), name).toBe(oklchToHex(parseOklch(drawn)!))
      }
    }
  })

  it("measures a custom chart colour against the card of the same appearance and mode", () => {
    const chart = { ...DEFAULT_THEME_CONFIG, chart: custom("#1e293b", "#1e293b") }
    expect(chartContrast(chart, "light")).toBeGreaterThan(3)
    expect(chartContrast(chart, "dark")).toBeLessThan(3)
    const onItsCard = { ...chart, card: custom("#0f172a", "#fef3c7") }
    expect(chartContrast(onItsCard, "light")).toBeCloseTo(contrastRatio(hexToOklch("#1e293b"), hexToOklch("#0f172a")), 5)
    expect(chartContrast(onItsCard, "dark")).toBeGreaterThan(3)
    // A shipped palette is shadcn's to answer for.
    expect(chartContrast(DEFAULT_THEME_CONFIG, "light")).toBe(21)
  })

  it.each([{ preset: "blue" }, custom("#7c3aed", "#7c3aed")])(
    "keeps a theme's gray fill off a custom base and a chosen card, and on a shipped base ($preset)",
    (theme) => {
      const shipped = buildThemeVars({ ...DEFAULT_THEME_CONFIG, theme })
      const base = buildThemeVars({ ...DEFAULT_THEME_CONFIG, theme, base: custom("#1e3a5f", "#1e3a5f") })
      const card = buildThemeVars({ ...DEFAULT_THEME_CONFIG, theme, card: custom("#1e3a5f", "#1e3a5f") })
      const blue = THEMES.find((entry) => entry.name === "blue")!.cssVars
      for (const mode of ["light", "dark"] as const) {
        expect(shipped[mode].secondary).toBe(blue[mode].secondary)
        expect(base[mode].secondary).toBe(base[mode].muted)
        expect(base[mode]["secondary-foreground"]).toBe(base[mode].foreground)
        expect(card[mode].secondary).toBe(blue[mode].secondary)
        expect(card[mode]["card-secondary"]).toBe(card[mode]["card-muted"])
        expect(card[mode]["card-secondary-foreground"]).toBe(card[mode]["card-foreground"])
      }
    }
  )

  it.each(["light", "dark"] as const)("writes error text that reads on every custom base (%s)", (mode) => {
    for (const colour of GRID) {
      const vars = buildThemeVars({ ...DEFAULT_THEME_CONFIG, base: custom(colour, colour) })[mode]
      const [page, card, body, red] = ["background", "card", "card-foreground", "destructive"].map((name) => seenAs(vars[name]))
      expect(contrastRatio(page, red), `page ${colour}`).toBeGreaterThanOrEqual(4.5)
      // A mid-tone's card can be one that no text reads on at 4.5:1.
      expect(contrastRatio(card, red), `card ${colour}`).toBeGreaterThanOrEqual(Math.min(4.5, contrastRatio(card, body)))
    }
    // And on the tint of a destructive button, on a mid-blue and on a pale cream
    // page: the mode's own red read 3.2 to 4.4 there.
    for (const colour of ["#27496d", "#fdf4dc"]) {
      const vars = buildThemeVars({ ...DEFAULT_THEME_CONFIG, base: custom(colour, colour) })[mode]
      const [page, red] = [seenAs(vars.background), seenAs(vars.destructive)]
      expect(contrastRatio(blendOver(red, mode === "light" ? 0.1 : 0.2, page), red), colour).toBeGreaterThanOrEqual(4.5)
      expect(red.c, `${colour} keeps a red one can see`).toBeGreaterThan(0.03)
    }
  })

  it("ignores a custom choice that lost its colour instead of rendering a hole", () => {
    const { light } = buildThemeVars({
      ...DEFAULT_THEME_CONFIG,
      theme: { preset: "custom", light: null, dark: null },
    })
    expect(light.primary).toBe(presetBlock(":root").primary)
  })

  it("seeds a switch to custom with the colour on screen", () => {
    const config: ThemeConfig = { ...DEFAULT_THEME_CONFIG, theme: { preset: "blue" } }
    const seeded = currentColorHex(config, "theme", "light")
    const after = buildThemeVars({ ...config, theme: custom(seeded, seeded) })
    const before = buildThemeVars(config)
    expect(parseOklch(after.light.primary)!.l).toBeCloseTo(parseOklch(before.light.primary)!.l, 2)
  })
})

describe("a chosen card colour", () => {
  const build = (light: string, dark: string, rest: Partial<ThemeConfig> = {}) =>
    buildThemeVars({ ...DEFAULT_THEME_CONFIG, ...rest, card: custom(light, dark) })

  it("is the card exactly, and the page inside it, in each mode its own", () => {
    const { light, dark } = build("#0f172a", "#ffffff")
    expect([light.card, light["card-background"]]).toEqual(["#0f172a", "#0f172a"])
    expect([dark.card, dark["card-background"]]).toEqual(["#ffffff", "#ffffff"])
  })

  it("is worn by what opens over the page, and leaves the page itself as it was", () => {
    const before = buildThemeVars(DEFAULT_THEME_CONFIG)
    const after = build("#0f172a", "#ffffff")
    for (const mode of ["light", "dark"] as const) {
      expect(after[mode].popover).toBe(after[mode].card)
      expect(after[mode]["popover-foreground"]).toBe(after[mode]["card-foreground"])
      const outside = Object.keys(before[mode]).filter((name) => !/^(card|popover)/.test(name))
      expect(outside.length).toBeGreaterThan(25)
      for (const name of outside) expect(after[mode][name], `${mode} ${name}`).toBe(before[mode][name])
    }
  })

  it("gives the card's rule a token for each of the page's it replaces", () => {
    const rule = presetBlock(".bg-card")
    expect(rule).toEqual({
      ...Object.fromEntries(CARD_TOKENS.map((name) => [name, `var(--card-${name})`])),
      foreground: "var(--card-foreground)",
    })
  })

  it("gives a tab that is not selected the card's secondary text, and today's mix until then", () => {
    const { light, dark } = build("#14532d", "#fef3c7")
    expect(light["card-tab-foreground"]).toBe(light["card-muted-foreground"])
    expect(dark["card-tab-foreground"]).toBe(dark["card-muted-foreground"])
    expect(buildThemeVars(DEFAULT_THEME_CONFIG).light["card-tab-foreground"]).toBe("var(--tab-foreground)")
  })

  it("keeps a colourful theme's own colour, and lets a gray one follow the card", () => {
    const blue = build("#0f172a", "#0f172a", { theme: { preset: "blue" } })
    expect(blue.light["card-primary"]).toBe(blue.light.primary)
    const gray = build("#0f172a", "#0f172a")
    expect(gray.light["card-primary"]).not.toBe(gray.light.primary)
    expect(contrastRatio(hexToOklch("#0f172a"), parseOklch(gray.light["card-primary"])!)).toBeGreaterThanOrEqual(4.5)
  })

  it("seeds a switch to custom with the card on screen, in both modes", () => {
    for (const base of [DEFAULT_THEME_CONFIG.base, { preset: "mauve" }, custom("#1e3a8a", "#fef3c7")]) {
      const config: ThemeConfig = { ...DEFAULT_THEME_CONFIG, base }
      const vars = buildThemeVars(config)
      for (const mode of ["light", "dark"] as const) {
        expect(currentColorHex(config, "card", mode)).toBe(oklchToHex(parseOklch(vars[mode].card)!))
      }
    }
  })
})

describe("a chosen border of cards", () => {
  const cardBorder = custom("#0d9488", "#f59e0b")

  it("is one token more, exact and each mode's own, and moves no other", () => {
    for (const rest of [{}, { card: custom("#0f172a", "#ffffff") }]) {
      const config: ThemeConfig = { ...DEFAULT_THEME_CONFIG, ...rest }
      const before = buildThemeVars(config)
      expect(Object.keys(before.light)).not.toContain("card-outline")
      expect(buildThemeVars({ ...config, cardBorder })).toEqual({
        light: { ...before.light, "card-outline": "#0d9488" },
        dark: { ...before.dark, "card-outline": "#f59e0b" },
      })
    }
  })

  it("is said to be automatic in a preview, which would inherit the page's", () => {
    const outlines = (config: ThemeConfig) =>
      [...themeCss(buildThemeVars(config), "preview").matchAll(/--card-outline:([^;]+);/g)].map((match) => match[1])
    expect(outlines(DEFAULT_THEME_CONFIG)).toEqual(["initial", "initial"])
    expect(outlines({ ...DEFAULT_THEME_CONFIG, cardBorder })).toEqual(["#0d9488", "#f59e0b"])
    expect(themeCss(buildThemeVars(DEFAULT_THEME_CONFIG))).not.toContain("card-outline")
  })

  it("seeds a switch to custom with the line on screen, as a colour a picker can hold", () => {
    const css = repoFile("Auth_UI/packages/ui/src/preset.css")
    expect(css).toContain(`var(--outline-share, ${OUTLINE_SHARE.light * 100}%)`)
    expect(css).toContain(`--outline-share: ${OUTLINE_SHARE.dark * 100}%;`)
    expect(currentColorHex(DEFAULT_THEME_CONFIG, "cardBorder", "light")).toBe("#f3f3f3")
    for (const card of [null, custom("#0f172a", "#fef3c7")]) {
      const config: ThemeConfig = { ...DEFAULT_THEME_CONFIG, card }
      const vars = buildThemeVars(config)
      for (const mode of ["light", "dark"] as const) {
        const line = blendOver(seenAs(vars[mode]["card-foreground"]), OUTLINE_SHARE[mode], parseOklch(vars[mode].background)!)
        expect(currentColorHex(config, "cardBorder", mode)).toBe(oklchToHex(line))
      }
    }
    expect(currentColorHex({ ...DEFAULT_THEME_CONFIG, cardBorder }, "cardBorder", "dark")).toBe("#f59e0b")
  })
})

describe("a chosen side menu", () => {
  const menu = { sidebar: custom("#0f172a", "#e2e8f0") }

  it("is exact, with its text, border, ring and hover from it", () => {
    const { light, dark } = buildThemeVars({ ...DEFAULT_THEME_CONFIG, ...menu })
    const shipped = buildThemeVars(DEFAULT_THEME_CONFIG)
    expect([light.sidebar, dark.sidebar]).toEqual(["#0f172a", "#e2e8f0"])
    for (const name of ["foreground", "accent", "accent-foreground", "border", "ring"]) {
      expect(light[`sidebar-${name}`], name).not.toBe(shipped.light[`sidebar-${name}`])
    }
    expect(light.card).toBe(shipped.light.card)
    expect(light.background).toBe(shipped.light.background)
  })

  it("draws the selected item as the hover while nobody chose a colour for it", () => {
    const { light } = buildThemeVars({ ...DEFAULT_THEME_CONFIG, ...menu })
    expect(light["sidebar-active"]).toBe("var(--sidebar-accent)")
    expect(light["sidebar-active-foreground"]).toBe("var(--sidebar-accent-foreground)")
  })

  it("keeps the selected item's colour apart from the hover's", () => {
    const before = buildThemeVars(DEFAULT_THEME_CONFIG)
    const { light, dark } = buildThemeVars({
      ...DEFAULT_THEME_CONFIG,
      sidebarActive: custom("#1d4ed8", "#fde047"),
    })
    expect([light["sidebar-active"], dark["sidebar-active"]]).toEqual(["#1d4ed8", "#fde047"])
    expect(light["sidebar-accent"]).toBe(before.light["sidebar-accent"])
    expect(dark["sidebar-accent"]).toBe(before.dark["sidebar-accent"])
  })

  it("seeds a switch to custom with what is on screen: the menu, and its hover for the item", () => {
    for (const config of [DEFAULT_THEME_CONFIG, { ...DEFAULT_THEME_CONFIG, ...menu }]) {
      const vars = buildThemeVars(config)
      for (const mode of ["light", "dark"] as const) {
        const shown = (name: string) => {
          const value = vars[mode][name]
          return value.startsWith("#") ? value : oklchToHex(parseOklch(value)!)
        }
        expect(currentColorHex(config, "sidebar", mode)).toBe(shown("sidebar"))
        expect(currentColorHex(config, "sidebarActive", mode)).toBe(shown("sidebar-accent"))
      }
    }
  })
})

describe("text on a chosen colour", () => {
  it.each(["light", "dark"] as const)("is readable on every colour, or reported (%s)", (mode) => {
    let reported = 0
    // The last two read 4.49:1 while the red was measured on a rounded card.
    for (const colour of [...GRID, "#ee2255", "#ee1111"]) {
      const vars = buildThemeVars({
        ...DEFAULT_THEME_CONFIG,
        card: custom(colour, colour),
        sidebar: custom(colour, colour),
        sidebarActive: custom(colour, colour),
      })[mode]
      const ground = hexToOklch(colour)
      const seen = (name: string) => seenAs(vars[name])
      const on = (name: string, under = ground) => contrastRatio(under, seen(name))
      const muted = seen("card-muted")
      // A field is filled with the input colour at half strength (`bg-input/50`).
      const input = parseOklch(vars["card-input"])!
      const field = blendOver(input, (input.alpha ?? 1) / 2, ground)

      // On the colour itself: always.
      for (const name of ["card-foreground", "card-muted-foreground", "card-destructive", "sidebar-foreground", "sidebar-active-foreground"]) {
        expect(on(name), `${name} on ${colour}`).toBeGreaterThanOrEqual(4.5)
      }

      // On the fills within it: always, or the editor says the exact ratio.
      const weakest = Math.min(
        on("card-foreground"),
        on("card-muted-foreground"),
        on("card-foreground", muted),
        on("card-muted-foreground", muted),
        on("card-foreground", field),
        on("card-muted-foreground", field)
      )
      const measured = surfaceReadability("card", colour, mode)
      expect(measured, colour).toBeCloseTo(weakest, 5)
      if (measured < 4.5) reported++
      expect(surfaceReadability("sidebar", colour, mode), `menu ${colour}`).toBeCloseTo(
        Math.min(
          on("sidebar-foreground"),
          on("sidebar-accent-foreground", seen("sidebar-accent"))
        ),
        5
      )
    }
    // A measure that never warned, or always did, would say nothing.
    expect(reported).toBeLessThan(GRID.length / 4)
  })

  it("measures the card itself, which the page's measure never did", () => {
    // Its secondary text read 2.98:1 on the card while the page's measure answered 4.63.
    const vars = buildThemeVars({ ...DEFAULT_THEME_CONFIG, card: custom("#6b7280", "#6b7280") }).light
    expect(
      contrastRatio(hexToOklch("#6b7280"), parseOklch(vars["card-muted-foreground"])!)
    ).toBeGreaterThanOrEqual(4.5)
  })

  it("moves the red only where it does not read already", () => {
    const { light, dark } = buildThemeVars({
      ...DEFAULT_THEME_CONFIG,
      card: custom("#ffffff", "#ffffff"),
    })
    const red = parseOklch(light.destructive)!
    expect(Math.abs(parseOklch(light["card-destructive"])!.l - red.l)).toBeLessThan(0.06)
    expect(parseOklch(dark["card-destructive"])!.l).toBeLessThan(parseOklch(dark.destructive)!.l)
  })
})

describe("inkFor", () => {
  it("picks dark text on a light colour and light text on a dark one", () => {
    expect(inkFor({ l: 0.95, c: 0.05, h: 100 }).l).toBeLessThan(0.5)
    expect(inkFor({ l: 0.3, c: 0.1, h: 260 }).l).toBeGreaterThan(0.5)
  })
})

describe("themeCss", () => {
  it("outranks preset.css by specificity and carries both modes", () => {
    const css = themeCss(buildThemeVars(DEFAULT_THEME_CONFIG))
    expect(css.startsWith("html:root,html .light{--background:oklch(1 0 0);")).toBe(true)
    expect(css).toContain("}html.dark,html .dark{--background:oklch(0.145 0 0);")
  })

  const px = (value: number) => ({ preset: "custom" as const, px: value })

  it("writes no rule of a device that has no heights of its own", () => {
    expect(themeCss(buildThemeVars(DEFAULT_THEME_CONFIG))).not.toContain("@media")
  })

  it("writes a tablet's and a phone's heights after the computer's, over every width between them", () => {
    const css = themeCss(
      buildThemeVars({
        ...DEFAULT_THEME_CONFIG,
        controlSizeTablet: px(40),
        tableRowHeightTablet: px(52),
        controlSizePhone: px(48),
        tableRowHeightPhone: px(56),
      })
    )
    const at = "html:where(:not([data-computer-heights]))"
    // A zoomed window can be 767.5px wide: two ranges that meet leave no gap.
    expect(css.slice(css.indexOf("@media"))).toBe(
      `@media (768px <= width < 1024px){${at}:root,${at} .light{--control-height:2.5rem;--table-row-height:3.25rem;}}` +
        `@media (width < 768px){${at}:root,${at} .light{--control-height:3rem;--table-row-height:3.5rem;}}`
    )
    expect(css.indexOf("@media")).toBeGreaterThan(css.indexOf("html.dark,html .dark{"))
  })

  it("leaves a phone to the computer when only the tablet has heights of its own", () => {
    const vars = buildThemeVars({ ...DEFAULT_THEME_CONFIG, controlSizeTablet: px(48) })
    expect(vars.tablet).toEqual({ "control-height": "3rem", "table-row-height": "3rem" })
    expect(vars.phone).toBeUndefined()
  })

  it("draws a scope at the device it is asked for, whatever the window, in both modes", () => {
    const vars = buildThemeVars({
      ...DEFAULT_THEME_CONFIG,
      controlSizeTablet: px(40),
      controlSizePhone: px(48),
    })
    const heights = (css: string) => [...css.matchAll(/--control-height:([^;]+);/g)].map((m) => m[1])
    expect(heights(themeCss(vars, "preview"))).toEqual(["2.25rem", "2.25rem"])
    expect(heights(themeCss(vars, "preview", "tablet"))).toEqual(["2.5rem", "2.5rem"])
    expect(heights(themeCss(vars, "preview", "phone"))).toEqual(["3rem", "3rem"])
    expect(themeCss(vars, "preview", "phone")).not.toContain("@media")
  })

  it("paints a scope with every token of the page, so a preview shows what is saved", () => {
    const css = themeCss(buildThemeVars(DEFAULT_THEME_CONFIG), "preview")
    for (const mode of [".light{", ".dark{"]) {
      const rule = css.slice(css.indexOf(mode), css.indexOf("}", css.indexOf(mode)))
      for (const name of Object.keys(presetBlock("both"))) {
        if (name.startsWith("tab-")) continue
        expect(rule, `${mode} ${name}`).toContain(`--${name}:`)
      }
    }
  })

  it("drops anything that could close the rule", () => {
    const css = themeCss({
      light: { primary: "red}body{display:none", "x;y": "red", ok: "oklch(0.5 0.1 20)" },
      dark: {},
    })
    expect(css).toBe("html:root,html .light{--ok:oklch(0.5 0.1 20);}html.dark,html .dark{}")
  })
})

describe("the header icon size", () => {
  const rem = (px: number) => `${px / 16}rem`

  it("writes the icon and button of each size once, on the light (root) block", () => {
    for (const size of HEADER_ICON_SIZES) {
      const { light, dark } = buildThemeVars({ ...DEFAULT_THEME_CONFIG, headerIconSize: size })
      const px = HEADER_ICON_SIZE_PX[size]
      expect(light["header-icon"], size).toBe(rem(px.icon))
      expect(light["header-button"], size).toBe(rem(px.button))
      expect(dark["header-button"]).toBeUndefined()
    }
  })

  it("has the owner's two sizes, Google's button by default, both inside the 56px header", () => {
    // No larger size (owner, 2026-11-02), and the avatar takes the button's
    // size, so no avatar size of its own exists to drift.
    expect(HEADER_ICON_SIZE_PX).toEqual({
      small: { icon: 16, button: 36 },
      default: { icon: 20, button: 40 },
    })
    expect(DEFAULT_THEME_CONFIG.headerIconSize).toBe("default")
    for (const px of Object.values(HEADER_ICON_SIZE_PX)) {
      expect(px.button).toBeLessThan(56)
      expect(px.icon).toBeLessThan(px.button)
    }
  })

  it("grows the icon as much as its button from one size to the next", () => {
    // Owner, 2026-11-02: with Google's 24px icon the default grew the icon 8px
    // for a 4px larger button, and it read as out of proportion. Each size
    // checked on its own never showed it; the step between them does.
    const sizes = HEADER_ICON_SIZES.map((size) => HEADER_ICON_SIZE_PX[size])
    expect(sizes.length).toBeGreaterThan(1)
    for (let index = 1; index < sizes.length; index++) {
      expect(sizes[index].icon - sizes[index - 1].icon).toBe(sizes[index].button - sizes[index - 1].button)
    }
  })
})

describe("the engine version", () => {
  // Browsers reuse a stylesheet computed for the same configuration and the
  // same THEME_ENGINE_VERSION. If this fingerprint moves, what the engine
  // computes moved: bump THEME_ENGINE_VERSION (theme-config.ts) and record
  // both new values here, or visitors keep the colours of the old engine.
  const RECORDED = {
    version: 9,
    fingerprint: "45cb426ddde73812",
  }

  /**
   * Version 6's fingerprint, the last before cards, the side menu and the
   * narrower devices had choices of their own (OI-348). Without the tokens they
   * added, this version computes the same stylesheets to the letter: nobody's
   * appearance changes until somebody makes one of those choices.
   *
   * Version 9 draws charts in a custom colour as it was chosen, and lets a custom
   * base reach its error text and its neutral fill (OI-352): those tokens of the
   * custom samples are left out of the fingerprint, which version 8 gives too.
   */
  const BEFORE_THE_OPTIONAL_CHOICES = "6b8ebf9c7a9bf272"
  const MOVED_ON_CUSTOM_COLOURS = /^(chart-\d|destructive|secondary|secondary-foreground)$/

  const fingerprintOf = (stylesheets: string[]) =>
    createHash("sha256").update(stylesheets.join("\n")).digest("hex").slice(0, 16)

  // The configurations version 6 was recorded with. Add a new choice's samples
  // to `OPTIONAL` below, never here.
  const SAMPLES: ThemeConfig[] = [
      DEFAULT_THEME_CONFIG,
      ...BASE_COLOR_NAMES.flatMap((base) =>
        themeNamesForBase(base).map((name) => ({
          ...DEFAULT_THEME_CONFIG,
          base: { preset: base },
          theme: { preset: name },
          chart: { preset: name },
        }))
      ),
      ...["#ffffff", "#000000", "#1e3a8a", "#fef3c7", "#8a8a8a", "#7c3aed"].map((hex) => ({
        base: custom(hex, hex),
        theme: custom(hex, hex),
        chart: custom(hex, hex),
        radius: "large" as const,
        menuAccent: "bold" as const,
        controlSize: { preset: "default" as const },
        tableRowHeight: { preset: "default" as const },
        headerIconSize: "default" as const,
      })).map((config) => ({ ...DEFAULT_THEME_CONFIG, ...config })),
      ...SIZE_STEPS.map((step) => ({
        ...DEFAULT_THEME_CONFIG,
        controlSize: { preset: step },
        tableRowHeight: { preset: step },
      })),
      {
        ...DEFAULT_THEME_CONFIG,
        controlSize: { preset: "custom" as const, px: 30 },
        tableRowHeight: { preset: "custom" as const, px: 61 },
      },
      ...HEADER_ICON_SIZES.map((headerIconSize) => ({ ...DEFAULT_THEME_CONFIG, headerIconSize })),
    ]

  const OPTIONAL: ThemeConfig[] = [
    ...["#ffffff", "#000000", "#1e3a5f", "#dbeafe", "#6b7280", "#aa44dd"].map((hex) => ({
      ...DEFAULT_THEME_CONFIG,
      card: custom(hex, hex),
      sidebar: custom(hex, hex),
      sidebarActive: custom(hex, hex),
    })),
    {
      ...DEFAULT_THEME_CONFIG,
      controlSizeTablet: { preset: "comfortable" },
      tableRowHeightTablet: { preset: "comfortable" },
      controlSizePhone: { preset: "custom", px: 48 },
    },
    { ...DEFAULT_THEME_CONFIG, cardBorder: custom("#0d9488", "#f59e0b") },
  ]

  it("changes whenever the computed stylesheets change", () => {
    const fingerprint = fingerprintOf(
      [...SAMPLES, ...OPTIONAL].map((config) => themeCss(buildThemeVars(config)))
    )
    expect({ version: THEME_ENGINE_VERSION, fingerprint }).toEqual(RECORDED)
  })

  it("computes what version 6 did for whoever makes none of the optional choices", () => {
    const added = new Set([...CARD_TOKENS.map((name) => `card-${name}`), "sidebar-active", "sidebar-active-foreground"])
    const asBefore = (vars: ThemeVars, isCustom: boolean) =>
      Object.fromEntries(
        Object.entries(vars).filter(
          ([name]) => !added.has(name) && !(isCustom && MOVED_ON_CUSTOM_COLOURS.test(name))
        )
      )
    const fingerprint = fingerprintOf(
      SAMPLES.map((config) => {
        const { light, dark, ...devices } = buildThemeVars(config)
        expect(devices).toEqual({})
        const isCustom = config.base.preset === "custom"
        return themeCss({ light: asBefore(light, isCustom), dark: asBefore(dark, isCustom) })
      })
    )
    expect(fingerprint).toBe(BEFORE_THE_OPTIONAL_CHOICES)
  })
})

describe("the API's vocabulary", () => {
  // ThemePresets.cs is the list the API validates against; the registry copy
  // is what the console renders. A name only one side knows is either a
  // setting the API refuses or one the console silently draws as the default.
  const source = repoFile("Auth/Auth.Domain/Constants/ThemePresets.cs")

  function csharpList(name: string): string[] {
    const match = new RegExp(`${name} =\\s*\\[([^\\]]*)\\]`).exec(source)
    expect(match, `${name} in ThemePresets.cs`).not.toBeNull()
    return [...match![1].matchAll(/"([a-z-]+)"/g)].map((m) => m[1])
  }

  it("names the same base colours, in the same order", () => {
    expect(csharpList("BaseColors")).toEqual([...BASE_COLOR_NAMES])
  })

  it("names the same colourful themes, in the same order", () => {
    expect(csharpList("AccentColors")).toEqual(ACCENT_COLOR_NAMES)
    expect(ACCENT_COLOR_NAMES).toHaveLength(17)
  })

  it("names the same radii and menu accents", () => {
    expect(csharpList("Radii")).toEqual(RADIUS_OPTIONS.map((r) => r.name))
    expect(csharpList("MenuAccents")).toEqual([...MENU_ACCENT_OPTIONS])
  })

  it("names the same header icon sizes, in the same order", () => {
    expect(csharpList("HeaderIconSizes")).toEqual([...HEADER_ICON_SIZES])
  })

  function csharpNumbers(name: string): number[] {
    const match = new RegExp(`${name} =\\s*\\[([^\\]]*)\\]`).exec(source)
    expect(match, `${name} in ThemePresets.cs`).not.toBeNull()
    return [...match![1].matchAll(/\d+/g)].map((m) => Number(m[0]))
  }

  function csharpInt(name: string): number | undefined {
    const value = new RegExp(`const int ${name} = (\\d+);`).exec(source)?.[1]
    return value === undefined ? undefined : Number(value)
  }

  it("names the same size steps and heights, in the same order", () => {
    expect(csharpList("Sizes")).toEqual([...SIZE_STEPS])
    expect(csharpNumbers("ControlHeightsPx")).toEqual(SIZE_STEPS.map((step) => CONTROL_HEIGHT.steps[step]))
    expect(csharpNumbers("TableRowHeightsPx")).toEqual(SIZE_STEPS.map((step) => TABLE_ROW_HEIGHT.steps[step]))
    expect(csharpInt("MinControlHeightPx")).toBe(CONTROL_HEIGHT.min)
    expect(csharpInt("MaxControlHeightPx")).toBe(CONTROL_HEIGHT.max)
    expect(csharpInt("MinTableRowHeightPx")).toBe(TABLE_ROW_HEIGHT.min)
    expect(csharpInt("MaxTableRowHeightPx")).toBe(TABLE_ROW_HEIGHT.max)
  })

  it("keeps every pair of steps valid: the lowest row is no lower than the tallest control", () => {
    expect(Math.min(...Object.values(TABLE_ROW_HEIGHT.steps))).toBeGreaterThanOrEqual(
      Math.max(...Object.values(CONTROL_HEIGHT.steps))
    )
  })

  it("has the same defaults", () => {
    const constant = (name: string) =>
      new RegExp(`${name} = "([a-z-]+)"`).exec(source)?.[1]
    expect(constant("DefaultSize")).toBe(DEFAULT_THEME_CONFIG.controlSize.preset)
    expect(constant("DefaultSize")).toBe(DEFAULT_THEME_CONFIG.tableRowHeight.preset)
    expect(constant("DefaultBaseColor")).toBe(DEFAULT_THEME_CONFIG.base.preset)
    expect(constant("DefaultTheme")).toBe(DEFAULT_THEME_CONFIG.theme.preset)
    expect(constant("DefaultChartColor")).toBe(DEFAULT_THEME_CONFIG.chart.preset)
    expect(constant("DefaultRadius")).toBe(DEFAULT_THEME_CONFIG.radius)
    expect(constant("DefaultMenuAccent")).toBe(DEFAULT_THEME_CONFIG.menuAccent)
    expect(constant("DefaultHeaderIconSize")).toBe(DEFAULT_THEME_CONFIG.headerIconSize)
  })

  it("names the optional choices as the API does, and sends them all", () => {
    const value = repoFile("Auth/Auth.Domain/ValueObjects/PlatformTheme.cs")
    const slots = [...value.matchAll(/const string \w+Slot = "(\w+)";/g)].map((m) => m[1])
    expect(slots).toEqual(expect.arrayContaining(["card", "controlSizeTablet"]))
    expect(Object.keys(DEFAULT_THEME_CONFIG)).toEqual(expect.arrayContaining(slots))
    expect(Object.keys(toThemeRequest(DEFAULT_THEME_CONFIG)).sort()).toEqual(
      Object.keys(DEFAULT_THEME_CONFIG).sort()
    )
  })

  it("offers a base itself and the colourful themes, as shadcn does", () => {
    expect(themeNamesForBase("stone")).toEqual(["stone", ...ACCENT_COLOR_NAMES])
    expect(themeNamesForBase("custom")).toEqual(ACCENT_COLOR_NAMES)
  })
})

import { existsSync, readFileSync } from "node:fs"
import { dirname, join } from "node:path"

import { describe, expect, it } from "vitest"

import {
  CONTROL_HEIGHT,
  DEFAULT_THEME_CONFIG,
  DEVICES,
  OWN_CHOICE_NAMES,
  TABLE_ROW_HEIGHT,
  heightsOn,
  mergeAppearance,
  sizePx,
  themeConfigKey,
  toApplicationAppearance,
  toThemeConfig,
  toThemeRequest,
  type OwnChoice,
  type ThemeConfig,
} from "./theme-config"

const NOTHING_OPTIONAL = {
  card: null,
  cardBorder: null,
  sidebar: null,
  sidebarActive: null,
  controlSizeTablet: null,
  controlSizePhone: null,
  tableRowHeightTablet: null,
  tableRowHeightPhone: null,
}

/** Every optional choice made, each with a value no other slot has. */
const EVERY_OPTIONAL = {
  card: { preset: "custom", light: "#c10001", dark: "#c20002" },
  cardBorder: { preset: "custom", light: "#c70007", dark: "#c80008" },
  sidebar: { preset: "custom", light: "#c30003", dark: "#c40004" },
  sidebarActive: { preset: "custom", light: "#c50005", dark: "#c60006" },
  controlSizeTablet: { preset: "custom" as const, px: 41 },
  controlSizePhone: { preset: "custom" as const, px: 45 },
  tableRowHeightTablet: { preset: "custom" as const, px: 53 },
  tableRowHeightPhone: { preset: "custom" as const, px: 59 },
}

type OptionalSlot = keyof typeof EVERY_OPTIONAL
const OPTIONAL_SLOTS = Object.keys(EVERY_OPTIONAL) as OptionalSlot[]

describe("the optional choices", () => {
  it("land each in its own place, from the answer to the request", () => {
    const config = toThemeConfig({ ...DEFAULT_THEME_CONFIG, ...EVERY_OPTIONAL })
    expect(config).toMatchObject(EVERY_OPTIONAL)
    expect(toThemeRequest(config)).toMatchObject(EVERY_OPTIONAL)
  })

  it("are unmade in the default appearance, and in the request made of it", () => {
    expect(DEFAULT_THEME_CONFIG).toMatchObject(NOTHING_OPTIONAL)
    expect(toThemeRequest(DEFAULT_THEME_CONFIG)).toMatchObject(NOTHING_OPTIONAL)
  })

  it.each(OPTIONAL_SLOTS)("give the remembered stylesheet another identity: %s", (slot) => {
    // Otherwise the saved choice never shows: the old stylesheet still answers to its key.
    expect(themeConfigKey({ ...DEFAULT_THEME_CONFIG, [slot]: EVERY_OPTIONAL[slot] })).not.toBe(
      themeConfigKey(DEFAULT_THEME_CONFIG)
    )
  })

  it.each([
    ["absent", undefined],
    ["a registry's name", { preset: "blue" }],
    ["one mode only", { preset: "custom", light: "#112233" }],
    ["a later version's", { preset: "gradient", light: "#112233", dark: "#445566" }],
  ])("read a colour that is %s as unmade", (_, value) => {
    for (const slot of ["card", "cardBorder", "sidebar", "sidebarActive"] as const) {
      expect(toThemeConfig({ [slot]: value })[slot], slot).toBeNull()
    }
  })

  it.each([
    ["absent", undefined],
    ["an unknown step", { preset: "spacious" }],
    ["out of bounds", { preset: "custom", px: 99 }],
  ])("read a device's height that is %s as the computer's", (_, value) => {
    for (const slot of OPTIONAL_SLOTS.slice(4)) {
      expect(toThemeConfig({ [slot]: value })[slot], slot).toBeNull()
    }
  })
})

describe("heightsOn", () => {
  const px = (value: number) => ({ preset: "custom" as const, px: value })

  it("follows the computer on a device that says nothing", () => {
    const config = { ...DEFAULT_THEME_CONFIG, controlSize: px(30), tableRowHeight: px(46) }
    for (const device of DEVICES) expect(heightsOn(config, device)).toEqual({ control: 30, row: 46 })
  })

  it("takes each device's own heights, and never the tablet's on a phone", () => {
    const tablet = { ...DEFAULT_THEME_CONFIG, controlSizeTablet: px(50), tableRowHeightTablet: px(60) }
    expect(heightsOn(tablet, "tablet")).toEqual({ control: 50, row: 60 })
    expect(heightsOn(tablet, "phone")).toEqual({ control: 36, row: 44 })
    expect(heightsOn(tablet, "computer")).toEqual({ control: 36, row: 44 })
  })

  it("raises a row left as the computer's to a taller control of the device", () => {
    const config = { ...DEFAULT_THEME_CONFIG, controlSizePhone: px(48) }
    expect(heightsOn(config, "phone")).toEqual({ control: 48, row: 48 })
    expect(heightsOn(config, "tablet")).toEqual({ control: 36, row: 44 })
  })
})

describe("toThemeConfig", () => {
  it("is the shipped preset for an API that sends no appearance", () => {
    expect(toThemeConfig(undefined)).toEqual(DEFAULT_THEME_CONFIG)
    expect(toThemeConfig(null)).toEqual(DEFAULT_THEME_CONFIG)
  })

  it("keeps what it knows and defaults only what it does not", () => {
    // An API newer than this bundle may know a radius this bundle does not;
    // the rest of the appearance still applies.
    const config = toThemeConfig({
      base: { preset: "stone" },
      theme: { preset: "custom", light: "#112233", dark: "#445566" },
      chart: {},
      radius: "enormous",
      menuAccent: "bold",
    })

    expect(config).toEqual({
      base: { preset: "stone", light: null, dark: null },
      theme: { preset: "custom", light: "#112233", dark: "#445566" },
      chart: DEFAULT_THEME_CONFIG.chart,
      radius: "default",
      menuAccent: "bold",
      controlSize: { preset: "default" },
      tableRowHeight: { preset: "default" },
      headerIconSize: "default",
      ...NOTHING_OPTIONAL,
    })
  })

  it("reads the header icon size, and the default for one it does not know or that is absent", () => {
    expect(toThemeConfig({ headerIconSize: "small" }).headerIconSize).toBe("small")
    expect(toThemeConfig({ headerIconSize: "default" }).headerIconSize).toBe("default")
    expect(toThemeConfig({ headerIconSize: "large" }).headerIconSize).toBe("default")
    expect(toThemeConfig({}).headerIconSize).toBe("default")
  })

  it("reads the two heights: a step, or custom pixels (int32 may arrive as a string)", () => {
    const config = toThemeConfig({
      controlSize: { preset: "compact", px: 99 },
      tableRowHeight: { preset: "custom", px: "61" },
    })

    expect(config.controlSize).toEqual({ preset: "compact" })
    expect(config.tableRowHeight).toEqual({ preset: "custom", px: 61 })
  })

  it.each([
    ["an API older than the heights", undefined],
    ["an unknown step", { preset: "spacious" }],
    ["custom without pixels", { preset: "custom" }],
    ["custom below the bounds", { preset: "custom", px: 27 }],
    ["custom above the bounds", { preset: "custom", px: 57 }],
    ["custom with a fraction", { preset: "custom", px: 33.5 }],
  ])("reads %s as the default height", (_, controlSize) => {
    expect(toThemeConfig({ controlSize }).controlSize).toEqual({ preset: "default" })
  })
})

describe("sizePx", () => {
  it("is each step's height, and a custom height as typed", () => {
    expect(sizePx({ preset: "compact" }, CONTROL_HEIGHT)).toBe(32)
    expect(sizePx({ preset: "default" }, CONTROL_HEIGHT)).toBe(36)
    expect(sizePx({ preset: "comfortable" }, TABLE_ROW_HEIGHT)).toBe(48)
    expect(sizePx({ preset: "custom", px: 50 }, TABLE_ROW_HEIGHT)).toBe(50)
    expect(sizePx({ preset: "custom", px: 80 }, TABLE_ROW_HEIGHT)).toBe(44)
  })
})

describe("toThemeRequest", () => {
  it("sends colours only with a custom choice", () => {
    const body = toThemeRequest({
      ...DEFAULT_THEME_CONFIG,
      base: { preset: "zinc", light: "#000000", dark: "#ffffff" },
      chart: { preset: "custom", light: "#16a34a", dark: "#22c55e" },
    })

    expect(body.base).toEqual({ preset: "zinc", light: null, dark: null })
    expect(body.chart).toEqual({ preset: "custom", light: "#16a34a", dark: "#22c55e" })
  })

  it("sends pixels only with a custom height", () => {
    const body = toThemeRequest({
      ...DEFAULT_THEME_CONFIG,
      controlSize: { preset: "comfortable", px: 30 },
      tableRowHeight: { preset: "custom", px: 52 },
    })

    expect(body.controlSize).toEqual({ preset: "comfortable", px: null })
    expect(body.tableRowHeight).toEqual({ preset: "custom", px: 52 })
  })
})

describe("themeConfigKey", () => {
  it("ignores leftover colours of a choice that is no longer custom", () => {
    // Otherwise switching away from custom and back to the saved preset would
    // still read as an unsaved change.
    expect(
      themeConfigKey({ ...DEFAULT_THEME_CONFIG, theme: { preset: "neutral", light: "#123456" } })
    ).toBe(themeConfigKey(DEFAULT_THEME_CONFIG))
    expect(
      themeConfigKey({ ...DEFAULT_THEME_CONFIG, controlSize: { preset: "default", px: 40 } })
    ).toBe(themeConfigKey(DEFAULT_THEME_CONFIG))
  })
})

describe("toThemeRequest — the header icon size", () => {
  it("sends the chosen size as its name", () => {
    expect(toThemeRequest({ ...DEFAULT_THEME_CONFIG, headerIconSize: "small" }).headerIconSize).toBe(
      "small"
    )
    expect(toThemeRequest(DEFAULT_THEME_CONFIG).headerIconSize).toBe("default")
  })
})

/** OI-353: an application's appearance takes each choice that is not its own from the platform's. */
describe("an application's appearance over the platform's", () => {
  const colour = (id: string) => ({ preset: "custom", light: `#${id}`, dark: `#${id.replace("0", "1")}` })
  const px = (value: number) => ({ preset: "custom" as const, px: value })
  // No slot has the value of another, nor the platform's the application's.
  const platform: ThemeConfig = {
    base: colour("a00001"),
    theme: colour("a00002"),
    chart: colour("a00003"),
    card: colour("a00004"),
    cardBorder: colour("a00005"),
    sidebar: colour("a00006"),
    sidebarActive: colour("a00007"),
    radius: "large",
    menuAccent: "bold",
    headerIconSize: "small",
    controlSize: px(50),
    tableRowHeight: px(61),
    controlSizeTablet: px(51),
    tableRowHeightTablet: px(62),
    controlSizePhone: px(52),
    tableRowHeightPhone: px(63),
  }
  const application: ThemeConfig = {
    base: colour("b00001"),
    theme: colour("b00002"),
    chart: colour("b00003"),
    card: colour("b00004"),
    cardBorder: colour("b00005"),
    sidebar: null,
    sidebarActive: null,
    radius: "none",
    menuAccent: "subtle",
    headerIconSize: "default",
    controlSize: px(30),
    tableRowHeight: px(41),
    controlSizeTablet: px(31),
    tableRowHeightTablet: px(42),
    controlSizePhone: px(32),
    tableRowHeightPhone: px(43),
  }
  const SLOTS: Record<OwnChoice, (keyof ThemeConfig)[]> = {
    base: ["base"],
    theme: ["theme"],
    chart: ["chart"],
    card: ["card"],
    cardBorder: ["cardBorder"],
    radius: ["radius"],
    menuAccent: ["menuAccent"],
    heights: [
      "controlSize",
      "tableRowHeight",
      "controlSizeTablet",
      "tableRowHeightTablet",
      "controlSizePhone",
      "tableRowHeightPhone",
    ],
  }
  const NAMES = Object.keys(SLOTS) as OwnChoice[]
  const of = (config: ThemeConfig, names: OwnChoice[]) =>
    Object.fromEntries(names.flatMap((name) => SLOTS[name]).map((slot) => [slot, config[slot]]))
  // The platform's alone, never followed: the side menu's colours and the header's icon size.
  const SHELL = { sidebar: null, sidebarActive: null, headerIconSize: "default" }

  it.each(NAMES)("has its own %s beside the platform's every other choice", (name) => {
    const others = NAMES.filter((each) => each !== name)
    expect(mergeAppearance({ theme: application, own: [name] }, platform)).toEqual({
      ...SHELL,
      ...of(platform, others),
      ...of(application, [name]),
    })
  })

  it.each(NAMES)("has the platform's %s beside its own every other choice", (name) => {
    const others = NAMES.filter((each) => each !== name)
    expect(mergeAppearance({ theme: application, own: others }, platform)).toEqual({
      ...SHELL,
      ...of(platform, [name]),
      ...of(application, others),
    })
  })

  it("is the saved one itself when every choice is its own, and the platform's when none is", () => {
    expect(mergeAppearance({ theme: application, own: NAMES }, platform)).toEqual(application)
    expect(mergeAppearance({ theme: application, own: [] }, platform)).toEqual({ ...platform, ...SHELL })
  })

  it("leaves a card to its own base where the platform's has no colour", () => {
    const plain = { ...platform, card: null, cardBorder: null }
    const merged = mergeAppearance({ theme: application, own: ["base"] }, plain)
    expect(merged).toMatchObject({ base: application.base, card: null, cardBorder: null })
  })

  it("reads no list as every choice its own, and an empty list as none", () => {
    expect(toApplicationAppearance(application, null)?.own).toEqual(NAMES)
    expect(toApplicationAppearance(application, undefined)?.own).toEqual(NAMES)
    expect(toApplicationAppearance(application, [])?.own).toEqual([])
    expect(toApplicationAppearance(application, ["heights", "sidebar", "base"])?.own).toEqual(["base", "heights"])
    expect(toApplicationAppearance(application, [])?.theme).toEqual(application)
    expect(toApplicationAppearance(null, ["base"])).toBeNull()
  })

  it("names the choices as the API does", () => {
    const names = domainSource("ThemeOwnChoices.cs").match(/AllNames =\s*\[([^\]]+)\]/)![1]
    const slots = domainSource("PlatformTheme.cs")
    const named = names
      .split(",")
      .map((entry) => entry.trim())
      .filter(Boolean)
      .map((entry) =>
        entry.startsWith('"')
          ? JSON.parse(entry)
          : slots.match(new RegExp(`const string ${entry.replace("PlatformTheme.", "")} = "(\\w+)"`))![1]
      )
    expect(named).toHaveLength(8)
    expect(OWN_CHOICE_NAMES).toEqual(named)
  })
})

/** A value object of the API's domain, read where it is written. */
function domainSource(name: string): string {
  for (let dir = process.cwd(); dir !== dirname(dir); dir = dirname(dir)) {
    const file = join(dir, "Auth/Auth.Domain/ValueObjects", name)
    if (existsSync(file)) return readFileSync(file, "utf8")
  }
  throw new Error(`${name} not found above ${process.cwd()}`)
}

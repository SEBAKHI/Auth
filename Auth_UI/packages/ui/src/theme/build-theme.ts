/*
 * Turns the platform's appearance settings into CSS variables, by the same
 * merge https://ui.shadcn.com/create performs (`buildRegistryTheme` in
 * shadcn's apps/v4/registry/config.ts):
 *
 *   1. the base colour's full token set,
 *   2. overlaid by the theme's tokens (primary, secondary, sidebar-primary…),
 *   3. chart-1…5 replaced by the chart colour's,
 *   4. menu accent "bold" copies primary into accent,
 *   5. a non-default radius replaces --radius.
 *
 * It also writes what shadcn's builder does not have: this platform's two
 * heights, --control-height and --table-row-height, for each device; the
 * header's icon sizes, --header-icon and --header-button; the colours of cards
 * and of the side menu, each with what stands on it; and the cards' outline.
 *
 * Each of the three colours may instead be "custom": one colour per mode,
 * from which this file derives the tokens shadcn would otherwise supply.
 * A custom base is taken literally (it is the page background); a custom
 * theme is the primary colour; a custom chart colour is what charts draw, and
 * their other shades are steps of lightness from it, away from the card. Text on
 * each is chosen for WCAG AA where any colour allows it, and `baseReadability`
 * reports a base where it does not.
 *
 * A chosen card or side menu colour is a custom base for that surface alone:
 * the same derivation, whose result is written to tokens of the surface.
 */

import {
  BLACK,
  WHITE,
  asPainted,
  blendOver,
  clampChromaToSrgb,
  contrastRatio,
  formatOklch,
  hexToOklch,
  isHexColor,
  oklchToHex,
  parseOklch,
  takesDarkText,
  type Oklch,
} from "./oklch"
import { THEMES } from "./shadcn-themes"
import {
  BASE_COLOR_NAMES,
  COMPUTER_FROM_PX,
  CONTROL_HEIGHT,
  CUSTOM_PRESET,
  DEFAULT_THEME_CONFIG,
  HEADER_ICON_SIZES,
  HEADER_ICON_SIZE_PX,
  MENU_ACCENT_OPTIONS,
  RADIUS_OPTIONS,
  SIZE_STEPS,
  TABLET_FROM_PX,
  TABLE_ROW_HEIGHT,
  hasOwnHeights,
  heightsOn,
  sizePx,
  type ColorChoice,
  type Device,
  type HeaderIconSize,
  type MenuAccent,
  type NarrowDevice,
  type RadiusName,
  type SizeChoice,
  type SizeScale,
  type SizeStep,
  type ThemeConfig,
} from "./theme-config"

export type ColorMode = "light" | "dark"
export type ThemeVars = Record<string, string>
/** The variables of each mode, and the heights of a narrower device that has its own. */
export type ThemeVarsByMode = Record<ColorMode, ThemeVars> &
  Partial<Record<NarrowDevice, ThemeVars>>

export {
  BASE_COLOR_NAMES,
  CONTROL_HEIGHT,
  CUSTOM_PRESET,
  DEFAULT_THEME_CONFIG,
  HEADER_ICON_SIZES,
  HEADER_ICON_SIZE_PX,
  MENU_ACCENT_OPTIONS,
  RADIUS_OPTIONS,
  SIZE_STEPS,
  TABLE_ROW_HEIGHT,
  sizePx,
  type ColorChoice,
  type HeaderIconSize,
  type MenuAccent,
  type RadiusName,
  type SizeChoice,
  type SizeScale,
  type SizeStep,
  type ThemeConfig,
}

/** The colourful themes every base colour can be combined with. */
export const ACCENT_COLOR_NAMES = THEMES.map((theme) => theme.name).filter(
  (name) => !(BASE_COLOR_NAMES as readonly string[]).includes(name)
)

/**
 * The registry options of the Theme and Chart Color pickers for a base colour:
 * that base itself (a monochrome theme), then every colourful theme. The same
 * rule as shadcn's `getThemesForBaseColor`; the API enforces it too. A custom
 * base has no registry entry to be monochrome with, so it gets the colourful
 * themes only.
 */
export function themeNamesForBase(baseName: string): string[] {
  const base = (BASE_COLOR_NAMES as readonly string[]).includes(baseName)
    ? [baseName]
    : []
  return [...base, ...ACCENT_COLOR_NAMES]
}

function registryVars(name: string, mode: ColorMode): ThemeVars | undefined {
  const theme = THEMES.find((entry) => entry.name === name)
  return theme ? { ...theme.cssVars[mode] } : undefined
}

function customColor(choice: ColorChoice, mode: ColorMode): Oklch | null {
  const hex = mode === "light" ? choice.light : choice.dark
  return hex && isHexColor(hex) ? hexToOklch(hex) : null
}

function isBaseName(name: string): boolean {
  return (BASE_COLOR_NAMES as readonly string[]).includes(name)
}

function isCustom(choice: ColorChoice): boolean {
  return choice.preset === CUSTOM_PRESET
}

const LIGHT_INK: Oklch = { l: 0.985, c: 0, h: 0 }
const DARK_INK: Oklch = { l: 0.205, c: 0, h: 0 }


/** WCAG AA for body text. */
const READABLE = 4.5

/**
 * Lightness steps of shadcn's Neutral, measured from the background toward
 * the text: how far each surface sits from the page in each scheme (light:
 * background 1, muted 0.97, border 0.922, ring 0.708; dark: background
 * 0.145, card 0.205, muted 0.269, ring 0.556).
 */
const STEPS = {
  light: { card: 0, sidebar: 0.015, muted: 0.03, border: 0.078, ring: 0.292 },
  dark: { card: 0.06, sidebar: 0.06, muted: 0.124, border: 0, ring: 0.411 },
} as const

/**
 * Text colour on a background: shadcn's ink (0.145 or 0.985) carrying a hint
 * of the background's hue, or pure black or white when the hint costs the
 * text its 4.5:1.
 */
function textOn(background: Oklch, dark: boolean): Oklch {
  const ink = clampChromaToSrgb({
    l: dark ? 0.145 : 0.985,
    c: Math.min(background.c, 0.02),
    h: background.h,
  })
  if (contrastRatio(background, ink) >= READABLE) return ink
  return dark ? BLACK : WHITE
}

/**
 * The base colour taken literally: the chosen colour IS the page background,
 * and every other surface keeps its distance from it on shadcn's own ladder
 * (cards, muted fills, borders, the sidebar), in the background's hue and
 * chroma. Text is dark or light by whichever reads better on that colour, so
 * a dark colour picked for light mode still gets light text.
 *
 * Muted text starts where shadcn puts it and moves toward the body text until
 * it reads at 4.5:1 on the muted fill. On a mid-tone background that can be
 * impossible; `baseReadability` reports it so the console can say so.
 *
 * For a `surface` (a card, the side menu), whose secondary text and links stand
 * on the colour itself and in its fields more than on a muted fill, they are
 * held to 4.5:1 there too, and a field whose fill would cost the text that is
 * filled the other way. A page keeps what it has always computed.
 */
function literalBase(
  background: Oklch,
  mode: ColorMode,
  use: "page" | "surface" = "page"
): ThemeVars {
  // The chart grays and shadcn's sidebar-primary stay as the registry writes
  // them for this mode; the theme overrides the rest anyway.
  const vars = registryVars("neutral", mode)!
  const bg = clampChromaToSrgb(background)
  const darkText = takesDarkText(bg)
  const steps = darkText ? STEPS.light : STEPS.dark
  const direction = darkText ? -1 : 1
  const fg = textOn(bg, darkText)

  const surface = (step: number): Oklch =>
    clampChromaToSrgb({
      l: Math.min(1, Math.max(0, bg.l + direction * step)),
      c: bg.c,
      h: bg.h,
    })
  // A surface that text sits on. shadcn lifts dark-scheme cards toward the
  // text; on a mid-tone that would leave the text unreadable, so the step is
  // taken the other way when that reads better.
  const textSurface = (step: number): Oklch => {
    const toward = surface(step)
    if (contrastRatio(toward, fg) >= READABLE) return toward
    const away = surface(-step)
    return contrastRatio(away, fg) > contrastRatio(toward, fg) ? away : toward
  }
  const card = textSurface(steps.card)
  const muted = textSurface(steps.muted)
  const border = darkText ? surface(steps.border) : { ...fg, alpha: 0.1 }
  let input: Oklch = darkText ? border : { ...fg, alpha: 0.15 }
  if (use === "surface" && contrastRatio(fieldFill(input, bg), asPainted(fg)) < READABLE) {
    input = { ...(darkText ? WHITE : BLACK), alpha: 0.15 }
  }

  // shadcn's muted text sits 52% (light) / 67% (dark) of the way from the
  // page to the body text; move further only as far as legibility needs.
  let share = darkText ? 0.52 : 0.67
  const between = (t: number): Oklch => ({
    l: bg.l + (fg.l - bg.l) * t,
    c: Math.min(bg.c, 0.02),
    h: bg.h,
  })
  const grounds = [asPainted(muted), fieldFill(input, bg), bg]
  const reads = (t: number): boolean => {
    if (use === "page") return contrastRatio(muted, between(t)) >= READABLE
    const text = asPainted(clampChromaToSrgb(between(t)))
    return grounds.every((ground) => contrastRatio(ground, text) >= READABLE)
  }
  while (share < 1 && !reads(share)) share += 0.02
  const mutedText = share >= 1 ? fg : clampChromaToSrgb(between(share))

  // Strong ink for primary surfaces: shadcn's 0.205 on light pages, 0.922 on
  // dark ones. A colourful or custom theme replaces both.
  const ink = clampChromaToSrgb({ l: darkText ? 0.205 : 0.922, c: Math.min(bg.c, 0.02), h: bg.h })
  const strong = use === "surface" && contrastRatio(bg, ink) < READABLE ? fg : ink
  const onStrong = textOn(strong, !darkText)

  // A page is painted in the rounded token, a chosen card in its very colour.
  const red = errorTextOn(
    use === "page" ? asPainted(bg) : bg,
    parseOklch(vars.destructive)!,
    mode,
    use === "page" ? asPainted(card) : undefined
  )

  const ring = formatOklch(surface(steps.ring))
  const text = formatOklch(fg)

  return {
    ...vars,
    background: formatOklch(bg),
    foreground: text,
    card: formatOklch(card),
    "card-foreground": text,
    popover: formatOklch(card),
    "popover-foreground": text,
    primary: formatOklch(strong),
    "primary-foreground": formatOklch(onStrong),
    secondary: formatOklch(muted),
    "secondary-foreground": text,
    muted: formatOklch(muted),
    "muted-foreground": formatOklch(mutedText),
    accent: formatOklch(muted),
    "accent-foreground": text,
    destructive: formatOklch(red),
    border: formatOklch(border),
    input: formatOklch(input),
    ring,
    sidebar: formatOklch(textSurface(steps.sidebar)),
    "sidebar-foreground": text,
    "sidebar-accent": formatOklch(muted),
    "sidebar-accent-foreground": text,
    "sidebar-border": formatOklch(border),
    "sidebar-ring": ring,
  }
}

/** What a field shows behind its text: the input colour at half strength (`bg-input/50`). */
function fieldFill(input: Oklch, ground: Oklch): Oklch {
  return blendOver(asPainted(input), (input.alpha ?? 1) / 2, ground)
}

/**
 * How well text reads on a custom base colour: the weakest of body text on
 * the page, on cards and on muted fills, and of muted text on muted fills. Below 4.5:1 the
 * console warns before saving; it does not refuse, because the colour is the
 * administrator's to choose.
 */
export function baseReadability(hex: string, mode: ColorMode): number {
  if (!isHexColor(hex)) return 21
  const vars = literalBase(hexToOklch(hex), mode)
  const read = (key: string) => parseOklch(vars[key])!
  return Math.min(
    contrastRatio(read("background"), read("foreground")),
    contrastRatio(read("card"), read("card-foreground")),
    contrastRatio(read("muted"), read("accent-foreground")),
    contrastRatio(read("muted"), read("muted-foreground"))
  )
}

/**
 * How well text reads on a chosen card or side menu colour: the weakest of its
 * texts on the colour itself and on the fills within it: muted (or hovered),
 * and a field's. A card has body and secondary text; the side menu has neither
 * secondary text nor fields.
 * `baseReadability` cannot say it: it never measures secondary text on the
 * colour itself.
 */
export function surfaceReadability(
  surface: "card" | "sidebar",
  hex: string,
  mode: ColorMode
): number {
  if (!isHexColor(hex)) return 21
  const vars = literalBase(hexToOklch(hex), mode, "surface")
  const read = (key: string) => asPainted(parseOklch(vars[key])!)
  const ground = hexToOklch(hex)
  const [texts, grounds] =
    surface === "card"
      ? [
          [read("foreground"), read("muted-foreground")],
          [ground, read("muted"), fieldFill(parseOklch(vars.input)!, ground)],
        ]
      : [[read("foreground")], [ground, read("muted")]]
  return Math.min(...grounds.flatMap((each) => texts.map((text) => contrastRatio(each, text))))
}

/**
 * Text on a custom primary: whichever of the preset's two inks reads better,
 * and pure white or black when neither reaches WCAG AA (4.5:1) — one of those
 * two always clears 4.58:1 against any colour.
 */
export function inkFor(background: Oklch): Oklch {
  const light = contrastRatio(background, LIGHT_INK)
  const dark = contrastRatio(background, DARK_INK)
  if (Math.max(light, dark) >= READABLE) return light >= dark ? LIGHT_INK : DARK_INK
  return contrastRatio(background, WHITE) >= contrastRatio(background, BLACK)
    ? WHITE
    : BLACK
}

/** The tokens a colourful shadcn theme sets, derived from one colour. */
function customThemeVars(primary: Oklch, mode: ColorMode): ThemeVars {
  // Every colourful shadcn theme carries the same zinc secondary; a custom
  // theme takes it too rather than inventing one.
  const shared = registryVars("blue", mode)!
  const color = clampChromaToSrgb(primary)
  const ink = formatOklch(inkFor(color))
  return {
    primary: formatOklch(color),
    "primary-foreground": ink,
    secondary: shared.secondary,
    "secondary-foreground": shared["secondary-foreground"],
    "sidebar-primary": formatOklch(color),
    "sidebar-primary-foreground": ink,
  }
}

/**
 * The steps of lightness from chart-2, the colour a chart of one measure draws:
 * one way to chart-3, 4 and 5, each from the one before it, and the other way to
 * chart-1. They are the averages of shadcn's colourful chart scales.
 */
const CHART_STEPS = { first: 0.115, rest: [0.105, 0.1, 0.08] } as const

/** The contrast that tells two neighbouring shades of a chart apart. */
export const SHADES_APART = 1.3

/**
 * Shades of a chart colour, each a step of lightness from the one before it, and
 * further where the step alone does not tell the two apart: near black it does
 * not. Null when the steps run out of room.
 */
function shadesFrom(color: Oklch, start: Oklch, steps: readonly number[]): Oklch[] | null {
  const shades: Oklch[] = []
  for (const step of steps) {
    const last = shades.at(-1) ?? start
    let shade = last
    for (let l = last.l + step; contrastRatio(last, shade) < SHADES_APART; l += Math.sign(step) / 100) {
      if (l < 0 || l > 1) return null
      shade = asPainted(clampChromaToSrgb({ ...color, l }))
    }
    shades.push(shade)
  }
  return shades
}

/**
 * The five chart colours of a chosen one: chart-2 is that colour as it was
 * written, and the rest are steps from it. Chart-3, 4 and 5 go darker or lighter,
 * whichever keeps the weakest of them further from the card they are drawn on, or
 * the only way that has room. Chart-1 stands on the other side of chart-2, and
 * past chart-5 where there is no room there.
 */
function customChartVars(hex: string, card: Oklch): ThemeVars {
  const color = hexToOklch(hex)
  const [way, rest] = [-1, 1]
    .flatMap((sign) => {
      const shades = shadesFrom(color, color, CHART_STEPS.rest.map((step) => sign * step))
      return shades ? [[sign, shades] as const] : []
    })
    .reduce((one, other) => (weakestOn(card, other[1]) > weakestOn(card, one[1]) ? other : one))
  const away = -way * CHART_STEPS.first
  const [first] = shadesFrom(color, color, [away]) ?? shadesFrom(color, rest[2], [-away])!
  return {
    "chart-1": formatOklch(first),
    "chart-2": hex,
    ...Object.fromEntries(rest.map((shade, index) => [`chart-${index + 3}`, formatOklch(shade)])),
  }
}

/** The contrast of the shade that stands out least from the card. */
function weakestOn(card: Oklch, shades: Oklch[]): number {
  return Math.min(...shades.map((shade) => contrastRatio(card, shade)))
}

/**
 * How well a custom chart colour stands out from the card its charts are drawn
 * on. Under 3:1, which WCAG asks of a chart's marks, the console says so.
 */
export function chartContrast(config: ThemeConfig, mode: ColorMode): number {
  const color = isCustom(config.chart) ? customColor(config.chart, mode) : null
  return color ? contrastRatio(color, hexToOklch(currentColorHex(config, "card", mode))) : 21
}

function chartVars(source: ThemeVars): ThemeVars {
  const vars: ThemeVars = {}
  for (let i = 1; i <= 5; i++) {
    const key = `chart-${i}`
    if (source[key]) vars[key] = source[key]
  }
  return vars
}

/** The merge described at the top of this file, for the page or for one surface. */
function mergedVars(
  config: ThemeConfig,
  mode: ColorMode,
  use: "page" | "surface" = "page"
): ThemeVars {
  const fallback = DEFAULT_THEME_CONFIG

  const baseColor = isCustom(config.base) ? customColor(config.base, mode) : null
  const vars: ThemeVars = baseColor
    ? literalBase(baseColor, mode, use)
    : (registryVars(config.base.preset, mode) ??
      registryVars(fallback.base.preset, mode)!)

  const themeColor = isCustom(config.theme)
    ? customColor(config.theme, mode)
    : null
  // A monochrome theme is the base's own tokens: identical to the base for
  // the combinations the API accepts, and for any other (an old row, a
  // hand-edited one) overlaying another gray set would erase a custom base.
  const monochrome = isBaseName(config.theme.preset)
  const neutral = {
    secondary: vars.secondary,
    "secondary-foreground": vars["secondary-foreground"],
  }
  Object.assign(
    vars,
    themeColor
      ? customThemeVars(themeColor, mode)
      : monochrome
        ? {}
        : (registryVars(config.theme.preset, mode) ?? {}),
    // A theme's gray fill belongs to shadcn's grays: a custom ground keeps its own.
    baseColor ? neutral : {}
  )

  const chartColor = isCustom(config.chart)
    ? customColor(config.chart, mode)
    : null
  // Gray charts on a custom base are Neutral's (an old or hand-edited row:
  // the API refuses a monochrome chart colour on a custom base).
  const keepBaseCharts = baseColor !== null && isBaseName(config.chart.preset)
  Object.assign(
    vars,
    chartColor
      ? customChartVars(
          config.chart[mode]!,
          (config.card && customColor(config.card, mode)) || asPainted(parseOklch(vars.card)!)
        )
      : keepBaseCharts
        ? {}
        : chartVars(
            registryVars(config.chart.preset, mode) ??
              registryVars(fallback.chart.preset, mode)!
          )
  )

  if (config.menuAccent === "bold") {
    vars.accent = vars.primary
    vars["accent-foreground"] = vars["primary-foreground"]
  }

  return vars
}

/**
 * The page's tokens that stand on a card, each kept as a token of the card's
 * own (`--card-muted`…). preset.css declares them as the page's, and hands them
 * to whatever is painted as a card (`.bg-card`) and to what opens over the page
 * (`.bg-popover`), beside `--card-foreground`.
 */
export const CARD_TOKENS = [
  "background",
  "primary",
  "primary-foreground",
  "secondary",
  "secondary-foreground",
  "muted",
  "muted-foreground",
  "tab-foreground",
  "accent",
  "accent-foreground",
  "destructive",
  "border",
  "input",
  "ring",
] as const

/**
 * Error text on a chosen colour: the mode's own red, moved in lightness only as
 * far as 4.5:1 needs, where it is written: on the colour, at 90% in an alert's
 * description, and on the tint of itself that the destructive badge and button
 * stand on (10%, or 20% in dark mode). On a mid-tone no red reads on its own
 * tint; there it is the first that reads on the colour.
 *
 * `onto` is one more ground for the text itself: the cards of a custom page. The
 * tint is held on the page alone, or the red would fade to white for a card.
 */
function errorTextOn(ground: Oklch, red: Oklch, mode: ColorMode, onto = ground): Oklch {
  const tint = mode === "light" ? 0.1 : 0.2
  const step = takesDarkText(ground) ? -0.01 : 0.01
  let onGround: Oklch | null = null
  for (let l = red.l; l >= 0 && l <= 1; l += step) {
    const moved = clampChromaToSrgb({ ...red, l })
    const text = asPainted(moved)
    if (contrastRatio(ground, text) < READABLE || contrastRatio(onto, text) < READABLE) continue
    onGround ??= moved
    if (
      contrastRatio(ground, blendOver(text, 0.9, ground)) >= READABLE &&
      contrastRatio(blendOver(text, tint, ground), text) >= READABLE
    ) {
      return moved
    }
  }
  return onGround ?? inkFor(ground)
}

/** The outline of cards, only when it is chosen: preset.css has each one's line until then. */
function outlineVars(config: ThemeConfig, mode: ColorMode): ThemeVars {
  return config.cardBorder && customColor(config.cardBorder, mode)
    ? { "card-outline": config.cardBorder[mode]! }
    : {}
}

/**
 * The card's colour and what stands on it, worn by what opens over the page too;
 * unchosen, the page's own tokens.
 */
function cardVars(config: ThemeConfig, mode: ColorMode): ThemeVars {
  if (!config.card || !customColor(config.card, mode)) {
    return Object.fromEntries(CARD_TOKENS.map((name) => [`card-${name}`, `var(--${name})`]))
  }
  // The colour is the card exactly, so it is written as it was chosen, never
  // through the three decimals the derived tokens are rounded to.
  const hex = config.card[mode]!
  const around = mergedVars({ ...config, base: config.card }, mode, "surface")
  around["tab-foreground"] = around["muted-foreground"]
  return {
    ...Object.fromEntries(CARD_TOKENS.map((name) => [`card-${name}`, around[name]])),
    card: hex,
    "card-foreground": around.foreground,
    "card-background": hex,
    popover: hex,
    "popover-foreground": around.foreground,
  }
}

/** The side menu's colour and what stands on it, and its selected item. */
function sidebarVars(config: ThemeConfig, mode: ColorMode): ThemeVars {
  const vars: ThemeVars = {}
  const menu = config.sidebar && customColor(config.sidebar, mode)
  if (config.sidebar && menu) {
    const around = literalBase(menu, mode, "surface")
    Object.assign(vars, {
      sidebar: config.sidebar[mode]!,
      "sidebar-foreground": around.foreground,
      "sidebar-accent": around.muted,
      "sidebar-accent-foreground": around.foreground,
      "sidebar-border": around.border,
      "sidebar-ring": around.ring,
    })
  }
  // A token of its own beside the hover's; unchosen, the two are one colour,
  // as they were when they were one token.
  const active = config.sidebarActive && customColor(config.sidebarActive, mode)
  vars["sidebar-active"] =
    config.sidebarActive && active ? config.sidebarActive[mode]! : "var(--sidebar-accent)"
  vars["sidebar-active-foreground"] = active
    ? formatOklch(inkFor(active))
    : "var(--sidebar-accent-foreground)"
  return vars
}

function buildMode(config: ThemeConfig, mode: ColorMode): ThemeVars {
  return {
    ...mergedVars(config, mode),
    ...cardVars(config, mode),
    ...outlineVars(config, mode),
    ...sidebarVars(config, mode),
  }
}

/** Pixels as rem, so a height scales with the root font size as `h-9` does. */
function rem(px: number): string {
  return `${px / 16}rem`
}

function heightVars(config: ThemeConfig, device: Device): ThemeVars {
  const { control, row } = heightsOn(config, device)
  return { "control-height": rem(control), "table-row-height": rem(row) }
}

export function buildThemeVars(config: ThemeConfig): ThemeVarsByMode {
  const light = buildMode(config, "light")
  const dark = buildMode(config, "dark")

  const radius = RADIUS_OPTIONS.find((option) => option.name === config.radius)
  if (radius?.value) light.radius = radius.value
  // shadcn declares --radius once, on :root; dark inherits it.
  delete dark.radius

  // Heights are not colours: one value for both modes, declared beside
  // --radius. Every control and table cell reads them (preset.css, @theme).
  Object.assign(light, heightVars(config, "computer"))

  // The header's icon buttons (and the avatar, as large as a button).
  const header = HEADER_ICON_SIZE_PX[config.headerIconSize] ?? HEADER_ICON_SIZE_PX.default
  light["header-icon"] = rem(header.icon)
  light["header-button"] = rem(header.button)

  const vars: ThemeVarsByMode = { light, dark }
  for (const device of ["tablet", "phone"] as const) {
    if (hasOwnHeights(config, device)) vars[device] = heightVars(config, device)
  }
  return vars
}

const SAFE_KEY = /^[a-z0-9-]+$/
const SAFE_VALUE = /^[a-z0-9.%()/ #-]+$/i

function declarations(vars: ThemeVars): string {
  return Object.entries(vars)
    .filter(([key, value]) => SAFE_KEY.test(key) && SAFE_VALUE.test(value))
    .map(([key, value]) => `--${key}:${value};`)
    .join("")
}

/**
 * A stylesheet overriding preset.css. `html:root` / `html.dark` outrank the
 * preset's `:root` / `.dark` by specificity, so the result does not depend on
 * where the bundler happens to insert its own stylesheet. `html .light` and
 * `html .dark` carry the same values to an element that shows one mode inside
 * a page in the other (preset.css scopes its tokens the same way). Every value comes
 * from the registry, from formatOklch, or is a colour that passed isHexColor;
 * the allow-list filter is a second line, so nothing that reaches this function
 * can close the rule early.
 *
 * A narrower device's heights follow in a media rule of the same weight, so
 * they win by standing later: `:where` adds none. The rules leave out a
 * document marked `data-computer-heights`: the account bar is a frame in other
 * sites' pages, and a media query inside a frame measures the frame.
 *
 * With a `scope`, `device` picks whose heights are drawn, whatever the window.
 */
export function themeCss(
  vars: ThemeVarsByMode,
  scope?: string,
  device: Device = "computer"
): string {
  if (scope === undefined) {
    const narrower = (name: NarrowDevice, query: string) => {
      const heights = vars[name]
      if (!heights) return ""
      const html = "html:where(:not([data-computer-heights]))"
      return `@media ${query}{${html}:root,${html} .light{${declarations(heights)}}}`
    }
    return (
      `html:root,html .light{${declarations(vars.light)}}html.dark,html .dark{${declarations(vars.dark)}}` +
      narrower("tablet", `(${TABLET_FROM_PX}px <= width < ${COMPUTER_FROM_PX}px)`) +
      narrower("phone", `(width < ${TABLET_FROM_PX}px)`)
    )
  }
  // Inside `[data-appearance-scope]` only: each `.light` / `.dark` element
  // there draws that mode whatever the page shows, so the console previews an
  // application's appearance without recolouring itself. An attribute and a
  // class outrank `html .light` / `html .dark` (the platform's sheet). Each
  // element is self-contained: dark is light overlaid by dark, exactly what
  // `html.dark` inheriting from `html:root` gives a whole page, so the radius
  // and heights reach the dark one too. An outline left automatic is said, or the
  // element would inherit the one the page around it has chosen.
  if (!SAFE_KEY.test(scope)) throw new Error(`Not a stylesheet scope: ${scope}`)
  const root = `[data-appearance-scope="${scope}"]`
  const light = {
    "card-outline": "initial",
    ...vars.light,
    ...(device === "computer" ? undefined : vars[device]),
  }
  return `${root} .light{${declarations(light)}}${root} .dark{${declarations({ ...light, ...vars.dark })}}`
}

/** shadcn's display name of a registry entry ("Neutral", "Amber"…). */
export function registryTitle(name: string): string {
  return THEMES.find((entry) => entry.name === name)?.title ?? name
}

/** The colour a picker shows next to a registry entry's name. */
export function swatchColor(
  name: string,
  role: "base" | "theme" | "chart",
  mode: ColorMode
): string | undefined {
  const vars = registryVars(name, mode)
  if (!vars) return undefined
  if (role === "base") return vars["muted-foreground"]
  if (role === "chart") return vars[SHOWN_BY.chart]
  return vars.primary
}

/**
 * The token each colour choice shows itself by. A custom base IS the page
 * background, so that is what it starts from; a chart of one measure is drawn in
 * chart-2.
 */
const SHOWN_BY = {
  base: "background",
  theme: "primary",
  chart: "chart-2",
  card: "card",
  cardBorder: "card-outline",
  sidebar: "sidebar",
  sidebarActive: "sidebar-active",
} as const

/** The share of its text a card's line is while nobody chose the border (preset.css). */
export const OUTLINE_SHARE = { light: 0.05, dark: 0.1 } as const

/**
 * The colour a custom picker starts from when the administrator switches a
 * choice to "custom": what that choice shows right now, so switching changes
 * nothing until a colour is actually picked. The cards' border is the exception:
 * unchosen, it is two lines, the cards' faint ring and the `--border` of tables,
 * alerts, side sheets and the save bar. One colour cannot be both, and this is the
 * cards', so the others become fainter with the switch.
 */
export function currentColorHex(
  config: ThemeConfig,
  role: keyof typeof SHOWN_BY,
  mode: ColorMode
): string {
  const vars = buildMode(config, mode)
  let value = vars[SHOWN_BY[role]] ?? ""
  // An unchosen border is a veil of the card's text over the page, which a
  // picker cannot hold: the colour it is seen as.
  if (role === "cardBorder" && !value) {
    const text = asPainted(parseOklch(vars["card-foreground"])!)
    return oklchToHex(blendOver(text, OUTLINE_SHARE[mode], parseOklch(vars.background)!))
  }
  // An unchosen selected item is the hover's token, by name.
  if (value === "var(--sidebar-accent)") value = vars["sidebar-accent"]
  if (isHexColor(value)) return value
  const parsed = parseOklch(value)
  return parsed ? oklchToHex(parsed) : "#737373"
}

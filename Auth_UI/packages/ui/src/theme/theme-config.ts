/*
 * The platform appearance as the API stores it: registry names, or "custom"
 * with a #rrggbb colour per mode. No colour data lives here, so anything that
 * only passes a configuration around (BrandingProvider) can import this
 * without pulling in the registry.
 */

export const CUSTOM_PRESET = "custom"

/**
 * The version of what build-theme.ts computes. Browsers cache the computed
 * stylesheet under the configuration it came from; a configuration that is
 * unchanged but computed differently by a newer bundle would otherwise keep
 * its old colours forever. Bump it whenever the output for an unchanged
 * configuration changes — `build-theme.test.ts` fails until you do.
 */
export const THEME_ENGINE_VERSION = 9

/** Base colours, in the order shadcn's picker lists them. */
export const BASE_COLOR_NAMES = [
  "neutral",
  "stone",
  "zinc",
  "mauve",
  "olive",
  "mist",
  "taupe",
] as const

export const RADIUS_OPTIONS = [
  { name: "default", value: "" },
  { name: "none", value: "0" },
  { name: "small", value: "0.45rem" },
  { name: "medium", value: "0.625rem" },
  { name: "large", value: "0.875rem" },
] as const

export type RadiusName = (typeof RADIUS_OPTIONS)[number]["name"]

export const MENU_ACCENT_OPTIONS = ["subtle", "bold"] as const
export type MenuAccent = (typeof MENU_ACCENT_OPTIONS)[number]

/** The steps of the control height and the table row height, smallest first. */
export const SIZE_STEPS = ["compact", "default", "comfortable"] as const
export type SizeStep = (typeof SIZE_STEPS)[number]

/** A height scale: pixels per step, and the bounds of a custom height. */
export type SizeScale = {
  steps: Readonly<Record<SizeStep, number>>
  min: number
  max: number
}

/**
 * Every control: buttons, inputs, selects, input groups, toggles, tabs.
 * "default" is the preset's own `h-9`.
 */
export const CONTROL_HEIGHT: SizeScale = {
  steps: { compact: 32, default: 36, comfortable: 40 },
  min: 28,
  max: 56,
}

/**
 * A table row holding one line of text. "default" is the preset's own `p-3`
 * around a 20px line; a row holding a taller thing (an avatar, a button)
 * grows by the difference, as it always has. The smallest step is no lower
 * than the tallest control step, so any two steps go together; a custom row
 * is never lower than the controls (the API refuses it).
 */
export const TABLE_ROW_HEIGHT: SizeScale = {
  steps: { compact: 40, default: 44, comfortable: 48 },
  min: 32,
  max: 72,
}

/**
 * The devices a height can be set for (owner, 2026-12-31). A device is a
 * window's width and nothing else: a phone under 768px, where the side menu
 * becomes a drawer (`use-mobile.ts`); a computer from 1024px, where the
 * sign-in panel starts (Tailwind's `lg`); a tablet between the two.
 */
export const DEVICES = ["computer", "tablet", "phone"] as const
export type Device = (typeof DEVICES)[number]
export type NarrowDevice = Exclude<Device, "computer">

/** The first width, in pixels, that is a tablet's and no longer a phone's. */
export const TABLET_FROM_PX = 768
/** The first width, in pixels, that is a computer's and no longer a tablet's. */
export const COMPUTER_FROM_PX = 1024

/** Where a configuration keeps each device's two heights. */
export const HEIGHT_SLOTS = {
  computer: { control: "controlSize", row: "tableRowHeight" },
  tablet: { control: "controlSizeTablet", row: "tableRowHeightTablet" },
  phone: { control: "controlSizePhone", row: "tableRowHeightPhone" },
} as const

/**
 * The size of the icon buttons and the avatar in the header of the console and
 * the accounts app (owner, 2026-11-02), smallest first. The header stays 56px
 * tall at both. No larger size: the owner turned it down.
 */
export const HEADER_ICON_SIZES = ["small", "default"] as const
export type HeaderIconSize = (typeof HEADER_ICON_SIZES)[number]

/**
 * Pixels per header size. The avatar is as large as a button (owner,
 * 2026-11-02: a smaller one read as smaller than the buttons beside it).
 * "small" is the header's buttons before the setting existed (`size-control`
 * with `size-4` icons); "default" is Google's 40px button (measured on
 * google.com) with a 20px icon (owner, 2026-11-02): from one size to the next
 * the icon grows as much as its button does, 4px, where Google's 24px icon
 * grew twice as much and read as out of proportion. `theme-config.test.ts`
 * holds the two steps equal.
 */
export const HEADER_ICON_SIZE_PX: Readonly<
  Record<HeaderIconSize, { icon: number; button: number }>
> = {
  small: { icon: 16, button: 36 },
  default: { icon: 20, button: 40 },
}

/** One of the two size choices: a step, or custom with a height in pixels. */
export type SizeChoice = {
  preset: SizeStep | typeof CUSTOM_PRESET
  /** Whole pixels; present exactly when `preset` is "custom". */
  px?: number | null
}

/** One of the three colour choices: a registry name, or custom per mode. */
export type ColorChoice = {
  preset: string
  /** `#rrggbb`; present exactly when `preset` is "custom". */
  light?: string | null
  dark?: string | null
}

export type ThemeConfig = {
  base: ColorChoice
  theme: ColorChoice
  chart: ColorChoice
  radius: RadiusName
  menuAccent: MenuAccent
  controlSize: SizeChoice
  tableRowHeight: SizeChoice
  /** The platform's only: an application's appearance always holds the default. */
  headerIconSize: HeaderIconSize
  /** Everything painted as a card, and what opens over the page; null follows the base colour. */
  card: ColorChoice | null
  /** The outline of the same, and of the tables' frame; null keeps the faint line of each. */
  cardBorder: ColorChoice | null
  /** The side menu of both sites; null follows the base colour. The platform's only. */
  sidebar: ColorChoice | null
  /** The side menu's selected item; null is the menu's hover colour. The platform's only. */
  sidebarActive: ColorChoice | null
  /** The heights of the narrower devices; null follows the computer's. */
  controlSizeTablet: SizeChoice | null
  controlSizePhone: SizeChoice | null
  tableRowHeightTablet: SizeChoice | null
  tableRowHeightPhone: SizeChoice | null
}

/**
 * What `packages/ui/src/preset.css` renders: Neutral base and theme, Cyan
 * charts, controls at `h-9`, table rows at 44px, Google's header icons. A test
 * holds the two equal,
 * so an install that never opens the appearance settings looks exactly as it
 * did before they existed.
 */
export const DEFAULT_THEME_CONFIG: ThemeConfig = {
  base: { preset: "neutral" },
  theme: { preset: "neutral" },
  chart: { preset: "cyan" },
  radius: "default",
  menuAccent: "subtle",
  controlSize: { preset: "default" },
  tableRowHeight: { preset: "default" },
  headerIconSize: "default",
  card: null,
  cardBorder: null,
  sidebar: null,
  sidebarActive: null,
  controlSizeTablet: null,
  controlSizePhone: null,
  tableRowHeightTablet: null,
  tableRowHeightPhone: null,
}

/**
 * Whether a custom height can be drawn on a scale: whole pixels within its
 * bounds. Anything else (a field being typed, an API newer than this bundle)
 * draws as the default step instead.
 */
export function isValidCustomPx(px: unknown, scale: SizeScale): px is number {
  return typeof px === "number" && Number.isInteger(px) && px >= scale.min && px <= scale.max
}

/** The height in pixels a size choice draws at. */
export function sizePx(choice: SizeChoice, scale: SizeScale): number {
  if (choice.preset === CUSTOM_PRESET) {
    return isValidCustomPx(choice.px, scale) ? choice.px : scale.steps.default
  }
  return scale.steps[choice.preset] ?? scale.steps.default
}

/** Whether a configuration says anything of its own about a device's heights. */
export function hasOwnHeights(config: ThemeConfig, device: NarrowDevice): boolean {
  const slots = HEIGHT_SLOTS[device]
  return config[slots.control] !== null || config[slots.row] !== null
}

/**
 * The two heights in force on a device, in pixels. A narrower device follows
 * the computer where it says nothing (a phone never follows the tablet), and a
 * row that follows is raised to that device's controls: a row is never lower
 * than a control, and a taller control on a phone needs no row chosen beside it.
 */
export function heightsOn(config: ThemeConfig, device: Device): { control: number; row: number } {
  const slots = HEIGHT_SLOTS[device]
  const control = sizePx(config[slots.control] ?? config.controlSize, CONTROL_HEIGHT)
  const computerRow = sizePx(config.tableRowHeight, TABLE_ROW_HEIGHT)
  const ownRow = config[slots.row]
  return {
    control,
    row: ownRow ? sizePx(ownRow, TABLE_ROW_HEIGHT) : Math.max(computerRow, control),
  }
}

/** A colour choice as the generated API types describe it: every member optional. */
type ColorChoiceDto = { preset?: string; light?: string | null; dark?: string | null }

/** A size choice as the generated API types describe it (int32 may arrive as a string). */
type SizeChoiceDto = { preset?: string; px?: number | string | null }

type ThemeDto = {
  base?: ColorChoiceDto | null
  theme?: ColorChoiceDto | null
  chart?: ColorChoiceDto | null
  radius?: string | null
  menuAccent?: string | null
  controlSize?: SizeChoiceDto | null
  tableRowHeight?: SizeChoiceDto | null
  headerIconSize?: string | null
  card?: ColorChoiceDto | null
  cardBorder?: ColorChoiceDto | null
  sidebar?: ColorChoiceDto | null
  sidebarActive?: ColorChoiceDto | null
  controlSizeTablet?: SizeChoiceDto | null
  controlSizePhone?: SizeChoiceDto | null
  tableRowHeightTablet?: SizeChoiceDto | null
  tableRowHeightPhone?: SizeChoiceDto | null
}

function choice(value: ColorChoiceDto | null | undefined, fallback: ColorChoice): ColorChoice {
  if (!value?.preset) return fallback
  return { preset: value.preset, light: value.light ?? null, dark: value.dark ?? null }
}

/** A colour that may be left unmade: custom with both modes, or nothing. */
function surface(value: ColorChoiceDto | null | undefined): ColorChoice | null {
  return value?.preset === CUSTOM_PRESET && value.light && value.dark
    ? { preset: CUSTOM_PRESET, light: value.light, dark: value.dark }
    : null
}

/** A size this bundle knows; null when absent (an API older than it) or unknown. */
function knownSize(value: SizeChoiceDto | null | undefined, scale: SizeScale): SizeChoice | null {
  const step = SIZE_STEPS.find((name) => name === value?.preset)
  if (step) return { preset: step }
  if (value?.preset === CUSTOM_PRESET) {
    const px = typeof value.px === "string" ? Number(value.px) : value.px
    if (isValidCustomPx(px, scale)) return { preset: CUSTOM_PRESET, px }
  }
  return null
}

function size(value: SizeChoiceDto | null | undefined, scale: SizeScale): SizeChoice {
  return knownSize(value, scale) ?? { preset: "default" }
}

/**
 * The API's appearance as a ThemeConfig. Values outside the vocabulary (an
 * API newer than this bundle) fall back to the default for that setting
 * rather than failing the whole appearance.
 */
export function toThemeConfig(dto: ThemeDto | null | undefined): ThemeConfig {
  if (!dto) return DEFAULT_THEME_CONFIG
  const radius = RADIUS_OPTIONS.find((option) => option.name === dto.radius)
  const menuAccent = MENU_ACCENT_OPTIONS.find((option) => option === dto.menuAccent)
  const headerIconSize = HEADER_ICON_SIZES.find((option) => option === dto.headerIconSize)
  return {
    base: choice(dto.base, DEFAULT_THEME_CONFIG.base),
    theme: choice(dto.theme, DEFAULT_THEME_CONFIG.theme),
    chart: choice(dto.chart, DEFAULT_THEME_CONFIG.chart),
    radius: radius?.name ?? DEFAULT_THEME_CONFIG.radius,
    menuAccent: menuAccent ?? DEFAULT_THEME_CONFIG.menuAccent,
    controlSize: size(dto.controlSize, CONTROL_HEIGHT),
    tableRowHeight: size(dto.tableRowHeight, TABLE_ROW_HEIGHT),
    headerIconSize: headerIconSize ?? DEFAULT_THEME_CONFIG.headerIconSize,
    card: surface(dto.card),
    cardBorder: surface(dto.cardBorder),
    sidebar: surface(dto.sidebar),
    sidebarActive: surface(dto.sidebarActive),
    controlSizeTablet: knownSize(dto.controlSizeTablet, CONTROL_HEIGHT),
    controlSizePhone: knownSize(dto.controlSizePhone, CONTROL_HEIGHT),
    tableRowHeightTablet: knownSize(dto.tableRowHeightTablet, TABLE_ROW_HEIGHT),
    tableRowHeightPhone: knownSize(dto.tableRowHeightPhone, TABLE_ROW_HEIGHT),
  }
}

/**
 * The choices of an application's appearance that are its own or the platform's, and what each
 * holds: the heights go all six together, since a row is judged against the controls beside it.
 * The side menu's colours and the header's icon size are the platform's alone, so they are not
 * here. The names are the API's (`ThemeOwnChoices.cs`, held equal by a test).
 */
const OWN_CHOICES = {
  base: ["base"],
  theme: ["theme"],
  chart: ["chart"],
  card: ["card"],
  cardBorder: ["cardBorder"],
  radius: ["radius"],
  menuAccent: ["menuAccent"],
  heights: DEVICES.flatMap((device) => Object.values(HEIGHT_SLOTS[device])),
} satisfies Record<string, (keyof ThemeConfig)[]>

export type OwnChoice = keyof typeof OWN_CHOICES
export const OWN_CHOICE_NAMES = Object.keys(OWN_CHOICES) as OwnChoice[]

/**
 * An application's saved appearance: a whole one, and which of its choices are its own. For the
 * others `theme` holds the platform's values of the last save.
 */
export type ApplicationAppearance = { theme: ThemeConfig; own: OwnChoice[] }

/**
 * An application's appearance as the API sends it, or null when it sends none. One without a
 * list was saved before the list existed: every choice is its own. An empty list names none.
 */
export function toApplicationAppearance(
  theme: ThemeDto | null | undefined,
  own: readonly string[] | null | undefined
): ApplicationAppearance | null {
  if (!theme) return null
  return {
    theme: toThemeConfig(theme),
    own: own ? OWN_CHOICE_NAMES.filter((name) => own.includes(name)) : OWN_CHOICE_NAMES,
  }
}

/**
 * What an application's pages show: its own choices, and the platform's in place of every other.
 * The one place the two are put together. A card left to a platform that has no card colour
 * follows the base in the result, which may be the application's own.
 */
export function mergeAppearance(application: ApplicationAppearance, platform: ThemeConfig): ThemeConfig {
  const followed = OWN_CHOICE_NAMES.filter((name) => !application.own.includes(name))
  const slots = followed.flatMap((name): (keyof ThemeConfig)[] => OWN_CHOICES[name])
  return { ...application.theme, ...Object.fromEntries(slots.map((slot) => [slot, platform[slot]])) }
}

/**
 * The request body for saving a configuration: colours travel only with a
 * custom colour choice, pixels only with a custom size.
 */
export function toThemeRequest(config: ThemeConfig) {
  const body = (value: ColorChoice) =>
    value.preset === CUSTOM_PRESET
      ? { preset: value.preset, light: value.light ?? null, dark: value.dark ?? null }
      : { preset: value.preset, light: null, dark: null }
  const sizeBody = (value: SizeChoice) => ({
    preset: value.preset,
    px: value.preset === CUSTOM_PRESET ? (value.px ?? null) : null,
  })
  return {
    base: body(config.base),
    theme: body(config.theme),
    chart: body(config.chart),
    radius: config.radius,
    menuAccent: config.menuAccent,
    controlSize: sizeBody(config.controlSize),
    tableRowHeight: sizeBody(config.tableRowHeight),
    headerIconSize: config.headerIconSize,
    card: config.card && body(config.card),
    cardBorder: config.cardBorder && body(config.cardBorder),
    sidebar: config.sidebar && body(config.sidebar),
    sidebarActive: config.sidebarActive && body(config.sidebarActive),
    controlSizeTablet: config.controlSizeTablet && sizeBody(config.controlSizeTablet),
    controlSizePhone: config.controlSizePhone && sizeBody(config.controlSizePhone),
    tableRowHeightTablet: config.tableRowHeightTablet && sizeBody(config.tableRowHeightTablet),
    tableRowHeightPhone: config.tableRowHeightPhone && sizeBody(config.tableRowHeightPhone),
  }
}

/** Stable identity of a configuration, for effect dependencies and dirty checks. */
export function themeConfigKey(config: ThemeConfig): string {
  return JSON.stringify(toThemeRequest(config))
}

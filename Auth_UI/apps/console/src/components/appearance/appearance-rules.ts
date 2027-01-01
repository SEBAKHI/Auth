import { currentColorHex } from "@authsystem/ui/theme/build-theme"
import {
  BASE_COLOR_NAMES,
  CONTROL_HEIGHT,
  CUSTOM_PRESET,
  DEVICES,
  HEIGHT_SLOTS,
  TABLE_ROW_HEIGHT,
  heightsOn,
  isValidCustomPx,
  type ColorChoice,
  type Device,
  type SizeScale,
  type ThemeConfig,
} from "@authsystem/ui/theme/theme-config"

/** The two heights of an appearance, each set for every device. */
export type HeightKind = "control" | "row"

export const SCALES: Record<HeightKind, SizeScale> = {
  control: CONTROL_HEIGHT,
  row: TABLE_ROW_HEIGHT,
}

/**
 * What keeps a device's height from being saved, the same rules the API
 * applies: a custom height in whole pixels within its bounds, and rows no lower
 * than the controls of that device. A height left as the computer's is never
 * the reason: `heightsOn` raises the row that follows.
 */
export function heightProblem(
  config: ThemeConfig,
  device: Device,
  kind: HeightKind
): "range" | "belowControls" | null {
  const value = config[HEIGHT_SLOTS[device][kind]]
  if (value?.preset === CUSTOM_PRESET && !isValidCustomPx(value.px, SCALES[kind])) return "range"
  if (kind === "control" || heightProblem(config, device, "control") !== null) return null
  const { control, row } = heightsOn(config, device)
  return row < control ? "belowControls" : null
}

/** The devices whose heights keep the appearance from being saved. */
export function devicesToCorrect(config: ThemeConfig): Device[] {
  return DEVICES.filter(
    (device) =>
      heightProblem(config, device, "control") !== null ||
      heightProblem(config, device, "row") !== null
  )
}

export const isBaseName = (name: string) =>
  (BASE_COLOR_NAMES as readonly string[]).includes(name)

/**
 * The appearance after the base colour changed. A monochrome theme or chart
 * colour belongs to its base: on another base it becomes that base's own, and
 * on a custom base (which has no registry entry) it becomes custom, seeded
 * with what was on screen — shadcn's picker does the same.
 *
 * Given the base it already has, it makes an application's appearance one the
 * API accepts: of two choices that go together, one can be the platform's and
 * change on its own.
 */
export function withBase(config: ThemeConfig, base: ColorChoice): ThemeConfig {
  const next = { ...config, base }
  const follow = (role: "theme" | "chart"): ColorChoice => {
    const current = config[role]
    if (!isBaseName(current.preset)) return current
    if (base.preset !== CUSTOM_PRESET) return { preset: base.preset }
    return {
      preset: CUSTOM_PRESET,
      light: currentColorHex(config, role, "light"),
      dark: currentColorHex(config, role, "dark"),
    }
  }
  return { ...next, theme: follow("theme"), chart: follow("chart") }
}

/** Whether an appearance can be saved: its heights follow the API's rules. */
export function isAppearanceSavable(config: ThemeConfig): boolean {
  return devicesToCorrect(config).length === 0
}

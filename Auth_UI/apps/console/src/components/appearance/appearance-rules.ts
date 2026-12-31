import {
  CONTROL_HEIGHT,
  CUSTOM_PRESET,
  DEVICES,
  HEIGHT_SLOTS,
  TABLE_ROW_HEIGHT,
  heightsOn,
  isValidCustomPx,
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

/** Whether an appearance can be saved: its heights follow the API's rules. */
export function isAppearanceSavable(config: ThemeConfig): boolean {
  return devicesToCorrect(config).length === 0
}

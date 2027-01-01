import { MoreHorizontalIcon } from "lucide-react"
import * as React from "react"
import { useTranslation } from "react-i18next"

import { Alert, AlertDescription, AlertTitle } from "@authsystem/ui/alert"
import { Badge } from "@authsystem/ui/badge"
import { Button } from "@authsystem/ui/button"
import { EntityAvatar } from "@authsystem/ui/common/entity-avatar"
import {
  Field,
  FieldContent,
  FieldDescription,
  FieldError,
  FieldGroup,
  FieldLabel,
  FieldSeparator,
  FieldTitle,
} from "@authsystem/ui/field"
import { useAdoptedStyleSheet } from "@authsystem/ui/hooks/use-adopted-style-sheet"
import {
  InputGroup,
  InputGroupAddon,
  InputGroupInput,
  InputGroupText,
} from "@authsystem/ui/input-group"
import {
  Select,
  SelectContent,
  SelectGroup,
  SelectItem,
  SelectSeparator,
  SelectTrigger,
  SelectValue,
} from "@authsystem/ui/select"
import { Table, TableBody, TableCell, TableRow } from "@authsystem/ui/table"
import { useTheme } from "@authsystem/ui/theme-provider"
import {
  ACCENT_COLOR_NAMES,
  BASE_COLOR_NAMES,
  CUSTOM_PRESET,
  HEADER_ICON_SIZES,
  HEADER_ICON_SIZE_PX,
  MENU_ACCENT_OPTIONS,
  RADIUS_OPTIONS,
  SIZE_STEPS,
  baseReadability,
  buildThemeVars,
  chartContrast,
  currentColorHex,
  registryTitle,
  surfaceReadability,
  swatchColor,
  themeCss,
  type ColorChoice,
  type ColorMode,
  type HeaderIconSize,
  type MenuAccent,
  type RadiusName,
  type SizeChoice,
  type ThemeConfig,
} from "@authsystem/ui/theme/build-theme"
import {
  COMPUTER_FROM_PX,
  DEVICES,
  HEIGHT_SLOTS,
  TABLET_FROM_PX,
  heightsOn,
  themeConfigKey,
  toThemeConfig,
  type Device,
  type OwnChoice,
} from "@authsystem/ui/theme/theme-config"
import { isHexColor } from "@authsystem/ui/theme/oklch"
import { ToggleGroup, ToggleGroupItem } from "@authsystem/ui/toggle-group"
import { cn } from "@authsystem/ui/utils"

import {
  SCALES,
  devicesToCorrect,
  heightProblem,
  isBaseName,
  withBase,
  type HeightKind,
} from "./appearance-rules"

/*
 * The appearance editor: the choices of shadcn/ui's theme builder, the colours
 * of cards, of their border and of the side menu, and the two heights of each
 * device, with a preview of both modes. One editor for every appearance the
 * console edits, the platform's (Platform settings › Appearance) and an
 * application's (an application › Appearance); the cards around it own what
 * differs: where it is saved, and what the preview paints with.
 */

/** The colours shadcn's registry has names for. */
type RegistryRole = "base" | "theme" | "chart"
/** The colours that follow another until one is chosen for them. */
type SurfaceRole = "card" | "cardBorder" | "sidebar" | "sidebarActive"
type Role = RegistryRole | SurfaceRole

/** The option of a colour that is left to follow another. */
const FOLLOW = "follow"
/** The option of a device's height that is left as the computer's. */
const AS_COMPUTER = "computer"
/** The option of an application's choice that is left to the platform. */
const AS_PLATFORM = "platform"

/** What an application's appearance takes from: the platform's, in each choice not its own. */
type Inheritance = {
  platform: ThemeConfig
  own: readonly OwnChoice[]
  onFollow: (choice: OwnChoice) => void
}

/** A colour dot next to a picker entry. The colour is data, not styling. */
function Swatch({ color }: { color: string | undefined }) {
  return (
    <span
      aria-hidden
      className="size-3 shrink-0 rounded-full border"
      style={{ backgroundColor: color }}
    />
  )
}

/**
 * One mode's custom colour as a compact chip: the browser's colour picker as
 * the swatch, the code right beside it (for pasting a brand colour exactly),
 * and the mode it belongs to. Two of these sit side by side, so a code is
 * never read far from its colour.
 */
function ColorChip({
  id,
  mode,
  value,
  onChange,
}: {
  id: string
  mode: ColorMode
  value: string
  onChange: (hex: string) => void
}) {
  const { t } = useTranslation()
  const label = t(mode === "light" ? "platformSettings.logoLight" : "platformSettings.logoDark")
  const [text, setText] = React.useState(value)
  // The text follows the picker, but never overwrites a code being typed.
  const [lastValue, setLastValue] = React.useState(value)
  if (value !== lastValue) {
    setLastValue(value)
    setText(value)
  }
  const invalid = !isHexColor(text)

  return (
    <InputGroup className="w-auto">
      <InputGroupAddon>
        <input
          type="color"
          aria-label={label}
          value={value}
          onChange={(event) => onChange(event.target.value.toLowerCase())}
          className="size-5 cursor-pointer rounded-full border-0 bg-transparent p-0"
        />
      </InputGroupAddon>
      <InputGroupInput
        id={id}
        aria-label={label}
        // A colour code reads left to right in every language, like the URL
        // fields of the application form.
        dir="ltr"
        value={text}
        maxLength={7}
        spellCheck={false}
        aria-invalid={invalid}
        className="w-[10ch] tabular-nums"
        onChange={(event) => {
          const next = event.target.value.trim()
          setText(next)
          if (isHexColor(next)) onChange(next.toLowerCase())
        }}
      />
      <InputGroupAddon align="inline-end">
        <InputGroupText>{label}</InputGroupText>
      </InputGroupAddon>
    </InputGroup>
  )
}

type ColorChoiceFieldProps = {
  config: ThemeConfig
  onChange: (next: ColorChoice) => void
  /** The option that leaves the colour to the platform; an application's alone. */
  platform?: { appearance: ThemeConfig; chosen: boolean; onChoose: () => void }
} & (
  | { role: RegistryRole; options: readonly string[]; onFollow?: undefined }
  // No registry name for these: they follow another colour, or are custom.
  | { role: SurfaceRole; options?: undefined; onFollow: () => void }
)

function ColorChoiceField({ role, options = [], config, onChange, platform, onFollow }: ColorChoiceFieldProps) {
  const { t } = useTranslation()
  const { resolvedTheme } = useTheme()
  const id = `appearance-${role}`
  const value = config[role]
  const bases = options.filter(isBaseName)
  const accents = options.filter((name) => !isBaseName(name))

  const choose = (preset: string) => {
    if (preset === AS_PLATFORM) {
      platform?.onChoose()
      return
    }
    if (preset === FOLLOW) {
      onFollow?.()
      return
    }
    if (preset !== CUSTOM_PRESET) {
      onChange({ preset })
      return
    }
    // Start from what is on screen, so switching to custom leaves the colour
    // itself where it was until one is picked. What stands on a card or a menu
    // is worked out anew: in dark mode a card's fields become a little lighter.
    // The border starts from the cards' own line, fainter than the tables' one.
    // A custom colour the platform chose is taken as it is written: on screen it is rounded.
    onChange(
      value?.preset === CUSTOM_PRESET
        ? value
        : { preset, light: currentColorHex(config, role, "light"), dark: currentColorHex(config, role, "dark") }
    )
  }

  const item = (name: string) => (
    <SelectItem key={name} value={name}>
      <Swatch color={swatchColor(name, role as RegistryRole, resolvedTheme)} />
      {registryTitle(name)}
    </SelectItem>
  )

  const custom = value?.preset === CUSTOM_PRESET && !platform?.chosen ? value : null
  const setMode = (mode: ColorMode, hex: string) =>
    onChange({ ...custom, preset: CUSTOM_PRESET, [mode]: hex })

  // A settings row, as System settings draws its rows: what it is on the
  // start side, the control on the end side, stacked when the column is narrow.
  return (
    <Field orientation="responsive">
      {/* Two colour pickers side by side would leave the hint a word a line: they wrap instead. */}
      <FieldContent className="@md/field-group:min-w-48">
        <FieldLabel htmlFor={id}>{t(`platformSettings.appearance.${role}`)}</FieldLabel>
        <FieldDescription>
          {custom
            ? t(`platformSettings.appearance.customHints.${role}`)
            : t(`platformSettings.appearance.${role}Hint`)}
        </FieldDescription>
      </FieldContent>
      <div className="flex flex-col gap-2 @md/field-group:items-end">
        <Select value={platform?.chosen ? AS_PLATFORM : (value?.preset ?? FOLLOW)} onValueChange={choose}>
          <SelectTrigger id={id} className="w-full @md/field-group:w-56">
            <SelectValue />
          </SelectTrigger>
          <SelectContent>
            {platform ? (
              <SelectGroup>
                <SelectItem value={AS_PLATFORM}>
                  <Swatch
                    color={currentColorHex({ ...config, [role]: platform.appearance[role] }, role, resolvedTheme)}
                  />
                  {t("applications.appearance.asPlatform")}
                </SelectItem>
              </SelectGroup>
            ) : null}
            {platform && options.length > 0 ? <SelectSeparator /> : null}
            {onFollow ? (
              <SelectGroup>
                <SelectItem value={FOLLOW}>
                  <Swatch color={currentColorHex({ ...config, [role]: null }, role, resolvedTheme)} />
                  {t(
                    role === "sidebarActive"
                      ? "platformSettings.appearance.followsSideMenu"
                      : "platformSettings.appearance.followsBase"
                  )}
                </SelectItem>
              </SelectGroup>
            ) : null}
            {bases.length > 0 ? <SelectGroup>{bases.map(item)}</SelectGroup> : null}
            {bases.length > 0 ? <SelectSeparator /> : null}
            {accents.length > 0 ? <SelectGroup>{accents.map(item)}</SelectGroup> : null}
            <SelectSeparator />
            <SelectGroup>
              <SelectItem value={CUSTOM_PRESET}>
                {t("platformSettings.appearance.custom")}
              </SelectItem>
            </SelectGroup>
          </SelectContent>
        </Select>
        {custom ? (
          <div className="flex flex-wrap gap-2 @md/field-group:justify-end">
            <ColorChip
              id={`${id}-light`}
              mode="light"
              value={custom.light ?? "#000000"}
              onChange={(hex) => setMode("light", hex)}
            />
            <ColorChip
              id={`${id}-dark`}
              mode="dark"
              value={custom.dark ?? "#000000"}
              onChange={(hex) => setMode("dark", hex)}
            />
          </div>
        ) : null}
        {custom ? <ReadabilityWarnings role={role} config={config} value={custom} /> : null}
      </div>
    </Field>
  )
}

/**
 * One of the two heights on one device: three steps and "custom", which opens a
 * number field; a tablet and a phone may also leave it as the computer's. The
 * whole console previews the draft, so the controls on this very card change
 * height as the administrator picks one for the device they are on.
 */
function SizeChoiceField({
  kind,
  device,
  config,
  onChange,
}: {
  kind: HeightKind
  device: Device
  config: ThemeConfig
  onChange: (next: SizeChoice | null) => void
}) {
  const { t } = useTranslation()
  const slot = HEIGHT_SLOTS[device][kind]
  // The names and hints are of the height, whatever the device.
  const name = HEIGHT_SLOTS.computer[kind]
  const id = `appearance-${slot}`
  const scale = SCALES[kind]
  const value = config[slot]
  const px = value?.px
  const custom = value?.preset === CUSTOM_PRESET
  const problem = heightProblem(config, device, kind)
  const inForce = heightsOn(config, device)

  // The text follows the draft, but never overwrites a number being typed
  // ("3" on the way to "34" is not yet a height).
  const [text, setText] = React.useState(px == null ? "" : String(px))
  const [lastPx, setLastPx] = React.useState(px)
  if (px !== lastPx) {
    setLastPx(px)
    if (Number(text) !== px) setText(px == null ? "" : String(px))
  }

  const choose = (preset: string) => {
    // An empty value is the group deselecting itself on a second click.
    if (!preset) return
    if (preset === AS_COMPUTER) {
      onChange(null)
      return
    }
    if (preset !== CUSTOM_PRESET) {
      onChange({ preset: preset as SizeChoice["preset"] })
      return
    }
    // Start from the height on screen, so switching changes nothing until a
    // number is typed.
    onChange({ preset: CUSTOM_PRESET, px: inForce[kind] })
  }

  const steps = [...SIZE_STEPS, CUSTOM_PRESET] as const

  return (
    <Field data-invalid={problem ? true : undefined}>
      <FieldTitle id={`${id}-label`}>{t(`platformSettings.appearance.${name}`)}</FieldTitle>
      <ToggleGroup
        type="single"
        spacing={0}
        variant="outline"
        className="flex-wrap"
        value={value?.preset ?? AS_COMPUTER}
        aria-labelledby={`${id}-label`}
        onValueChange={choose}
      >
        {(device === "computer" ? steps : ([AS_COMPUTER, ...steps] as const)).map((step) => (
          <ToggleGroupItem key={step} value={step}>
            {t(`platformSettings.appearance.sizes.${step}`)}
          </ToggleGroupItem>
        ))}
      </ToggleGroup>
      {custom ? (
        // A Field stretches its own children; the wrapper takes the row so the
        // field can stay as wide as a height.
        <div>
          <InputGroup className="w-fit">
            <InputGroupInput
              id={id}
              type="number"
              inputMode="numeric"
              min={scale.min}
              max={scale.max}
              step={1}
              aria-label={t("platformSettings.appearance.customPx", {
                name: t(`platformSettings.appearance.${name}`),
              })}
              aria-invalid={problem === "range"}
              className="w-[6ch] tabular-nums"
              value={text}
              onChange={(event) => {
                setText(event.target.value)
                const px = event.target.value.trim() === "" ? null : Number(event.target.value)
                onChange({ preset: CUSTOM_PRESET, px })
              }}
            />
            <InputGroupAddon align="inline-end">
              <InputGroupText>{t("platformSettings.appearance.pxUnit")}</InputGroupText>
            </InputGroupAddon>
          </InputGroup>
        </div>
      ) : null}
      <FieldDescription>
        {t(`platformSettings.appearance.${name}Hint`, { px: inForce[kind] })}
        {custom && problem !== "range"
          ? ` ${t("platformSettings.appearance.customPxRange", { min: scale.min, max: scale.max })}`
          : null}
      </FieldDescription>
      {problem === "range" ? (
        <FieldError>
          {t("platformSettings.appearance.customPxRange", { min: scale.min, max: scale.max })}
        </FieldError>
      ) : problem === "belowControls" ? (
        <FieldError>
          {t("platformSettings.appearance.rowBelowControls", { px: inForce.control })}
        </FieldError>
      ) : null}
    </Field>
  )
}

/**
 * Which device's heights are edited below, and drawn by the preview. A height
 * of a device that is not on screen can be what keeps the appearance from being
 * saved, so the switch names it.
 */
function DeviceField({
  value,
  config,
  onChange,
}: {
  value: Device
  config: ThemeConfig
  onChange: (next: Device) => void
}) {
  const { t } = useTranslation()
  const hidden = devicesToCorrect(config).filter((device) => device !== value)

  return (
    <Field data-invalid={hidden.length > 0 ? true : undefined}>
      <FieldTitle id="appearance-device">{t("platformSettings.appearance.device")}</FieldTitle>
      <ToggleGroup
        type="single"
        spacing={0}
        variant="outline"
        className="flex-wrap"
        value={value}
        aria-labelledby="appearance-device"
        onValueChange={(next) => {
          // An empty value is the group deselecting itself on a second click.
          if (next) onChange(next as Device)
        }}
      >
        {DEVICES.map((device) => (
          <ToggleGroupItem key={device} value={device}>
            {t(`platformSettings.appearance.devices.${device}`)}
          </ToggleGroupItem>
        ))}
      </ToggleGroup>
      <FieldDescription>
        {t("platformSettings.appearance.deviceHint", {
          tablet: TABLET_FROM_PX,
          tabletEnd: COMPUTER_FROM_PX - 1,
          computer: COMPUTER_FROM_PX,
        })}
      </FieldDescription>
      {hidden.map((device) => (
        <FieldError key={device}>
          {t("platformSettings.appearance.heightsToCorrect", {
            device: t(`platformSettings.appearance.devices.${device}`),
          })}
        </FieldError>
      ))}
    </Field>
  )
}

/**
 * Both modes at once, built from the real components and painted by the
 * draft: the page itself shows only the mode it is in, and charts appear
 * nowhere on it. `.light` / `.dark` scope the platform's tokens to each tile
 * (preset.css and the runtime stylesheet both honour them). Purely visual,
 * so the tiles are inert and hidden from assistive technology.
 *
 * The tiles sit inside `[data-appearance-scope]`, where the editor's own
 * stylesheet paints them with the draft alone. A table, a menu's item and a
 * chart stand in them on what they stand on in the pages.
 *
 * Beside the fields it stays in view while they scroll: a phone's height shows
 * nowhere else in this window. The card around it must not be a scroll
 * container (`overflow-clip`, not a Card's `overflow-hidden`), or it would
 * stand still in a box that never scrolls.
 */
function AppearancePreview({
  name,
  scope,
  offersShell,
}: {
  name: string
  scope: string
  offersShell: boolean
}) {
  const { t } = useTranslation()
  const bars = ["h-2/5 bg-chart-1", "h-3/5 bg-chart-2", "h-full bg-chart-3", "h-4/5 bg-chart-4", "h-1/2 bg-chart-5"]

  return (
    <section
      aria-labelledby="appearance-preview"
      className="flex flex-col gap-3 lg:sticky lg:top-0 lg:self-start"
    >
      <FieldTitle id="appearance-preview">{t("platformSettings.appearance.preview")}</FieldTitle>
      <div
        className="grid grid-cols-1 gap-3 sm:grid-cols-2"
        aria-hidden
        inert
        data-appearance-scope={scope}
      >
        {(["light", "dark"] as const).map((mode) => (
          <div
            key={mode}
            data-mode={mode}
            className={cn(
              mode,
              "flex min-w-0 flex-col gap-3 rounded-2xl bg-background p-3 text-foreground ring-1 ring-foreground/10"
            )}
          >
            <p className="text-xs text-muted-foreground">
              {t(mode === "light" ? "platformSettings.logoLight" : "platformSettings.logoDark")}
            </p>
            <div className="flex flex-col gap-2 rounded-xl bg-card p-3 text-card-foreground ring-1 [--outline-share:10%]">
              <p className="truncate font-medium">{name}</p>
              <p className="text-xs text-muted-foreground">
                {t("platformSettings.appearance.previewText")}
              </p>
              <InputGroup>
                <InputGroupInput placeholder="name@example.com" dir="ltr" />
              </InputGroup>
              <Button>{t("common.save")}</Button>
            </div>
            <div className="flex flex-wrap items-center gap-2">
              <Button size="sm" variant="outline">
                {t("common.cancel")}
              </Button>
              <Badge variant="secondary">{t("common.active")}</Badge>
            </div>
            <div className="overflow-hidden rounded-lg border border-card-outline">
              <Table containerClassName="bg-card text-card-foreground">
                <TableBody>
                  {/* A row of text, then a row as the list pages draw theirs (an
                      avatar and an actions button), which the setting leaves
                      taller by their extra height. The names truncate inside
                      their own direction, so a Latin name in Arabic keeps its start. */}
                  <TableRow>
                    <TableCell className="w-full max-w-0">
                      <bdi dir="auto" className="block truncate">
                        {name}
                      </bdi>
                    </TableCell>
                    <TableCell className="text-end">{t("common.active")}</TableCell>
                  </TableRow>
                  <TableRow>
                    <TableCell className="w-full max-w-0">
                      <div className="flex items-center gap-2">
                        <EntityAvatar name={name} />
                        <bdi dir="auto" className="min-w-0 truncate">
                          name@example.com
                        </bdi>
                      </div>
                    </TableCell>
                    <TableCell className="text-end">
                      <Button variant="ghost" size="icon-sm">
                        <MoreHorizontalIcon />
                        <span className="sr-only">{t("common.actions")}</span>
                      </Button>
                    </TableCell>
                  </TableRow>
                </TableBody>
              </Table>
            </div>
            {offersShell ? (
              <div className="flex flex-col gap-1 rounded-xl bg-sidebar p-1 text-sm text-sidebar-foreground ring-1 ring-sidebar-border">
                <p className="truncate rounded-xl px-3 py-1.5">{t("nav.dashboard")}</p>
                <p className="truncate rounded-xl bg-sidebar-active px-3 py-1.5 font-medium text-sidebar-active-foreground">
                  {t("nav.users")}
                </p>
              </div>
            ) : null}
            <div className="rounded-xl bg-popover p-1 text-popover-foreground shadow-lg ring-1">
              <p className="rounded-lg bg-accent px-3 py-1.5 text-sm text-accent-foreground">
                {t("platformSettings.appearance.previewMenuItem")}
              </p>
            </div>
            <div className="flex h-18 items-end gap-1 rounded-xl bg-card p-3 text-card-foreground ring-1">
              {bars.map((bar) => (
                <div key={bar} className={cn("flex-1 rounded-t-sm", bar)} />
              ))}
            </div>
          </div>
        ))}
      </div>
    </section>
  )
}

/**
 * A custom base, card or side menu colour is applied literally, so it can be
 * one no text reads well on. Saying so is the console's job; refusing is not —
 * the colour is the administrator's to choose. A chart colour is drawn as it was
 * chosen, so it can be one that hardly shows on the card. The other colours carry
 * a text of their own that reads on every one of them, or are a line.
 */
function ReadabilityWarnings({
  role,
  config,
  value,
}: {
  role: Role
  config: ThemeConfig
  value: ColorChoice
}) {
  const { t } = useTranslation()
  const needed = role === "chart" ? 3 : 4.5
  const readability = (hex: string, mode: ColorMode) =>
    role === "base"
      ? baseReadability(hex, mode)
      : role === "chart"
        ? chartContrast(config, mode)
        : role === "card" || role === "sidebar"
          ? surfaceReadability(role, hex, mode)
          : Infinity
  const modes = (["light", "dark"] as const)
    .map((mode) => ({
      mode,
      ratio: readability((mode === "light" ? value.light : value.dark) ?? "", mode),
    }))
    .filter((entry) => entry.ratio < needed)

  if (modes.length === 0) return null

  return (
    <Alert>
      <AlertTitle>{t("platformSettings.appearance.lowContrastTitle")}</AlertTitle>
      {modes.map((entry) => (
        <AlertDescription key={entry.mode}>
          {t(`platformSettings.appearance.${role === "chart" ? "chartLowContrast" : "lowContrast"}`, {
            mode: t(entry.mode === "light" ? "platformSettings.logoLight" : "platformSettings.logoDark"),
            // Down, never up: "4.5:1, below the 4.5:1" would explain nothing.
            ratio: (Math.floor(entry.ratio * 10) / 10).toFixed(1),
          })}
        </AlertDescription>
      ))}
    </Alert>
  )
}

/**
 * The preview's own stylesheet: the appearance being edited, for the inside of
 * `[data-appearance-scope="<scope>"]` alone (build-theme.ts `themeCss`), at the
 * heights of the device being edited rather than of this window.
 */
function ScopedAppearance({
  config,
  scope,
  device,
}: {
  config: ThemeConfig
  scope: string
  device: Device
}) {
  // The key is the configuration itself, so a new object with the same
  // choices computes nothing again.
  const key = themeConfigKey(config)
  const css = React.useMemo(
    () => themeCss(buildThemeVars(toThemeConfig(JSON.parse(key))), scope, device),
    [key, scope, device]
  )
  useAdoptedStyleSheet(css)
  return null
}

/**
 * The size of the header's icon buttons and avatar. Two steps, no custom
 * value: the header is 56px tall at both, and the owner wants nothing larger.
 */
function HeaderIconSizeField({
  value,
  onChange,
}: {
  value: HeaderIconSize
  onChange: (value: HeaderIconSize) => void
}) {
  const { t } = useTranslation()
  const px = HEADER_ICON_SIZE_PX[value]

  return (
    <Field>
      <FieldTitle id="appearance-header-icon-size">
        {t("platformSettings.appearance.headerIconSize")}
      </FieldTitle>
      <ToggleGroup
        type="single"
        spacing={0}
        variant="outline"
        value={value}
        aria-labelledby="appearance-header-icon-size"
        onValueChange={(next) => {
          // An empty value is the group deselecting itself on a second click.
          if (!next) return
          onChange(next as HeaderIconSize)
        }}
      >
        {HEADER_ICON_SIZES.map((option) => (
          <ToggleGroupItem key={option} value={option}>
            {t(`platformSettings.appearance.headerIconSizes.${option}`)}
          </ToggleGroupItem>
        ))}
      </ToggleGroup>
      <FieldDescription>
        {t("platformSettings.appearance.headerIconSizeHint", {
          icon: px.icon,
          button: px.button,
        })}
      </FieldDescription>
    </Field>
  )
}

/**
 * Every choice of an appearance, and the preview of both modes.
 *
 * The preview's tiles are painted with `value` inside `previewScope`, at the
 * heights of the device chosen here. The platform's card also recolours the
 * whole console for its administrator; an application's never does.
 *
 * `offersShell` is the platform's alone: an application's sign-in pages have no
 * side menu and no header, so its appearance offers no choice for them.
 *
 * `inherits` is an application's alone: every choice it can make may also be left
 * to the platform. `value` is then what its pages show (`mergeAppearance`), and
 * an edit names the choice it makes the application's own.
 */
export function AppearanceEditor({
  value,
  onChange,
  previewName,
  previewScope,
  offersShell = false,
  inherits,
}: {
  value: ThemeConfig
  onChange: (update: (current: ThemeConfig) => ThemeConfig, choice?: OwnChoice) => void
  previewName: string
  previewScope: string
  offersShell?: boolean
  inherits?: Inheritance
}) {
  const { t } = useTranslation()
  const [device, setDevice] = React.useState<Device>("computer")
  const set = (values: Partial<ThemeConfig>, choice?: OwnChoice) =>
    onChange((current) => ({ ...current, ...values }), choice)
  const baseOptions = [...BASE_COLOR_NAMES]
  const themeOptions = isBaseName(value.base.preset)
    ? [value.base.preset, ...ACCENT_COLOR_NAMES]
    : ACCENT_COLOR_NAMES
  // A gray theme is named after the base it stands on, which the platform may have changed
  // since the application chose it: the fields name it as it is drawn.
  const config = withBase(value, value.base)
  const follows = (choice: OwnChoice) => inherits !== undefined && !inherits.own.includes(choice)
  const platformOption = (choice: OwnChoice) =>
    inherits && {
      appearance: inherits.platform,
      chosen: follows(choice),
      onChoose: () => inherits.onFollow(choice),
    }

  return (
    <div className="grid gap-8 lg:grid-cols-[minmax(0,1fr)_minmax(0,24rem)]">
      <FieldGroup>
        <ColorChoiceField
          role="base"
          options={baseOptions}
          config={config}
          platform={platformOption("base")}
          onChange={(base) => onChange((current) => withBase(current, base), "base")}
        />
        <FieldSeparator />
        <ColorChoiceField
          role="theme"
          options={themeOptions}
          config={config}
          platform={platformOption("theme")}
          onChange={(theme) => set({ theme }, "theme")}
        />
        <FieldSeparator />
        <ColorChoiceField
          role="chart"
          options={themeOptions}
          config={config}
          platform={platformOption("chart")}
          onChange={(chart) => set({ chart }, "chart")}
        />
        {(["card", "cardBorder"] as const).map((role) => (
          <React.Fragment key={role}>
            {/* The border belongs to the cards' colour: no line parts the two. */}
            {role === "cardBorder" ? null : <FieldSeparator />}
            <ColorChoiceField
              role={role}
              config={config}
              platform={platformOption(role)}
              onChange={(choice) => set({ [role]: choice }, role)}
              onFollow={() => set({ [role]: null }, role)}
            />
          </React.Fragment>
        ))}
        {offersShell
          ? (["sidebar", "sidebarActive"] as const).map((role) => (
              <React.Fragment key={role}>
                <FieldSeparator />
                <ColorChoiceField
                  role={role}
                  config={config}
                  onChange={(choice) => set({ [role]: choice })}
                  onFollow={() => set({ [role]: null })}
                />
              </React.Fragment>
            ))
          : null}
        <FieldSeparator />
        {/* With one option more, half a row is too short for the corners. */}
        <div className={cn("grid gap-7", !inherits && "@lg/field-group:grid-cols-2")}>
          <Field>
            <FieldTitle id="appearance-radius">
              {t("platformSettings.appearance.radius")}
            </FieldTitle>
            <ToggleGroup
              type="single"
              spacing={0}
              variant="outline"
              className="flex-wrap"
              value={follows("radius") ? AS_PLATFORM : value.radius}
              aria-labelledby="appearance-radius"
              onValueChange={(next) => {
                // An empty value is the group deselecting itself on a second click.
                if (!next) return
                if (next === AS_PLATFORM) inherits?.onFollow("radius")
                else set({ radius: next as RadiusName }, "radius")
              }}
            >
              {inherits ? (
                <ToggleGroupItem value={AS_PLATFORM}>{t("applications.appearance.asPlatform")}</ToggleGroupItem>
              ) : null}
              {RADIUS_OPTIONS.map((option) => (
                <ToggleGroupItem key={option.name} value={option.name}>
                  {t(`platformSettings.appearance.radii.${option.name}`)}
                </ToggleGroupItem>
              ))}
            </ToggleGroup>
          </Field>
          <Field>
            <FieldTitle id="appearance-menu-accent">
              {t("platformSettings.appearance.menuAccent")}
            </FieldTitle>
            <ToggleGroup
              type="single"
              spacing={0}
              variant="outline"
              className="flex-wrap"
              value={follows("menuAccent") ? AS_PLATFORM : value.menuAccent}
              aria-labelledby="appearance-menu-accent"
              onValueChange={(next) => {
                if (!next) return
                if (next === AS_PLATFORM) inherits?.onFollow("menuAccent")
                else set({ menuAccent: next as MenuAccent }, "menuAccent")
              }}
            >
              {inherits ? (
                <ToggleGroupItem value={AS_PLATFORM}>{t("applications.appearance.asPlatform")}</ToggleGroupItem>
              ) : null}
              {MENU_ACCENT_OPTIONS.map((option) => (
                <ToggleGroupItem key={option} value={option}>
                  {t(`platformSettings.appearance.menuAccents.${option}`)}
                </ToggleGroupItem>
              ))}
            </ToggleGroup>
            <FieldDescription>
              {t("platformSettings.appearance.menuAccentHint")}
            </FieldDescription>
          </Field>
        </div>
        <FieldSeparator />
        <div className="grid gap-7">
          {inherits ? (
            <Field>
              <FieldTitle id="appearance-heights">{t("applications.appearance.heights")}</FieldTitle>
              <ToggleGroup
                type="single"
                spacing={0}
                variant="outline"
                className="flex-wrap"
                value={follows("heights") ? AS_PLATFORM : "own"}
                aria-labelledby="appearance-heights"
                onValueChange={(next) => {
                  if (!next) return
                  // Its own start as the platform's are now: nothing moves until one is changed.
                  if (next === AS_PLATFORM) inherits.onFollow("heights")
                  else set({}, "heights")
                }}
              >
                <ToggleGroupItem value={AS_PLATFORM}>{t("applications.appearance.asPlatform")}</ToggleGroupItem>
                <ToggleGroupItem value="own">{t("applications.appearance.ownHeights")}</ToggleGroupItem>
              </ToggleGroup>
            </Field>
          ) : null}
          {follows("heights") ? null : (
            <>
              <DeviceField value={device} config={value} onChange={setDevice} />
              {(["control", "row"] as const).map((kind) => (
                <SizeChoiceField
                  // A number being typed belongs to one device's height.
                  key={`${device}-${kind}`}
                  kind={kind}
                  device={device}
                  config={value}
                  onChange={(size) => set({ [HEIGHT_SLOTS[device][kind]]: size }, "heights")}
                />
              ))}
            </>
          )}
        </div>
        {offersShell ? (
          <>
            <FieldSeparator />
            <HeaderIconSizeField
              value={value.headerIconSize}
              onChange={(headerIconSize) =>
                onChange((current) => ({ ...current, headerIconSize }))
              }
            />
          </>
        ) : null}
      </FieldGroup>
      <ScopedAppearance
        config={value}
        scope={previewScope}
        device={follows("heights") ? "computer" : device}
      />
      <AppearancePreview name={previewName} scope={previewScope} offersShell={offersShell} />
    </div>
  )
}

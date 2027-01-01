import { useMutation, useQueryClient } from "@tanstack/react-query"
import * as React from "react"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"

import { api } from "@authsystem/api/client"
import { getErrorMessage } from "@authsystem/api/errors"
import type { Schemas } from "@authsystem/api/types"
import { useBranding, useThemePreview } from "@authsystem/ui/branding"
import { Button } from "@authsystem/ui/button"
import {
  Card,
  CardContent,
  CardDescription,
  CardFooter,
  CardHeader,
  CardTitle,
} from "@authsystem/ui/card"
import {
  Field,
  FieldContent,
  FieldDescription,
  FieldGroup,
  FieldLabel,
  FieldSeparator,
  FieldSet,
} from "@authsystem/ui/field"
import { useUnsavedChangesPrompt } from "@authsystem/ui/hooks/use-unsaved-changes"
import { Skeleton } from "@authsystem/ui/skeleton"
import { Spinner } from "@authsystem/ui/spinner"
import { Switch } from "@authsystem/ui/switch"
import {
  DEFAULT_THEME_CONFIG,
  OWN_CHOICE_NAMES,
  mergeAppearance,
  themeConfigKey,
  toApplicationAppearance,
  toThemeRequest,
  type ApplicationAppearance,
} from "@authsystem/ui/theme/theme-config"

import { AppearanceEditor } from "../../components/appearance/appearance-editor"
import { isAppearanceSavable, withBase } from "../../components/appearance/appearance-rules"
import { LogoDisplaySizeCard } from "../../components/logo-display-size/logo-display-size-card"
import { useReportUnsaved, useUnsavedParts, type UnsavedState } from "../../lib/unsaved-state"

type ApplicationDto = Schemas["ApplicationDto"]
type Draft = ApplicationAppearance & { enabled: boolean }

/**
 * What an administrator chose: which choices are the application's own, and the values of
 * those alone. The values the draft holds for the others are the platform's, never an edit.
 */
const chosenKey = (appearance: ApplicationAppearance) =>
  `${appearance.own}|${themeConfigKey(mergeAppearance(appearance, DEFAULT_THEME_CONFIG))}`

/** The preview's stylesheet scope: the console itself never takes the application's colours. */
const PREVIEW_SCOPE = "application-appearance"

/** The tab's two parts, each with edits of its own; the tab holds the one leave-prompt. */
const APPEARANCE_PARTS = ["logoSize", "appearance"] as const

/**
 * An application's own appearance: a switch, and the same editor as the
 * platform's. While it is on, the accounts pages the application sends people
 * to show it in place of the platform's; off, they show the platform's, and
 * the saved appearance is kept.
 *
 * Each choice is the application's own or the platform's, which the editor and
 * its preview follow as it changes (`mergeAppearance`). An application with no
 * saved appearance begins with every choice the platform's. Only the preview
 * tiles are painted with it.
 *
 * Seeded once, at mount: the page mounts it per application and keeps it
 * mounted across tab switches, so neither a refetch nor a tab overwrites what
 * is being edited. It waits for the platform's appearance, which it takes
 * choices from, to be known.
 */
export default function ApplicationAppearanceTab(props: {
  application: ApplicationDto
  canUpdate: boolean
}) {
  const { isPending } = useBranding()
  const { reporters, combined } = useUnsavedParts(APPEARANCE_PARTS)
  const unsavedPrompt = useUnsavedChangesPrompt(combined)
  return (
    <div className="flex flex-col gap-6">
      <ApplicationLogoSizeCard {...props} onUnsavedChange={reporters.logoSize} />
      {isPending ? (
        <Skeleton className="h-96 w-full" />
      ) : (
        <ApplicationAppearanceCard {...props} onUnsavedChange={reporters.appearance} />
      )}
      {unsavedPrompt}
    </div>
  )
}

/**
 * The height the application's logo is shown at above the form on its sign-in pages (owner
 * decision D6): on this tab, outside the logo's upload dialog, saved on its own.
 */
function ApplicationLogoSizeCard({
  application,
  canUpdate,
  onUnsavedChange,
}: {
  application: ApplicationDto
  canUpdate: boolean
  onUnsavedChange: (state: UnsavedState) => void
}) {
  const queryClient = useQueryClient()
  const appId = application.id as string

  const save = React.useCallback(
    async (logoHeightPx: number | null) => {
      const { data, error } = await api.PUT("/api/v1/Applications/{id}/logo-height", {
        params: { path: { id: appId } },
        body: { logoHeightPx },
      })
      if (error) throw error
      // The page's read of the application, at once, as the appearance's save does.
      queryClient.setQueryData<ApplicationDto>(["applications", appId], (old) =>
        old ? { ...old, logoHeightPx: data?.logoHeightPx ?? null } : old
      )
      void queryClient.invalidateQueries({ queryKey: ["applications"] })
      return data?.logoHeightPx
    },
    [appId, queryClient]
  )

  return (
    <LogoDisplaySizeCard
      owner="application"
      storedPx={application.logoHeightPx}
      name={application.name ?? ""}
      lightSrc={application.logoUrl}
      darkSrc={application.logoUrlDark}
      canEdit={canUpdate}
      save={save}
      onUnsavedChange={onUnsavedChange}
    />
  )
}

function ApplicationAppearanceCard({
  application,
  canUpdate,
  onUnsavedChange,
}: {
  application: ApplicationDto
  canUpdate: boolean
  onUnsavedChange: (state: UnsavedState) => void
}) {
  const { t } = useTranslation()
  const queryClient = useQueryClient()
  const { savedTheme } = useThemePreview()
  // The platform's appearance as an application can have it: its sign-in pages
  // have no side menu, so the menu's colours are the platform's alone.
  const platformTheme = React.useMemo(
    () => ({ ...savedTheme, sidebar: null, sidebarActive: null }),
    [savedTheme]
  )
  const appId = application.id as string

  // What the editor shows before any edit: the saved one, or the platform's in every choice.
  const [saved, setSaved] = React.useState<Draft>(() => ({
    enabled: application.themeEnabled ?? false,
    ...(toApplicationAppearance(application.theme, application.themeOwnChoices) ?? {
      theme: platformTheme,
      own: [],
    }),
  }))
  const [draft, setDraft] = React.useState(saved)
  // What its pages would show: the platform's as it is now, in each choice left to it.
  const shown = mergeAppearance(draft, platformTheme)

  const appearanceEdited = chosenKey(draft) !== chosenKey(saved)
  const isDirty = draft.enabled !== saved.enabled || appearanceEdited

  const save = useMutation({
    mutationFn: async ({ enabled, appearance }: { enabled: boolean; appearance: ApplicationAppearance | null }) => {
      const { data, error } = await api.PUT("/api/v1/Applications/{id}/appearance", {
        params: { path: { id: appId } },
        // Off with nothing edited sends no appearance: the saved one stays.
        body: {
          enabled,
          theme: appearance && toThemeRequest(appearance.theme),
          ownChoices: appearance && appearance.own,
        },
      })
      if (error) throw error
      return data
    },
    onSuccess: (data) => {
      const enabled = data?.enabled ?? false
      const stored = toApplicationAppearance(data?.theme, data?.ownChoices)
      // The page's read of the application, at once: every later save on the
      // page builds on what is stored, not on what it rendered before.
      queryClient.setQueryData<ApplicationDto>(["applications", appId], (old) =>
        old
          ? { ...old, themeEnabled: enabled, theme: data?.theme ?? null, themeOwnChoices: data?.ownChoices ?? null }
          : old
      )
      void queryClient.invalidateQueries({ queryKey: ["applications"] })
      setSaved((current) => ({ ...current, ...stored, enabled }))
      setDraft((current) => ({ ...current, ...stored, enabled }))
      toast.success(t("applications.appearance.saved"))
    },
    onError: (error) => toast.error(getErrorMessage(error)),
  })

  useReportUnsaved(onUnsavedChange, isDirty, save.isPending)
  const switchId = `application-appearance-enabled-${appId}`

  return (
    <Card className="overflow-clip">
      <CardHeader>
        <CardTitle>{t("applications.appearance.title")}</CardTitle>
        <CardDescription>{t("applications.appearance.subtitle")}</CardDescription>
      </CardHeader>
      <CardContent>
        <FieldGroup>
          <Field orientation="horizontal">
            <FieldContent>
              <FieldLabel htmlFor={switchId}>{t("applications.appearance.enable")}</FieldLabel>
              <FieldDescription>
                {draft.enabled
                  ? t("applications.appearance.enabledHint")
                  : t("applications.appearance.disabledHint")}
              </FieldDescription>
            </FieldContent>
            <Switch
              id={switchId}
              checked={draft.enabled}
              disabled={!canUpdate || save.isPending}
              onCheckedChange={(enabled) => setDraft((current) => ({ ...current, enabled }))}
            />
          </Field>
          <FieldSeparator />
          {/* Off, the editor shows what would apply and takes no edit. */}
          <FieldSet disabled={!draft.enabled || !canUpdate}>
            <AppearanceEditor
              value={shown}
              onChange={(update, choice) =>
                setDraft((current) => ({
                  ...current,
                  theme: update(mergeAppearance(current, platformTheme)),
                  own: OWN_CHOICE_NAMES.filter((name) => name === choice || current.own.includes(name)),
                }))
              }
              inherits={{
                platform: platformTheme,
                own: draft.own,
                onFollow: (choice) =>
                  setDraft((current) => ({ ...current, own: current.own.filter((name) => name !== choice) })),
              }}
              previewName={application.name ?? ""}
              previewScope={PREVIEW_SCOPE}
            />
          </FieldSet>
        </FieldGroup>
      </CardContent>
      {canUpdate ? (
        <CardFooter className="flex-wrap gap-2">
          <Button
            disabled={!isDirty || !isAppearanceSavable(shown) || save.isPending}
            onClick={() =>
              save.mutate({
                enabled: draft.enabled,
                appearance:
                  draft.enabled || appearanceEdited
                    ? { theme: withBase(shown, shown.base), own: draft.own }
                    : null,
              })
            }
          >
            {save.isPending ? <Spinner data-icon="inline-start" /> : null}
            {t("common.save")}
          </Button>
          <Button
            variant="outline"
            disabled={!isDirty || save.isPending}
            onClick={() => setDraft(saved)}
          >
            {t("platformSettings.appearance.revert")}
          </Button>
          <Button
            variant="ghost"
            disabled={!draft.enabled || draft.own.length === 0 || save.isPending}
            onClick={() => setDraft((current) => ({ ...current, own: [] }))}
          >
            {t("applications.appearance.allAsPlatform")}
          </Button>
        </CardFooter>
      ) : null}
    </Card>
  )
}

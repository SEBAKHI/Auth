import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { Check, Trash2 } from "lucide-react"
import * as React from "react"
import { useTranslation } from "react-i18next"
import { useNavigate, useParams } from "react-router-dom"
import { toast } from "sonner"

import { api } from "@authsystem/api/client"
import { getErrorMessage } from "@authsystem/api/errors"
import { unwrap } from "@authsystem/api/helpers"
import { useAuth } from "@authsystem/auth/auth-context"
import { useRecentProof } from "@authsystem/auth/recent-proof"
import { directionForLanguage, SUPPORTED_LANGUAGES } from "@authsystem/i18n"
import { PageHeader } from "@authsystem/ui/common/page-header"
import { ConfirmDialog } from "@authsystem/ui/common/confirm-dialog"
import { usePageBreadcrumb } from "@authsystem/ui/crumbs"
import { Badge } from "@authsystem/ui/badge"
import { Button } from "@authsystem/ui/button"
import {
  Field,
  FieldDescription,
  FieldError,
  FieldGroup,
  FieldLabel,
  FieldTitle,
} from "@authsystem/ui/field"
import { formatDateTime } from "@authsystem/ui/format"
import { Input } from "@authsystem/ui/input"
import { Skeleton } from "@authsystem/ui/skeleton"
import { Tabs, TabsList, TabsTrigger } from "@authsystem/ui/tabs"
import { Tooltip, TooltipContent, TooltipTrigger } from "@authsystem/ui/tooltip"
import { useDebouncedValue } from "@authsystem/ui/hooks/use-debounced-value"
import { useUnsavedChangesPrompt } from "@authsystem/ui/hooks/use-unsaved-changes"
import type { ReactCodeMirrorRef } from "@uiw/react-codemirror"
import { PERMISSIONS } from "@/lib/constants"
import { CodeEditor } from "./components/code-editor"
import { insertAtCursor } from "./components/code-editor-utils"
import { DeleteLayoutDialog } from "./components/delete-record-dialogs"
import { PreviewPane } from "./components/preview-pane"
import { PublishConfirmationSummary } from "./components/publish-confirmation-summary"
import { useSingleFlightConfirm } from "./components/use-single-flight-confirm"
import { VariablePalette } from "./components/variable-palette"
import {
  getRendererGlobals,
  type NotificationPreviewDto,
  type TemplateVariable,
  isGlobalLayout,
} from "./lib"

/** Per-language chrome strings stored in the layout's StringsJson. */
type LayoutStrings = Record<string, Record<string, string>>

interface LayoutPublicationTarget {
  item: string
  applicationName: string | null
  revisionAt: string
}

interface LayoutDraftState {
  source: unknown
  name: string
  content: string
  strings: LayoutStrings
  /** "" means the default card colour. */
  cardColorLight: string
  cardColorDark: string
}

interface LayoutSaveSnapshot {
  name: string
  content: string
  stringsJson: string
  cardColorLight: string
  cardColorDark: string
  expectedModifiedAt: string | null
}

// The cards of the shipped layout. A layout that sets no colour is drawn with these,
// and the server builds the logo backgrounds in them (CardColor.DefaultLight/Dark).
const DEFAULT_CARD_COLOR_LIGHT = "#FFFFFF"
const DEFAULT_CARD_COLOR_DARK = "#1A1A1C"

// Mirrors the server's CardColor rule only to flag a typo before saving; the server
// still decides, and its error is shown when the two disagree.
const CARD_COLOR = /^#[0-9A-Fa-f]{6}$/

function isCardColorValid(value: string) {
  return value.trim() === "" || CARD_COLOR.test(value.trim())
}

/** The preview's wire form: null for "use the default". */
function cardColorOrNull(value: string) {
  const trimmed = value.trim()
  return trimmed === "" ? null : trimmed
}

/**
 * The draft save's wire form: "" returns the colour to the default. Null would mean
 * "keep the saved colour" there, which is what a client that never sends the field
 * gets, so clearing the field has to say so explicitly.
 */
function cardColorForSave(value: string) {
  return value.trim()
}

function parseStrings(json: string | null | undefined): LayoutStrings {
  if (!json) return {}
  try {
    const parsed: unknown = JSON.parse(json)
    return typeof parsed === "object" && parsed !== null
      ? (parsed as LayoutStrings)
      : {}
  } catch {
    return {}
  }
}

/**
 * Layout editor: the Liquid HTML document with its content slot, per-language
 * footer strings, and a live preview with placeholder body content. Publishing
 * copies the draft to the live columns atomically.
 */
export function NotificationLayoutDetailPage() {
  const { id = "" } = useParams()
  const { t } = useTranslation()
  const { hasPermission } = useAuth()
  const queryClient = useQueryClient()
  const withRecentProof = useRecentProof()
  const editorRef = React.useRef<ReactCodeMirrorRef>(null)

  const canManage = hasPermission(PERMISSIONS.notificationLayouts.manage)
  const navigate = useNavigate()
  const [deleteOpen, setDeleteOpen] = React.useState(false)

  // The layout's placeholder slots are a fixed contract with the renderer —
  // it injects exactly these into every message. Unlike the type variable
  // catalog there is nothing to manage: a custom slot would render empty on
  // every send, and removing the content slot would blank every message.
  const layoutSlots: TemplateVariable[] = React.useMemo(
    () => [
      {
        name: "content",
        insertText: "{{ content | raw }}",
        required: true,
        description: t("notifications.layoutSlotContent"),
      },
      {
        name: "dir",
        insertText: "{{ dir }}",
        description: t("notifications.layoutSlotDir"),
      },
      {
        name: "lang",
        insertText: "{{ lang }}",
        description: t("notifications.layoutSlotLang"),
      },
      {
        name: "strings.footer",
        insertText: "{{ strings.footer | raw }}",
        description: t("notifications.layoutSlotFooter"),
      },
      {
        name: "Layout.CardColorLight",
        insertText: "{{ Layout.CardColorLight }}",
        description: t("notifications.layoutSlotCardColorLight"),
      },
      {
        name: "Layout.CardColorDark",
        insertText: "{{ Layout.CardColorDark }}",
        description: t("notifications.layoutSlotCardColorDark"),
      },
    ],
    [t]
  )

  // Renderer globals (Platform/Application/SenderName/Year) are available to
  // layouts exactly as they are to templates — shown so nothing stays guesswork.
  const rendererGlobals = React.useMemo(() => getRendererGlobals(t), [t])

  const query = useQuery({
    queryKey: ["notification-layout", id],
    queryFn: () =>
      unwrap(
        api.GET("/api/v1/notification-layouts/{id}", {
          params: { path: { id } },
        })
      ),
    enabled: Boolean(id),
  })
  const layout = query.data

  usePageBreadcrumb(layout ? layout.name : undefined)

  const loadedDraft = React.useMemo<LayoutDraftState>(
    () => ({
      source: layout,
      name: layout?.name ?? "",
      content: layout?.draftContent ?? "",
      strings: parseStrings(layout?.draftStringsJson),
      cardColorLight: layout?.draftCardColorLight ?? "",
      cardColorDark: layout?.draftCardColorDark ?? "",
    }),
    [layout]
  )
  const [editedDraft, setEditedDraft] =
    React.useState<LayoutDraftState | null>(null)
  const draft =
    editedDraft !== null && editedDraft.source === layout
      ? editedDraft
      : loadedDraft
  const { name, content, strings, cardColorLight, cardColorDark } = draft
  const updateDraft = <
    K extends "name" | "content" | "strings" | "cardColorLight" | "cardColorDark",
  >(
    field: K,
    next: React.SetStateAction<LayoutDraftState[K]>
  ) =>
    setEditedDraft((current) => {
      const base =
        current !== null && current.source === layout ? current : loadedDraft
      const previous = base[field]
      return {
        ...base,
        [field]: typeof next === "function" ? next(previous) : next,
      }
    })
  const setName = (next: React.SetStateAction<string>) =>
    updateDraft("name", next)
  const setContent = (next: React.SetStateAction<string>) =>
    updateDraft("content", next)
  const setStrings = (next: React.SetStateAction<LayoutStrings>) =>
    updateDraft("strings", next)
  const setCardColorLight = (next: string) => updateDraft("cardColorLight", next)
  const setCardColorDark = (next: string) => updateDraft("cardColorDark", next)
  const [previewLanguage, setPreviewLanguage] = React.useState("en")
  const [preview, setPreview] = React.useState<NotificationPreviewDto | null>(
    null
  )
  const [publishTarget, setPublishTarget] =
    React.useState<LayoutPublicationTarget | null>(null)

  const stringsJson = React.useMemo(() => JSON.stringify(strings), [strings])
  const isDirty =
    Boolean(layout) &&
    (name !== (layout?.name ?? "") ||
      content !== (layout?.draftContent ?? "") ||
      stringsJson !== JSON.stringify(parseStrings(layout?.draftStringsJson)) ||
      cardColorLight !== (layout?.draftCardColorLight ?? "") ||
      cardColorDark !== (layout?.draftCardColorDark ?? ""))
  // Only email layouts carry a logo with a built-in background.
  const isEmailLayout = layout?.channel === "Email"
  const cardColorLightValid = isCardColorValid(cardColorLight)
  const cardColorDarkValid = isCardColorValid(cardColorDark)
  const cardColorsValid = cardColorLightValid && cardColorDarkValid

  const debouncedPreviewInput = useDebouncedValue(
    React.useMemo(
      () => ({
        content,
        stringsJson,
        previewLanguage,
        cardColorLight: cardColorLightValid ? cardColorOrNull(cardColorLight) : null,
        cardColorDark: cardColorDarkValid ? cardColorOrNull(cardColorDark) : null,
      }),
      [
        content,
        stringsJson,
        previewLanguage,
        cardColorLight,
        cardColorDark,
        cardColorLightValid,
        cardColorDarkValid,
      ]
    ),
    600
  )

  const previewMutation = useMutation({
    mutationFn: (input: {
      content: string
      stringsJson: string
      previewLanguage: string
      cardColorLight: string | null
      cardColorDark: string | null
    }) =>
      unwrap(
        api.POST("/api/v1/notification-layouts/preview", {
          body: {
            layoutContent: input.content,
            layoutStringsJson: input.stringsJson,
            languageCode: input.previewLanguage,
            cardColorLight: input.cardColorLight,
            cardColorDark: input.cardColorDark,
          },
        })
      ),
    onSuccess: (data) => setPreview(data),
  })

  const renderPreview = previewMutation.mutate
  React.useEffect(() => {
    if (debouncedPreviewInput.content) {
      renderPreview(debouncedPreviewInput)
    }
  }, [debouncedPreviewInput, renderPreview])

  const invalidate = () => {
    void queryClient.invalidateQueries({
      queryKey: ["notification-layout", id],
    })
    void queryClient.invalidateQueries({ queryKey: ["notification-layouts"] })
  }

  const saveMutation = useMutation({
    mutationFn: (snapshot: LayoutSaveSnapshot) =>
      unwrap(
        api.PUT("/api/v1/notification-layouts/{id}/draft", {
          params: { path: { id } },
          body: {
            name: snapshot.name,
            draftContent: snapshot.content,
            draftStringsJson: snapshot.stringsJson,
            draftCardColorLight: cardColorForSave(snapshot.cardColorLight),
            draftCardColorDark: cardColorForSave(snapshot.cardColorDark),
            expectedModifiedAt: snapshot.expectedModifiedAt,
          },
        })
      ),
    onSuccess: (data, snapshot) => {
      const cached =
        queryClient.setQueryData<typeof data>(["notification-layout", id], data) ??
        data
      setEditedDraft((current) => {
        const latest =
          current !== null && current.source === layout ? current : loadedDraft
        const matchesSnapshot =
          latest.name === snapshot.name &&
          latest.content === snapshot.content &&
          JSON.stringify(latest.strings) === snapshot.stringsJson &&
          latest.cardColorLight === snapshot.cardColorLight &&
          latest.cardColorDark === snapshot.cardColorDark
        return matchesSnapshot
          ? {
              source: cached,
              name: cached.name ?? "",
              content: cached.draftContent ?? "",
              strings: parseStrings(cached.draftStringsJson),
              cardColorLight: cached.draftCardColorLight ?? "",
              cardColorDark: cached.draftCardColorDark ?? "",
            }
          : { ...latest, source: cached }
      })
      toast.success(t("notifications.draftSaved"))
      void queryClient.invalidateQueries({
        queryKey: ["notification-layouts"],
      })
    },
    onError: (error) => toast.error(getErrorMessage(error)),
  })

  const saveDraft = () => {
    saveMutation.mutate({
      name,
      content,
      stringsJson,
      cardColorLight,
      cardColorDark,
      expectedModifiedAt: layout?.modifiedAt ?? null,
    })
  }

  const publishFlight = useSingleFlightConfirm()

  const publishMutation = useMutation({
    mutationFn: (expectedRevisionAt: string) =>
      withRecentProof(() =>
        unwrap(
          api.POST("/api/v1/notification-layouts/{id}/publish", {
            params: { path: { id } },
            body: { expectedRevisionAt },
          })
        )
      ),
    onSuccess: () => {
      setPublishTarget(null)
      toast.success(t("notifications.publishedToast"))
      invalidate()
    },
    onError: (error) => toast.error(getErrorMessage(error)),
    onSettled: publishFlight.release,
  })

  // Once the record is deleted there is nothing left to save: the prompt stands down
  // before the page leaves, or it would ask to discard edits to a record that is gone.
  const [deleted, setDeleted] = React.useState(false)
  const unsavedPrompt = useUnsavedChangesPrompt({
    isDirty: isDirty && !deleted,
    isSaving: saveMutation.isPending,
  })
  React.useEffect(() => {
    if (deleted) navigate("/notifications/layouts")
  }, [deleted, navigate])

  if (query.isLoading || !layout) {
    return (
      <div className="flex flex-col gap-6">
        <Skeleton className="h-10 w-72" />
        <Skeleton className="h-[540px] w-full" />
      </div>
    )
  }

  const activeStrings = strings[previewLanguage] ?? {}
  // The per-locale chrome strings below are written in the locale on the tab
  // strip, not in the console's language. `dir="auto"` cannot express that: it
  // resolves from the value, so an untranslated string always computed `ltr`.
  const contentDir = directionForLanguage(previewLanguage)

  return (
    // From `xl` the page fills the shell's height and the editor/preview pair
    // below scrolls per column, so the preview stays in view while the footer
    // strings are being edited. Narrower than that the two stack and the page
    // scrolls once.
    <div className="flex flex-col gap-6 xl:min-h-0 xl:flex-1">
      <PageHeader
        title={layout.name ?? ""}
        description={
          layout.applicationName
            ? t("notifications.appScopeDescription", {
                application: layout.applicationName,
              })
            : t("notifications.globalScopeDescription")
        }
        actions={
          canManage ? (
            <div className="flex flex-wrap items-center gap-2">
              <Button
                variant="outline"
                disabled={!isDirty || !cardColorsValid || saveMutation.isPending}
                onClick={saveDraft}
              >
                {t("notifications.saveDraft")}
              </Button>
              <Button
                disabled={
                  isDirty ||
                  !layout.hasUnpublishedChanges ||
                  publishMutation.isPending
                }
                onClick={() => {
                  const revisionAt = layout.modifiedAt ?? layout.createdAt
                  if (!revisionAt) return
                  setPublishTarget({
                    item: layout.name ?? "",
                    applicationName: layout.applicationName ?? null,
                    revisionAt,
                  })
                }}
              >
                <Check data-icon="inline-start" />
                {t("notifications.publish")}
              </Button>
              {isGlobalLayout(layout) ? (
                // The global layout stays; the button says why rather than going missing.
                <Tooltip>
                  <TooltipTrigger asChild>
                    <span tabIndex={0}>
                      <Button variant="outline" disabled>
                        <Trash2 data-icon="inline-start" />
                        {t("common.delete")}
                      </Button>
                    </span>
                  </TooltipTrigger>
                  <TooltipContent className="max-w-64">
                    {t("notifications.globalLayoutNotDeletable")}
                  </TooltipContent>
                </Tooltip>
              ) : (
                <Button variant="outline" onClick={() => setDeleteOpen(true)}>
                  <Trash2 data-icon="inline-start" />
                  {t("common.delete")}
                </Button>
              )}
            </div>
          ) : null
        }
      />

      <DeleteLayoutDialog
        target={deleteOpen ? layout : null}
        onOpenChange={setDeleteOpen}
        onDeleted={() => setDeleted(true)}
      />

      <div className="flex flex-wrap items-center gap-2">
        {layout.isPublished ? (
          <Badge>{t("notifications.published")}</Badge>
        ) : (
          <Badge variant="outline">{t("notifications.unpublished")}</Badge>
        )}
        {layout.hasUnpublishedChanges ? (
          <Badge variant="secondary">
            {t("notifications.unpublishedChanges")}
          </Badge>
        ) : null}
        {isDirty ? (
          <Badge variant="outline">{t("notifications.unsavedChanges")}</Badge>
        ) : null}
      </div>

      {/* A flex row rather than a two-column grid: `flex-1` splits the width
          exactly as `grid-cols-2` did, and only a flex child can be told to
          shrink below its content and scroll. */}
      <div className="flex flex-col gap-6 xl:min-h-0 xl:flex-1 xl:flex-row">
        <div className="flex flex-col gap-4 xl:min-h-0 xl:min-w-0 xl:flex-1 xl:overflow-y-auto">
          <Tabs value={previewLanguage} onValueChange={setPreviewLanguage}>
            {/* Wrapping needs the height to follow the rows; the strip's
                default fixed height would cut off every row but the first. */}
            <TabsList className="h-auto! flex-wrap">
              {SUPPORTED_LANGUAGES.map((language) => {
                const filled = Boolean(strings[language.code]?.footer?.trim())
                return (
                  <TabsTrigger key={language.code} value={language.code}>
                    <span dir="ltr" className="uppercase">
                      {language.code}
                    </span>
                    {filled ? <Check className="size-3" /> : null}
                  </TabsTrigger>
                )
              })}
            </TabsList>
          </Tabs>

          <FieldGroup>
            <Field data-disabled={!canManage}>
              <FieldLabel htmlFor="layout-name">
                {t("notifications.layoutName")}
              </FieldLabel>
              {/* A layout name is console metadata shared by every locale, so it
                  follows the console's direction. */}
              <Input
                id="layout-name"
                value={name}
                onChange={(e) => setName(e.target.value)}
                placeholder={t("notifications.layoutNamePlaceholder")}
                disabled={!canManage}
              />
            </Field>

            {isEmailLayout ? (
              <>
                <Field data-disabled={!canManage} data-invalid={!cardColorLightValid}>
                  <FieldLabel htmlFor="layout-card-color-light">
                    {t("notifications.cardColorLight")}
                  </FieldLabel>
                  <Input
                    id="layout-card-color-light"
                    value={cardColorLight}
                    onChange={(e) => setCardColorLight(e.target.value)}
                    placeholder={DEFAULT_CARD_COLOR_LIGHT}
                    aria-invalid={!cardColorLightValid}
                    spellCheck={false}
                    autoComplete="off"
                    disabled={!canManage}
                  />
                  <FieldDescription>
                    {t("notifications.cardColorHint", {
                      color: DEFAULT_CARD_COLOR_LIGHT,
                    })}
                  </FieldDescription>
                  {cardColorLightValid ? null : (
                    <FieldError>{t("notifications.cardColorInvalid")}</FieldError>
                  )}
                </Field>

                <Field data-disabled={!canManage} data-invalid={!cardColorDarkValid}>
                  <FieldLabel htmlFor="layout-card-color-dark">
                    {t("notifications.cardColorDark")}
                  </FieldLabel>
                  <Input
                    id="layout-card-color-dark"
                    value={cardColorDark}
                    onChange={(e) => setCardColorDark(e.target.value)}
                    placeholder={DEFAULT_CARD_COLOR_DARK}
                    aria-invalid={!cardColorDarkValid}
                    spellCheck={false}
                    autoComplete="off"
                    disabled={!canManage}
                  />
                  <FieldDescription>
                    {t("notifications.cardColorHint", {
                      color: DEFAULT_CARD_COLOR_DARK,
                    })}
                  </FieldDescription>
                  {cardColorDarkValid ? null : (
                    <FieldError>{t("notifications.cardColorInvalid")}</FieldError>
                  )}
                </Field>
              </>
            ) : null}

            {/* The editor is a CodeMirror surface, not a labelable control, so
                the field is titled and the editor carries the same aria-label. */}
            <Field>
              <FieldTitle>{t("notifications.layoutContent")}</FieldTitle>
              <CodeEditor
                ref={editorRef}
                value={content}
                onChange={setContent}
                ariaLabel={t("notifications.layoutContent")}
                allowImages
                readOnly={!canManage}
              />
            </Field>

            <VariablePalette
              title={t("notifications.layoutSlots")}
              variables={layoutSlots}
              onInsert={
                canManage
                  ? (placeholder) => {
                      if (!insertAtCursor(editorRef, placeholder)) {
                        setContent((current) => current + placeholder)
                      }
                    }
                  : undefined
              }
            />

            <VariablePalette
              title={t("notifications.globalVariables")}
              variables={rendererGlobals}
              onInsert={
                canManage
                  ? (placeholder) => {
                      if (!insertAtCursor(editorRef, placeholder)) {
                        setContent((current) => current + placeholder)
                      }
                    }
                  : undefined
              }
            />

            <Field data-disabled={!canManage}>
              <FieldLabel htmlFor="layout-footer">
                {t("notifications.layoutFooter", {
                  language: previewLanguage.toUpperCase(),
                })}
              </FieldLabel>
              <Input
                id="layout-footer"
                dir={contentDir}
                value={activeStrings.footer ?? ""}
                onChange={(e) =>
                  setStrings((current) => ({
                    ...current,
                    [previewLanguage]: {
                      ...(current[previewLanguage] ?? {}),
                      footer: e.target.value,
                    },
                  }))
                }
                placeholder={t("notifications.layoutFooterPlaceholder")}
                disabled={!canManage}
              />
              <FieldDescription>
                {t("notifications.layoutFooterHint")}
              </FieldDescription>
            </Field>
          </FieldGroup>
        </div>

        <div className="flex flex-col gap-3 xl:min-h-0 xl:min-w-0 xl:flex-1 xl:overflow-y-auto">
          <p className="text-sm font-medium">{t("notifications.preview")}</p>
          <PreviewPane
            preview={preview}
            frameHeight="560px"
            error={
              previewMutation.isError
                ? getErrorMessage(
                    previewMutation.error,
                    t("notifications.previewFailed")
                  )
                : null
            }
          />
        </div>
      </div>

      <ConfirmDialog
        open={publishTarget !== null}
        onOpenChange={(open) => {
          if (!open && !publishMutation.isPending) setPublishTarget(null)
        }}
        title={t("notifications.publishConfirmTitle", {
          item: publishTarget?.item ?? "",
        })}
        description={t("notifications.publishConfirmBody")}
        confirmLabel={t("notifications.publish")}
        loading={publishMutation.isPending}
        onConfirm={() => {
          if (publishTarget) {
            publishFlight.run(() => {
              publishMutation.mutate(publishTarget.revisionAt)
            })
          }
        }}
      >
        {publishTarget ? (
          <PublishConfirmationSummary
            item={publishTarget.item}
            revision={t("notifications.savedDraftRevision", {
              modifiedAt: formatDateTime(publishTarget.revisionAt),
            })}
            scope={
              publishTarget.applicationName ?? t("notifications.globalTemplate")
            }
          />
        ) : null}
      </ConfirmDialog>
      {unsavedPrompt}
    </div>
  )
}

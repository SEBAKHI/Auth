import { zodResolver } from "@hookform/resolvers/zod"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import * as React from "react"
import { useForm, useWatch } from "react-hook-form"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"
import { z } from "zod"

import { ConfirmDialog } from "@authsystem/ui/common/confirm-dialog"
import { FormDialog } from "@authsystem/ui/common/form-dialog"
import { PresetField } from "@authsystem/ui/common/preset-field"
import { FieldConstraints } from "@authsystem/ui/common/field-constraints"
import { Checkbox } from "@authsystem/ui/checkbox"
import {
  Field,
  FieldContent,
  FieldDescription,
  FieldGroup,
  FieldLabel,
} from "@authsystem/ui/field"
import {
  FormControl,
  FormDescription,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@authsystem/ui/form"
import { Input } from "@authsystem/ui/input"
import { RadioGroup, RadioGroupItem } from "@authsystem/ui/radio-group"
import {
  Select,
  SelectContent,
  SelectGroup,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from "@authsystem/ui/select"
import { Switch } from "@authsystem/ui/switch"
import { Textarea } from "@authsystem/ui/textarea"
import { api } from "@authsystem/api/client"
import type { PublishedErrorCode } from "@authsystem/api/error-codes.generated"
import {
  getErrorCodes,
  getErrorMessage,
  getFieldErrors,
} from "@authsystem/api/errors"
import { toNumber, unwrap } from "@authsystem/api/helpers"
import { accessMode } from "@authsystem/ui/format"
import type { Schemas } from "@authsystem/api/types"

/** The role selects' "no role" item (a Select item needs a value). */
const NO_ROLE = "__none__"

/**
 * What the update contract reads as "clear the role": null there means
 * "leave it unchanged", for clients that do not send the field at all.
 */
const EMPTY_GUID = "00000000-0000-0000-0000-000000000000"

/** The "no role" item, and "" (what a reset Select reports), both mean none. */
function roleOrNull(value: string): string | null {
  return value === "" || value === NO_ROLE ? null : value
}

/**
 * The organization-creation pair for the update body. Null for both when
 * neither changed from what the dialog loaded, which the API reads as
 * "unchanged": saving a rename then never re-checks a creator role the
 * administrator did not touch.
 */
function organizationCreationBody(
  values: { allowOrganizationCreation: boolean; organizationCreatorRoleId: string },
  stored:
    | { allowOrganizationCreation?: boolean; organizationCreatorRoleId?: string | null }
    | undefined
): { allowOrganizationCreation: boolean | null; organizationCreatorRoleId: string | null } {
  const role = roleOrNull(values.organizationCreatorRoleId)
  const unchanged =
    values.allowOrganizationCreation === (stored?.allowOrganizationCreation ?? false) &&
    role === (stored?.organizationCreatorRoleId ?? null)

  return unchanged
    ? { allowOrganizationCreation: null, organizationCreatorRoleId: null }
    : {
        allowOrganizationCreation: values.allowOrganizationCreation,
        organizationCreatorRoleId: role ?? EMPTY_GUID,
      }
}

/**
 * The default role for new members in the update body (OI-293 P3). Null when it
 * did not change from what the dialog loaded, which the API reads as "unchanged":
 * saving a rename then never re-checks a role the administrator did not touch.
 * "No role" is the empty id, which clears it.
 */
function defaultMemberRoleBody(
  value: string,
  stored: string | null | undefined
): { defaultMemberRoleId: string | null } {
  const role = roleOrNull(value)
  return role === (stored ?? null)
    ? { defaultMemberRoleId: null }
    : { defaultMemberRoleId: role ?? EMPTY_GUID }
}

function emptyToNull(value: string | undefined): string | null {
  return value && value.trim().length > 0 ? value : null
}

/** Empty input means "disabled" (null); otherwise a parsed integer. */
function emptyToNullNumber(value: string | undefined): number | null {
  if (!value || value.trim().length === 0) return null
  const parsed = Number(value)
  return Number.isFinite(parsed) ? parsed : null
}

/** One URI per line (any of the three allowlists); blank lines are not entries. */
function toRedirectUriList(value: string | undefined): string[] {
  return (value ?? "")
    .split("\n")
    .map((uri) => uri.trim())
    .filter((uri) => uri.length > 0)
}

type AccessMode = "Everyone" | "Restricted"

/**
 * The API serializes enums as their names, but the generated OpenAPI types
 * describe them as numbers, so the request body's declared type and what the
 * server actually accepts disagree. Sending the number instead would be worse:
 * the two orderings would have to stay in step by hand forever.
 */
function accessModeForWire(mode: AccessMode) {
  return mode as unknown as number
}

/**
 * Who may sign in while the application is switched on. Deliberately separate
 * from availability: this picks the audience, the header switch decides whether
 * there is one at all.
 *
 * One component for both dialogs, not two copies — the create and edit forms
 * already drifted once over the fields they each remembered to send.
 */
function AccessModeChoice({
  idPrefix,
  value,
  onChange,
}: {
  idPrefix: string
  value: AccessMode
  onChange: (value: AccessMode) => void
}) {
  const { t } = useTranslation()

  const options: { value: AccessMode; label: string; hint: string }[] = [
    {
      value: "Everyone",
      label: t("applications.accessModeEveryone"),
      hint: t("applications.accessModeEveryoneHint"),
    },
    {
      value: "Restricted",
      label: t("applications.accessModeRestricted"),
      hint: t("applications.accessModeRestrictedHint"),
    },
  ]

  return (
    <RadioGroup
      value={value}
      onValueChange={(next) => onChange(next as AccessMode)}
    >
      {options.map((option) => (
        <Field key={option.value} orientation="horizontal">
          <RadioGroupItem
            id={`${idPrefix}-${option.value}`}
            value={option.value}
          />
          <FieldContent>
            <FieldLabel
              htmlFor={`${idPrefix}-${option.value}`}
              className="font-normal"
            >
              {option.label}
            </FieldLabel>
            <FieldDescription>{option.hint}</FieldDescription>
          </FieldContent>
        </Field>
      ))}
    </RadioGroup>
  )
}

/**
 * Every application's scope: it identifies the user and nothing more, is in
 * every grant whether asked for or not, and cannot be removed — so it is stated,
 * never offered as a checkbox.
 */
export const OPENID_SCOPE = "openid"

/**
 * The scopes an administrator may allow, in the server's canonical order
 * (Auth.Domain OAuthScopes.Optional). The server refuses any other name with
 * Application.AllowedScopesInvalid.
 */
const OPTIONAL_SCOPES = [
  "profile",
  "email",
  "phone",
  "organizations.read",
] as const
type OptionalScope = (typeof OPTIONAL_SCOPES)[number]

/**
 * The allowed scopes, one checkbox each. One component for both dialogs, like
 * AccessModeChoice, so the two cannot drift over which scopes they offer.
 * Toggling keeps the canonical order, so a save sends what the server stores,
 * and keeps any scope the server returned that this list does not offer, so a
 * console older than the server cannot drop it by ticking a box.
 *
 * The group is named by the field's own label (`labelId`): the label's `for`
 * points at a group, which a label cannot name, so the reader would otherwise
 * meet three checkboxes with no question above them.
 */
function AllowedScopesChoice({
  idPrefix,
  labelId,
  value,
  onChange,
  ...props
}: {
  idPrefix: string
  labelId: string
  value: string[]
  onChange: (value: string[]) => void
} & Omit<React.ComponentProps<"div">, "onChange">) {
  const { t } = useTranslation()

  const hints: Record<OptionalScope, string> = {
    profile: t("applications.scopeProfileHint"),
    email: t("applications.scopeEmailHint"),
    phone: t("applications.scopePhoneHint"),
    "organizations.read": t("applications.scopeOrganizationsReadHint"),
  }

  const offered: readonly string[] = OPTIONAL_SCOPES
  const toggle = (scope: OptionalScope, checked: boolean) =>
    onChange([
      ...OPTIONAL_SCOPES.filter((name) =>
        name === scope ? checked : value.includes(name)
      ),
      ...value.filter((name) => !offered.includes(name)),
    ])

  return (
    <FieldGroup
      data-slot="checkbox-group"
      role="group"
      aria-labelledby={labelId}
      {...props}
    >
      {OPTIONAL_SCOPES.map((scope) => (
        <Field key={scope} orientation="horizontal">
          <Checkbox
            id={`${idPrefix}-${scope}`}
            checked={value.includes(scope)}
            onCheckedChange={(checked) => toggle(scope, checked === true)}
          />
          <FieldContent>
            <FieldLabel
              htmlFor={`${idPrefix}-${scope}`}
              className="font-normal"
            >
              {scope}
            </FieldLabel>
            <FieldDescription>{hints[scope]}</FieldDescription>
          </FieldContent>
        </Field>
      ))}
    </FieldGroup>
  )
}

// allowSelfRegistration is absent on purpose: nothing enforced it, so the
// toggle promised a per-application sign-up policy the server never had. The
// switch that works is Registration:AllowSelfRegistration in System settings.
type ToggleName = "requireTwoFactor" | "requireEmailVerification"

function useToggles(): { name: ToggleName; label: string; hint: string }[] {
  const { t } = useTranslation()
  return [
    {
      name: "requireTwoFactor",
      label: t("applications.requireTwoFactor"),
      hint: t("applications.requireTwoFactorHint"),
    },
    {
      name: "requireEmailVerification",
      label: t("applications.requireEmailVerification"),
      hint: t("applications.requireEmailVerificationHint"),
    },
  ]
}

/**
 * Preset choices for the two numeric session settings, so the common cases are
 * one click and nobody has to reason in raw minutes.
 *
 * Shared by the create and edit dialogs, which is the point: the two forms
 * previously duplicated every field definition and could drift apart.
 *
 * Bounds mirror the server. `SessionTimeoutMinutes` is `GreaterThan(0)`, so it
 * offers no "unlimited" choice — it would be rejected.
 * `ReauthenticationMaxAgeMinutes` is null-or-1..10080, so its "off" choice is
 * the empty string and its largest preset is exactly the 10080 cap.
 *
 * `MaxConcurrentSessions` used to be here too. It is not enforced anywhere —
 * the column is written and read and never consulted by a sign-in — so the
 * control was promising a limit that did not exist. The real one is
 * Session:MaxConcurrentSessions under System settings, and it applies per user
 * across every application. The column and its API field survive so no
 * integration breaks; the edit dialog round-trips the stored value untouched.
 */
/**
 * Session-timing bounds, declared once for the input attributes, the presets
 * and the line the user reads. `reauthMaxAge` has a real ceiling (7 days) that
 * until now only appeared as an `Input` attribute the browser enforced
 * silently — the operator met it by being refused.
 *
 * Only the create dialog states a default: the edit dialog shows the value
 * that was saved, and labelling that "the default" would invent one.
 */
const SESSION_TIMEOUT_MIN_MINUTES = 1
const DEFAULT_SESSION_TIMEOUT_MINUTES = 60
const REAUTH_MAX_AGE_MIN_MINUTES = 1
const REAUTH_MAX_AGE_MAX_MINUTES = 10080

function useSessionPresets() {
  const { t } = useTranslation()
  const minutes = (count: number) => t("common.minutesShort", { count })
  const hours = (count: number) => t("common.hoursShort", { count })
  const days = (count: number) => t("common.daysShort", { count })

  return {
    sessionTimeout: [
      { value: "15", label: minutes(15) },
      { value: "30", label: minutes(30) },
      { value: "60", label: hours(1) },
      { value: "480", label: hours(8) },
      { value: "1440", label: hours(24) },
    ],
    reauthMaxAge: [
      { value: "", label: t("common.off") },
      { value: "15", label: minutes(15) },
      { value: "60", label: hours(1) },
      { value: "1440", label: hours(24) },
      { value: "10080", label: days(7) },
    ],
  }
}

/** The codes the server answers about the resource address alone (OI-293 P1). */
const RESOURCE_URI_CODES: ReadonlySet<PublishedErrorCode> = new Set<PublishedErrorCode>([
  "Application.ResourceUriInvalid",
  "Application.ResourceUriInUse",
])

/**
 * What to show on the resource address field after a failed save, if anything.
 * Its format and its uniqueness are checked on the server only (OI-293 P1), so
 * a refusal of it belongs on the field: in the server's own sentence when it is
 * the only failure, else the generic field copy. Undefined when the field was
 * not refused.
 */
/**
 * Whether saving sets the resource address or changes it (OI-293 P5, C12): the save then ends every
 * session of the application (A9), so it is asked first. Clearing the address, or saving it as
 * stored, ends nothing and asks nothing. The server applies the same rule to the same trimmed value.
 */
function resourceAddressChanges(
  saved: string | undefined,
  stored: string | null | undefined
): boolean {
  const value = saved?.trim() ?? ""
  return value !== "" && value !== (stored ?? "")
}

function resourceUriError(error: unknown): string | undefined {
  const [only, ...others] = getErrorCodes(error)
  if (only && others.length === 0 && RESOURCE_URI_CODES.has(only)) {
    return getErrorMessage(error)
  }
  return getFieldErrors(error).resourceUri
}

/** Create dialog — full application configuration. */
export function ApplicationCreateDialog({
  open,
  onOpenChange,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
}) {
  const { t } = useTranslation()
  const queryClient = useQueryClient()
  const toggles = useToggles()
  const presets = useSessionPresets()
  // Both dialogs can be mounted at once, so radio ids must not collide.
  const dialogId = "application-create"

  const schema = z.object({
    code: z.string().min(1, t("validation.required")),
    name: z.string().min(1, t("validation.required")),
    description: z.string().optional(),
    baseUrl: z.string().optional(),
    initiateLoginUri: z.string().optional(),
    backchannelLogoutUri: z.string().optional(),
    resourceUri: z.string().optional(),
    logoUrl: z.string().optional(),
    logoUrlDark: z.string().optional(),
    contactEmail: z.string().optional(),
    accessMode: z.enum(["Everyone", "Restricted"]),
    requireTwoFactor: z.boolean(),
    requireEmailVerification: z.boolean(),
    sessionTimeoutMinutes: z.string().min(1, t("validation.required")),
    redirectUris: z.string().optional(),
    postLogoutRedirectUris: z.string().optional(),
    confidentialRedirectUris: z.string().optional(),
    reauthMaxAgeMinutes: z.string().optional(),
    allowedScopes: z.array(z.string()),
  })
  type Values = z.infer<typeof schema>

  const form = useForm<Values>({
    resolver: zodResolver(schema),
    defaultValues: {
      code: "",
      name: "",
      description: "",
      baseUrl: "",
      initiateLoginUri: "",
      backchannelLogoutUri: "",
      resourceUri: "",
      logoUrl: "",
      logoUrlDark: "",
      contactEmail: "",
      // Closed by default, matching the server. A new application admits nobody
      // until its owner invites people or opens it up — deliberately, since
      // born-open is the defect this whole field exists to fix.
      accessMode: "Restricted",
      requireTwoFactor: false,
      requireEmailVerification: false,
      sessionTimeoutMinutes: "60",
      redirectUris: "",
      postLogoutRedirectUris: "",
      confidentialRedirectUris: "",
      reauthMaxAgeMinutes: "",
      // None, matching the server: a new application is granted openid only
      // until an administrator ticks more.
      allowedScopes: [],
    },
  })

  React.useEffect(() => {
    if (open) form.reset()
  }, [open, form])

  const mutation = useMutation({
    mutationFn: async (values: Values) => {
      const { error } = await api.POST("/api/v1/Applications", {
        body: {
          code: values.code,
          name: values.name,
          description: emptyToNull(values.description),
          baseUrl: emptyToNull(values.baseUrl),
          initiateLoginUri: emptyToNull(values.initiateLoginUri),
          backchannelLogoutUri: emptyToNull(values.backchannelLogoutUri),
          resourceUri: emptyToNull(values.resourceUri),
          logoUrl: emptyToNull(values.logoUrl),
          logoUrlDark: emptyToNull(values.logoUrlDark),
          contactEmail: emptyToNull(values.contactEmail),
          accessMode: accessModeForWire(values.accessMode),
          // Not editable here either — nothing enforces it. The contract still
          // requires the field, so the column's own default goes on the wire.
          allowSelfRegistration: false,
          requireTwoFactor: values.requireTwoFactor,
          requireEmailVerification: values.requireEmailVerification,
          sessionTimeoutMinutes: Number(values.sessionTimeoutMinutes) || 60,
          // Not editable here — the control was removed because nothing
          // enforces this value. The contract still requires the field, and its
          // validator rejects 0, so the column's own default goes on the wire.
          maxConcurrentSessions: 5,
          redirectUris: toRedirectUriList(values.redirectUris),
          postLogoutRedirectUris: toRedirectUriList(values.postLogoutRedirectUris),
          confidentialRedirectUris: toRedirectUriList(
            values.confidentialRedirectUris,
          ),
          reauthenticationMaxAgeMinutes: emptyToNullNumber(
            values.reauthMaxAgeMinutes,
          ),
          allowedScopes: values.allowedScopes,
        },
      })
      if (error) throw error
    },
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ["applications"] })
      toast.success(t("applications.created"))
      onOpenChange(false)
    },
    onError: (error) => {
      const resourceUri = resourceUriError(error)
      if (resourceUri) {
        form.setError("resourceUri", { type: "server", message: resourceUri })
      }
      toast.error(getErrorMessage(error))
    },
  })

  return (
    <FormDialog
      open={open}
      onOpenChange={onOpenChange}
      form={form}
      title={t("applications.createTitle")}
      description={t("applications.subtitle")}
      formId="application-create-form"
      onSubmit={(values) => mutation.mutate(values)}
      submitLabel={t("common.create")}
      pending={mutation.isPending}
    >
      <FormField
        control={form.control}
        name="code"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("common.code")}</FormLabel>
            <FormControl>
              <Input placeholder="billing-portal" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>{t("applications.codeHint")}</FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="name"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("common.name")}</FormLabel>
            <FormControl>
              <Input placeholder={t("applications.namePlaceholder")} {...field} />
            </FormControl>
            <FormDescription>{t("applications.nameHint")}</FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="description"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("common.description")}</FormLabel>
            <FormControl>
              <Textarea rows={2} placeholder={t("applications.descriptionPlaceholder")} {...field} />
            </FormControl>
            <FormDescription>
              {t("applications.descriptionHint")}
            </FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="baseUrl"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.baseUrl")}</FormLabel>
            <FormControl>
              <Input placeholder="https://app.example.com" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>{t("applications.baseUrlHint")}</FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="initiateLoginUri"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.initiateLoginUri")}</FormLabel>
            <FormControl>
              <Input placeholder="https://app.example.com/login" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>{t("applications.initiateLoginUriHint")}</FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="logoUrl"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.logoUrl")}</FormLabel>
            <FormControl>
              <Input placeholder="https://cdn.example.com/logo.svg" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>{t("applications.logoUrlHint")}</FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="logoUrlDark"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.logoUrlDark")}</FormLabel>
            <FormControl>
              <Input placeholder="https://cdn.example.com/logo-dark.svg" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>{t("applications.logoUrlDarkHint")}</FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="contactEmail"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.contactEmail")}</FormLabel>
            <FormControl>
              <Input type="email" placeholder="support@example.com" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>
              {t("applications.contactEmailHint")}
            </FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="redirectUris"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.redirectUris")}</FormLabel>
            <FormControl>
              <Textarea rows={3} placeholder="https://app.example.com/callback" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>
              {t("applications.redirectUrisHint")}
            </FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="confidentialRedirectUris"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.confidentialRedirectUris")}</FormLabel>
            <FormControl>
              <Textarea rows={3} placeholder="https://app.example.com/bff/callback" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>
              {t("applications.confidentialRedirectUrisHint")}
            </FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="postLogoutRedirectUris"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.postLogoutRedirectUris")}</FormLabel>
            <FormControl>
              <Textarea rows={3} placeholder="https://app.example.com/signed-out" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>
              {t("applications.postLogoutRedirectUrisHint")}
            </FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="backchannelLogoutUri"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.backchannelLogoutUri")}</FormLabel>
            <FormControl>
              <Input placeholder="https://app.example.com/backchannel-logout" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>{t("applications.backchannelLogoutUriHint")}</FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="resourceUri"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.resourceUri")}</FormLabel>
            <FormControl>
              <Input placeholder="https://mcp.example.com/mcp" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>{t("applications.resourceUriHint")}</FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="allowedScopes"
        render={({ field }) => (
          <FormItem>
            <FormLabel id={`${dialogId}-scope-label`}>
              {t("applications.allowedScopes")}
            </FormLabel>
            <FormControl>
              <AllowedScopesChoice
                idPrefix={`${dialogId}-scope`}
                labelId={`${dialogId}-scope-label`}
                value={field.value}
                onChange={field.onChange}
              />
            </FormControl>
            {/* Two sentences, one description: what a scope is, then what it
                does NOT do — every access token already names the user, so an
                unticked email or profile box withholds nothing from the token. */}
            <FormDescription>
              {t("applications.allowedScopesHint")}{" "}
              {t("applications.allowedScopesTokenNote")}
            </FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="accessMode"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.accessMode")}</FormLabel>
            <FormControl>
              <AccessModeChoice
                idPrefix={`${dialogId}-access`}
                value={field.value}
                onChange={field.onChange}
              />
            </FormControl>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="sessionTimeoutMinutes"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.sessionTimeout")}</FormLabel>
            <FormControl>
              <PresetField
                presets={presets.sessionTimeout}
                value={field.value}
                onChange={field.onChange}
              >
                {({ value, onChange }) => (
                  <Input
                    type="number"
                    min={SESSION_TIMEOUT_MIN_MINUTES}
                    value={value}
                    onChange={(event) => onChange(event.target.value)}
                  />
                )}
              </PresetField>
            </FormControl>
            <FormDescription>
              {t("applications.sessionTimeoutHint")}
            </FormDescription>
            <FieldConstraints
              min={SESSION_TIMEOUT_MIN_MINUTES}
              defaultValue={DEFAULT_SESSION_TIMEOUT_MINUTES}
            />
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="reauthMaxAgeMinutes"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.reauthMaxAge")}</FormLabel>
            <FormControl>
              <PresetField
                presets={presets.reauthMaxAge}
                value={field.value ?? ""}
                onChange={field.onChange}
              >
                {({ value, onChange }) => (
                  <Input
                    type="number"
                    min={REAUTH_MAX_AGE_MIN_MINUTES}
                    max={REAUTH_MAX_AGE_MAX_MINUTES}
                    value={value}
                    onChange={(event) => onChange(event.target.value)}
                  />
                )}
              </PresetField>
            </FormControl>
            <FormDescription>
              {t("applications.reauthMaxAgeHint")}
            </FormDescription>
            {/* No default line: this field ships off, and "off" is the empty
                preset rather than a number to state. */}
            <FieldConstraints
              min={REAUTH_MAX_AGE_MIN_MINUTES}
              max={REAUTH_MAX_AGE_MAX_MINUTES}
            />
            <FormMessage />
          </FormItem>
        )}
      />
      {toggles.map((item) => (
        <FormField
          key={item.name}
          control={form.control}
          name={item.name}
          render={({ field }) => (
            <FormItem orientation="horizontal">
              <FieldContent>
                <FormLabel className="font-normal">{item.label}</FormLabel>
                <FormDescription>{item.hint}</FormDescription>
              </FieldContent>
              <FormControl>
                <Switch
                  checked={field.value}
                  onCheckedChange={field.onChange}
                />
              </FormControl>
            </FormItem>
          )}
        />
      ))}
    </FormDialog>
  )
}

/**
 * Edit dialog — a full update of the application's editable fields. `code` is
 * immutable and is not part of the update contract.
 */
export function ApplicationEditDialog({
  open,
  onOpenChange,
  application,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  application: Schemas["ApplicationDto"]
}) {
  const { t } = useTranslation()
  const queryClient = useQueryClient()
  const toggles = useToggles()
  const presets = useSessionPresets()
  const dialogId = "application-edit"
  // The values of a save that would end every session, held while the person is asked (C12).
  const [pendingSave, setPendingSave] = React.useState<Values | null>(null)

  const schema = z.object({
    name: z.string().min(1, t("validation.required")),
    description: z.string().optional(),
    baseUrl: z.string().optional(),
    initiateLoginUri: z.string().optional(),
    backchannelLogoutUri: z.string().optional(),
    resourceUri: z.string().optional(),
    logoUrl: z.string().optional(),
    logoUrlDark: z.string().optional(),
    contactEmail: z.string().optional(),
    accessMode: z.enum(["Everyone", "Restricted"]),
    requireTwoFactor: z.boolean(),
    requireEmailVerification: z.boolean(),
    sessionTimeoutMinutes: z.string().min(1, t("validation.required")),
    redirectUris: z.string().optional(),
    postLogoutRedirectUris: z.string().optional(),
    confidentialRedirectUris: z.string().optional(),
    reauthMaxAgeMinutes: z.string().optional(),
    allowedScopes: z.array(z.string()),
    allowOrganizationCreation: z.boolean(),
    organizationCreatorRoleId: z.string(),
    defaultMemberRoleId: z.string(),
  }).superRefine((values, ctx) => {
    // The server refuses it too (Application.OrganizationCreatorRoleInvalid);
    // saying so at the field saves a round trip and names the control.
    if (values.allowOrganizationCreation && roleOrNull(values.organizationCreatorRoleId) === null) {
      ctx.addIssue({
        code: "custom",
        path: ["organizationCreatorRoleId"],
        message: t("validation.required"),
      })
    }
  })
  type Values = z.infer<typeof schema>

  const form = useForm<Values>({
    resolver: zodResolver(schema),
    defaultValues: {
      name: "",
      description: "",
      baseUrl: "",
      initiateLoginUri: "",
      backchannelLogoutUri: "",
      resourceUri: "",
      logoUrl: "",
      logoUrlDark: "",
      contactEmail: "",
      accessMode: "Restricted",
      requireTwoFactor: false,
      requireEmailVerification: false,
      sessionTimeoutMinutes: "60",
      redirectUris: "",
      postLogoutRedirectUris: "",
      confidentialRedirectUris: "",
      reauthMaxAgeMinutes: "",
      allowedScopes: [],
      allowOrganizationCreation: false,
      organizationCreatorRoleId: NO_ROLE,
      defaultMemberRoleId: NO_ROLE,
    },
  })
  // The default role's hint says when it is given, which depends on the mode chosen above it.
  const openToEveryone =
    useWatch({ control: form.control, name: "accessMode" }) === "Everyone"

  // This application's roles, for the creator role. Same key as the access
  // dialog and the detail page's roles tab, so it is usually a cache hit.
  const rolesQuery = useQuery({
    queryKey: ["applications", application.id, "roles"],
    enabled: open && Boolean(application.id),
    queryFn: () =>
      unwrap(
        api.GET("/api/v1/Applications/{id}/roles", {
          params: { path: { id: application.id as string } },
        })
      ),
  })
  /**
   * The form submits a full replacement, so it may only be seeded from a
   * complete application. A row from the applications list is not one: the
   * paged query reads neither the redirect-URI allowlist nor the step-up
   * threshold, and its allowed scopes are always empty, so seeding from it and
   * saving would send all three back empty and silently wipe them — an
   * application would stop accepting its own OAuth callbacks, or lose the
   * scopes it was allowed, because someone renamed it from the list.
   *
   * Same query key as the detail page, so opening it from there is a cache hit.
   */
  const detailQuery = useQuery({
    queryKey: ["applications", application.id],
    enabled: open && Boolean(application.id),
    queryFn: () =>
      unwrap(
        api.GET("/api/v1/Applications/{id}", {
          params: { path: { id: application.id as string } },
        })
      ),
  })
  const detail = detailQuery.data

  // How many of the application's recent users already have an authenticator
  // app (S23): shown under the two-factor switch, and named by the confirmation
  // that switches it on. Same "applications" prefix, so a save refreshes it.
  const readinessQuery = useQuery({
    queryKey: ["applications", application.id, "mfa-readiness"],
    enabled: open && Boolean(application.id),
    queryFn: () =>
      unwrap(
        api.GET("/api/v1/Applications/{id}/mfa-readiness", {
          params: { path: { id: application.id as string } },
        })
      ),
  })
  const readiness = readinessQuery.data
    ? {
        days: toNumber(readinessQuery.data.windowDays),
        active: toNumber(readinessQuery.data.activeUsers),
        without: toNumber(readinessQuery.data.withoutQualifyingFactor),
      }
    : null
  const [confirmRequireOpen, setConfirmRequireOpen] = React.useState(false)

  // Active roles, plus the stored one whatever its state: a Select whose value
  // matches no item reports "" as a change, which would silently replace the
  // stored role. An inactive or deleted one is shown as such: the server
  // refuses to keep creation on with it, and gives nobody a default role that
  // is not usable.
  const selectableRoles = (storedRoleId: string | null) => {
    const roles = (rolesQuery.data ?? [])
      .filter((role) => role.isActive || role.id === storedRoleId)
      .map((role) => ({
        id: role.id as string,
        name: role.isActive
          ? role.name
          : `${role.name} (${t("common.inactive")})`,
      }))
    if (
      storedRoleId &&
      rolesQuery.data &&
      !roles.some((role) => role.id === storedRoleId)
    ) {
      roles.push({ id: storedRoleId, name: t("common.unknown") })
    }
    return roles
  }
  const creatorRoles = selectableRoles(
    detail?.organizationCreatorRoleId ?? null
  )
  const defaultMemberRoles = selectableRoles(
    detail?.defaultMemberRoleId ?? null
  )

  // Seeded once per opening: a background refetch must not overwrite edits in
  // progress. And only once the roles are here too: the creator-role Select
  // renders with the form, and a stored role that is not yet an item would be
  // reported back as "" (cleared), so seeding on the detail alone could block
  // every save, or silently drop the role. Until both have loaded the fields
  // stay hidden and Save stays disabled.
  const seeded = React.useRef(false)
  const rolesLoaded = Boolean(rolesQuery.data)
  React.useEffect(() => {
    if (!open) {
      seeded.current = false
      return
    }
    if (seeded.current || !detail || !rolesLoaded) return
    seeded.current = true
    form.reset({
      name: detail.name ?? "",
      description: detail.description ?? "",
      baseUrl: detail.baseUrl ?? "",
      initiateLoginUri: detail.initiateLoginUri ?? "",
      backchannelLogoutUri: detail.backchannelLogoutUri ?? "",
      resourceUri: detail.resourceUri ?? "",
      logoUrl: detail.logoUrl ?? "",
      logoUrlDark: detail.logoUrlDark ?? "",
      contactEmail: detail.contactEmail ?? "",
      accessMode: accessMode(detail.accessMode),
      requireTwoFactor: detail.requireTwoFactor ?? false,
      requireEmailVerification: detail.requireEmailVerification ?? false,
      sessionTimeoutMinutes: String(detail.sessionTimeoutMinutes ?? 60),
      redirectUris: (detail.redirectUris ?? []).join("\n"),
      postLogoutRedirectUris: (detail.postLogoutRedirectUris ?? []).join("\n"),
      confidentialRedirectUris: (detail.confidentialRedirectUris ?? []).join("\n"),
      reauthMaxAgeMinutes:
        detail.reauthenticationMaxAgeMinutes != null
          ? String(detail.reauthenticationMaxAgeMinutes)
          : "",
      allowedScopes: detail.allowedScopes ?? [],
      allowOrganizationCreation: detail.allowOrganizationCreation ?? false,
      organizationCreatorRoleId:
        detail.organizationCreatorRoleId ?? NO_ROLE,
      defaultMemberRoleId: detail.defaultMemberRoleId ?? NO_ROLE,
    })
  }, [open, detail, rolesLoaded, form])

  const mutation = useMutation({
    mutationFn: async (values: Values) => {
      const { error } = await api.PUT("/api/v1/Applications/{id}", {
        params: { path: { id: application.id as string } },
        body: {
          name: values.name,
          description: emptyToNull(values.description),
          baseUrl: emptyToNull(values.baseUrl),
          // Null on the wire means "leave it", like the dark-mode logo below,
          // so an emptied field goes out as "", which removes it.
          initiateLoginUri: values.initiateLoginUri?.trim() ?? "",
          // The same rule: "" removes the address, and the application is told nothing more.
          backchannelLogoutUri: values.backchannelLogoutUri?.trim() ?? "",
          // The same rule for the resource address (OI-293 P1): "" removes it, and sign-in
          // no longer has to name it.
          resourceUri: values.resourceUri?.trim() ?? "",
          logoUrl: emptyToNull(values.logoUrl),
          // The API reads null as "leave it" (clients older than the field
          // must not strip it), so an emptied field goes out as "", which
          // removes the dark-mode logo.
          logoUrlDark: values.logoUrlDark?.trim() ?? "",
          contactEmail: emptyToNull(values.contactEmail),
          accessMode: accessModeForWire(values.accessMode),
          // Not editable here either, and the same replacement rule applies:
          // the stored flag is sent back untouched so a save cannot change a
          // value the operator was never shown.
          allowSelfRegistration: detail?.allowSelfRegistration ?? false,
          requireTwoFactor: values.requireTwoFactor,
          requireEmailVerification: values.requireEmailVerification,
          sessionTimeoutMinutes: Number(values.sessionTimeoutMinutes) || 60,
          // Not editable here — the control was removed because nothing
          // enforces this value. The PUT is a full replacement, though, so the
          // stored number has to be sent back or every save would silently
          // reset it to the contract's default of 5.
          maxConcurrentSessions: detail?.maxConcurrentSessions ?? 5,
          redirectUris: toRedirectUriList(values.redirectUris),
          postLogoutRedirectUris: toRedirectUriList(values.postLogoutRedirectUris),
          confidentialRedirectUris: toRedirectUriList(
            values.confidentialRedirectUris,
          ),
          reauthenticationMaxAgeMinutes: emptyToNullNumber(
            values.reauthMaxAgeMinutes,
          ),
          // Always the full list the form shows: [] clears the application
          // back to openid only, which is what unticking every box means.
          allowedScopes: values.allowedScopes,
          // Sent only when the pair changed, otherwise null ("unchanged"): a
          // rename must not re-submit, and so re-check, settings it never
          // touched. "No role" is the empty id, which clears it.
          ...organizationCreationBody(values, detail),
          // The same rule for the default role for new members (OI-293 P3).
          ...defaultMemberRoleBody(
            values.defaultMemberRoleId,
            detail?.defaultMemberRoleId
          ),
        },
      })
      if (error) throw error
    },
    onSuccess: () => {
      void queryClient.invalidateQueries({ queryKey: ["applications"] })
      toast.success(t("applications.updated"))
      onOpenChange(false)
    },
    onError: (error) => {
      const resourceUri = resourceUriError(error)
      if (resourceUri) {
        form.setError("resourceUri", { type: "server", message: resourceUri })
      }
      toast.error(getErrorMessage(error))
    },
  })

  return (
    <FormDialog
      open={open}
      onOpenChange={onOpenChange}
      form={form}
      title={t("applications.editTitle")}
      description={
        rolesQuery.isError ? (
          <>
            {application.name}{" "}
            <span role="alert" className="text-destructive">
              {getErrorMessage(rolesQuery.error)}
            </span>
          </>
        ) : (
          application.name
        )
      }
      formId="application-edit-form"
      onSubmit={(values) =>
        resourceAddressChanges(values.resourceUri, detail?.resourceUri)
          ? setPendingSave(values)
          : mutation.mutate(values)
      }
      submitLabel={t("common.save")}
      pending={mutation.isPending}
      loading={!detail || !rolesLoaded}
    >
      <FormField
        control={form.control}
        name="name"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("common.name")}</FormLabel>
            <FormControl>
              <Input placeholder={t("applications.namePlaceholder")} {...field} />
            </FormControl>
            <FormDescription>{t("applications.nameHint")}</FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="description"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("common.description")}</FormLabel>
            <FormControl>
              <Textarea rows={2} placeholder={t("applications.descriptionPlaceholder")} {...field} />
            </FormControl>
            <FormDescription>
              {t("applications.descriptionHint")}
            </FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="baseUrl"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.baseUrl")}</FormLabel>
            <FormControl>
              <Input placeholder="https://app.example.com" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>{t("applications.baseUrlHint")}</FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="initiateLoginUri"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.initiateLoginUri")}</FormLabel>
            <FormControl>
              <Input placeholder="https://app.example.com/login" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>{t("applications.initiateLoginUriHint")}</FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="logoUrl"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.logoUrl")}</FormLabel>
            <FormControl>
              <Input placeholder="https://cdn.example.com/logo.svg" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>{t("applications.logoUrlHint")}</FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="logoUrlDark"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.logoUrlDark")}</FormLabel>
            <FormControl>
              <Input placeholder="https://cdn.example.com/logo-dark.svg" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>{t("applications.logoUrlDarkHint")}</FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="contactEmail"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.contactEmail")}</FormLabel>
            <FormControl>
              <Input type="email" placeholder="support@example.com" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>
              {t("applications.contactEmailHint")}
            </FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="redirectUris"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.redirectUris")}</FormLabel>
            <FormControl>
              <Textarea rows={3} placeholder="https://app.example.com/callback" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>
              {t("applications.redirectUrisHint")}
            </FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="confidentialRedirectUris"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.confidentialRedirectUris")}</FormLabel>
            <FormControl>
              <Textarea rows={3} placeholder="https://app.example.com/bff/callback" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>
              {t("applications.confidentialRedirectUrisHint")}
            </FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="postLogoutRedirectUris"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.postLogoutRedirectUris")}</FormLabel>
            <FormControl>
              <Textarea rows={3} placeholder="https://app.example.com/signed-out" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>
              {t("applications.postLogoutRedirectUrisHint")}
            </FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="backchannelLogoutUri"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.backchannelLogoutUri")}</FormLabel>
            <FormControl>
              <Input placeholder="https://app.example.com/backchannel-logout" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>{t("applications.backchannelLogoutUriHint")}</FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="resourceUri"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.resourceUri")}</FormLabel>
            <FormControl>
              <Input placeholder="https://mcp.example.com/mcp" dir="ltr" {...field} />
            </FormControl>
            <FormDescription>{t("applications.resourceUriHint")}</FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="allowedScopes"
        render={({ field }) => (
          <FormItem>
            <FormLabel id={`${dialogId}-scope-label`}>
              {t("applications.allowedScopes")}
            </FormLabel>
            <FormControl>
              <AllowedScopesChoice
                idPrefix={`${dialogId}-scope`}
                labelId={`${dialogId}-scope-label`}
                value={field.value}
                onChange={field.onChange}
              />
            </FormControl>
            {/* Two sentences, one description: what a scope is, then what it
                does NOT do — every access token already names the user, so an
                unticked email or profile box withholds nothing from the token. */}
            <FormDescription>
              {t("applications.allowedScopesHint")}{" "}
              {t("applications.allowedScopesTokenNote")}
            </FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="accessMode"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.accessMode")}</FormLabel>
            <FormControl>
              <AccessModeChoice
                idPrefix={`${dialogId}-access`}
                value={field.value}
                onChange={field.onChange}
              />
            </FormControl>
            <FormMessage />
          </FormItem>
        )}
      />
      {/* Organization creation (OI-63): in the edit dialog only, because the
          creator role is one of this application's roles and none exists
          before the application does. */}
      <FormField
        control={form.control}
        name="allowOrganizationCreation"
        render={({ field }) => (
          <FormItem orientation="horizontal">
            <FieldContent>
              <FormLabel className="font-normal">
                {t("applications.allowOrganizationCreation")}
              </FormLabel>
              <FormDescription>
                {t("applications.allowOrganizationCreationHint")}
              </FormDescription>
            </FieldContent>
            <FormControl>
              <Switch checked={field.value} onCheckedChange={field.onChange} />
            </FormControl>
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="organizationCreatorRoleId"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.organizationCreatorRole")}</FormLabel>
            {/* Remounted, not updated, when the seed replaces "no role" with
                the stored role: a Radix Select whose value changes before
                that item has registered reports "" back, which would clear
                the stored role. Created with the value, it does not. */}
            <Select
              key={field.value === NO_ROLE ? "no-role" : "role"}
              value={field.value}
              onValueChange={field.onChange}
            >
              <FormControl>
                <SelectTrigger className="w-full">
                  <SelectValue
                    placeholder={t(
                      "applications.organizationCreatorRolePlaceholder"
                    )}
                  />
                </SelectTrigger>
              </FormControl>
              <SelectContent>
                <SelectGroup>
                  <SelectItem value={NO_ROLE}>
                    {t("common.none")}
                  </SelectItem>
                  {creatorRoles.map((role) => (
                    <SelectItem key={role.id} value={role.id as string}>
                      {role.name}
                    </SelectItem>
                  ))}
                </SelectGroup>
              </SelectContent>
            </Select>
            <FormDescription>
              {t("applications.organizationCreatorRoleHint")}
            </FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      {/* The default role for new members (OI-293 P3): in the edit dialog only,
          for the same reason as the creator role. Usable while the application
          is restricted too, so it can be prepared before the application opens;
          the hint then says it is given only while it is open to everyone. */}
      <FormField
        control={form.control}
        name="defaultMemberRoleId"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.defaultMemberRole")}</FormLabel>
            {/* Remounted when the seed replaces "no role", as the creator role is. */}
            <Select
              key={field.value === NO_ROLE ? "no-role" : "role"}
              value={field.value}
              onValueChange={field.onChange}
            >
              <FormControl>
                <SelectTrigger className="w-full">
                  <SelectValue />
                </SelectTrigger>
              </FormControl>
              <SelectContent>
                <SelectGroup>
                  <SelectItem value={NO_ROLE}>{t("common.none")}</SelectItem>
                  {defaultMemberRoles.map((role) => (
                    <SelectItem key={role.id} value={role.id}>
                      {role.name}
                    </SelectItem>
                  ))}
                </SelectGroup>
              </SelectContent>
            </Select>
            <FormDescription>
              {openToEveryone
                ? t("applications.defaultMemberRoleHint")
                : t("applications.defaultMemberRoleHintRestricted")}
            </FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="sessionTimeoutMinutes"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.sessionTimeout")}</FormLabel>
            <FormControl>
              <PresetField
                presets={presets.sessionTimeout}
                value={field.value}
                onChange={field.onChange}
              >
                {({ value, onChange }) => (
                  <Input
                    type="number"
                    min={SESSION_TIMEOUT_MIN_MINUTES}
                    value={value}
                    onChange={(event) => onChange(event.target.value)}
                  />
                )}
              </PresetField>
            </FormControl>
            <FormDescription>
              {t("applications.sessionTimeoutHint")}
            </FormDescription>
            <FieldConstraints
              min={SESSION_TIMEOUT_MIN_MINUTES}
              defaultValue={DEFAULT_SESSION_TIMEOUT_MINUTES}
            />
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="reauthMaxAgeMinutes"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.reauthMaxAge")}</FormLabel>
            <FormControl>
              <PresetField
                presets={presets.reauthMaxAge}
                value={field.value ?? ""}
                onChange={field.onChange}
              >
                {({ value, onChange }) => (
                  <Input
                    type="number"
                    min={REAUTH_MAX_AGE_MIN_MINUTES}
                    max={REAUTH_MAX_AGE_MAX_MINUTES}
                    value={value}
                    onChange={(event) => onChange(event.target.value)}
                  />
                )}
              </PresetField>
            </FormControl>
            <FormDescription>
              {t("applications.reauthMaxAgeHint")}
            </FormDescription>
            {/* No default line: this field ships off, and "off" is the empty
                preset rather than a number to state. */}
            <FieldConstraints
              min={REAUTH_MAX_AGE_MIN_MINUTES}
              max={REAUTH_MAX_AGE_MAX_MINUTES}
            />
            <FormMessage />
          </FormItem>
        )}
      />
      {toggles.map((item) => (
        <FormField
          key={item.name}
          control={form.control}
          name={item.name}
          render={({ field }) => (
            <FormItem orientation="horizontal">
              <FieldContent>
                <FormLabel className="font-normal">{item.label}</FormLabel>
                <FormDescription>{item.hint}</FormDescription>
                {item.name === "requireTwoFactor" && readiness ? (
                  <FormDescription>
                    {t("applications.mfaReadiness", readiness)}
                  </FormDescription>
                ) : null}
              </FieldContent>
              <FormControl>
                <Switch
                  checked={field.value}
                  onCheckedChange={(checked) =>
                    // Switching the requirement on, where it was off, names
                    // who it would stop first. Off, and back on to what was
                    // saved, change nobody's sign-in and ask nothing.
                    item.name === "requireTwoFactor" &&
                    checked &&
                    !detail?.requireTwoFactor
                      ? setConfirmRequireOpen(true)
                      : field.onChange(checked)
                  }
                />
              </FormControl>
            </FormItem>
          )}
        />
      ))}
      <ConfirmDialog
        open={confirmRequireOpen}
        onOpenChange={setConfirmRequireOpen}
        title={t("applications.mfaRequireConfirmTitle", {
          name: application.name,
        })}
        description={
          readiness
            ? t("applications.mfaRequireConfirmBody", readiness)
            : t("applications.mfaRequireConfirmBodyNoCount")
        }
        confirmLabel={t("applications.mfaRequireConfirmAction")}
        onConfirm={() => {
          form.setValue("requireTwoFactor", true, { shouldDirty: true })
          setConfirmRequireOpen(false)
        }}
      />
      <ConfirmDialog
        open={pendingSave !== null}
        onOpenChange={(next) => {
          if (!next) setPendingSave(null)
        }}
        title={t("applications.resourceUriConfirmTitle", {
          name: application.name,
        })}
        description={t("applications.resourceUriConfirmBody")}
        confirmLabel={t("applications.resourceUriConfirmAction")}
        onConfirm={() => {
          // Cancel sends nothing; only this answer saves what the person submitted.
          if (pendingSave) mutation.mutate(pendingSave)
          setPendingSave(null)
        }}
      />
    </FormDialog>
  )
}

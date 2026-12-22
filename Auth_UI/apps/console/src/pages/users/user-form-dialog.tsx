import { zodResolver } from "@hookform/resolvers/zod"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { ChevronDown, CircleAlert, RotateCw } from "lucide-react"
import * as React from "react"
import { flushSync } from "react-dom"
import { useForm } from "react-hook-form"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"
import { z } from "zod"

import { Alert, AlertDescription, AlertTitle } from "@authsystem/ui/alert"
import { Button } from "@authsystem/ui/button"
import { Checkbox } from "@authsystem/ui/checkbox"
import {
  Collapsible,
  CollapsibleContent,
  CollapsibleTrigger,
} from "@authsystem/ui/collapsible"
import { FormDialog } from "@authsystem/ui/common/form-dialog"
import { LanguageSelect } from "@authsystem/ui/common/language-select"
import { SearchableSelect } from "@authsystem/ui/common/searchable-select"
import { SecretRevealDialog } from "@authsystem/ui/common/secret-reveal-dialog"
import { TimeZoneSelect } from "@authsystem/ui/common/timezone-select"
import { FieldContent, FieldGroup } from "@authsystem/ui/field"
import {
  FormControl,
  FormDescription,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@authsystem/ui/form"
import { Input } from "@authsystem/ui/input"
import { Spinner } from "@authsystem/ui/spinner"
import { ToggleGroup, ToggleGroupItem } from "@authsystem/ui/toggle-group"
import { api } from "@authsystem/api/client"
import {
  getErrorFeedback,
  getErrorMessage,
  getFieldErrors,
  needsRecentProof,
  type ApiErrorFeedback,
} from "@authsystem/api/errors"
import { generatePassword } from "@authsystem/api/password-generator"
import { unwrap } from "@authsystem/api/helpers"
import { usePasswordPolicy } from "@authsystem/api/password-policy"
import type { Schemas } from "@authsystem/api/types"
import { PasswordField } from "@authsystem/auth/password-field"
import { useRecentProof } from "@authsystem/auth/recent-proof"
import {
  applyPasswordServerErrors,
  passwordIssue,
} from "@authsystem/auth/password-rules"

import {
  ACCOUNT_TYPE_CODES,
  ACCOUNT_TYPES,
  type AccountTypeKey,
} from "./account-type"

const EMAIL_RE = /^[^\s@]+@[^\s@]+\.[^\s@]+$/

function emptyToNull(value: string | undefined): string | null {
  return value && value.trim().length > 0 ? value : null
}

function isDetailField(name: string): boolean {
  return (DETAIL_FIELDS as readonly string[]).includes(name)
}

interface CreatedAccount {
  email: string
  password: string
  /**
   * The change at first sign-in was asked for and the response does not
   * report it: an API from before `requirePasswordChange` skips the member.
   */
  changeNotRecorded: boolean
  /** Why the role chosen with the account was not assigned; null when it was, or none was. */
  roleProblem: string | null
  /**
   * Assigns that role once the password was handed over, when it needs a recent proof: the
   * window that asks for it may end in a sign-out, which would lose the password.
   */
  assignRole: (() => Promise<void>) | null
}

/**
 * The fields few accounts need at creation. Folded away there, so what has to be
 * filled in is what is on screen; an edit is about exactly these, and shows them.
 */
const DETAIL_FIELDS = ["phoneNumber", "preferredLanguage", "timeZone"] as const

export function UserFormDialog(props: {
  open: boolean
  onOpenChange: (open: boolean) => void
  user?: Schemas["UserDto"]
  /** What a new account starts as: the tab the page shows, so it appears where it was made. */
  defaultAccountType?: AccountTypeKey
  /** Offers a role to assign with a new account; for a viewer who may assign roles. */
  canAssignRole?: boolean
}) {
  const { t } = useTranslation()
  // The password of the account just created, shown once and then dropped.
  // It lives here, outside the form, so closing the form cannot lose it.
  const [created, setCreated] = React.useState<CreatedAccount | null>(null)

  return (
    <>
      <UserForm {...props} onCreated={setCreated} />
      {created ? (
        <SecretRevealDialog
          open
          onOpenChange={(nextOpen) => {
            if (nextOpen) return
            setCreated(null)
            void created.assignRole?.()
          }}
          title={t("users.created")}
          description={[
            t("users.createdPasswordDescription", { email: created.email }),
            created.changeNotRecorded
              ? t("users.passwordChangeNotRecorded")
              : null,
            created.roleProblem,
          ]
            .filter(Boolean)
            .join(" ")}
          value={created.password}
        />
      ) : null}
    </>
  )
}

function UserForm({
  open,
  onOpenChange,
  user,
  defaultAccountType = "team",
  canAssignRole = false,
  onCreated,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  user?: Schemas["UserDto"]
  defaultAccountType?: AccountTypeKey
  canAssignRole?: boolean
  onCreated: (account: CreatedAccount) => void
}) {
  const { t } = useTranslation()
  const queryClient = useQueryClient()
  const withRecentProof = useRecentProof()
  const isEdit = Boolean(user)
  const { policy } = usePasswordPolicy()
  const [detailsOpen, setDetailsOpen] = React.useState(false)

  const offersRole = !isEdit && canAssignRole
  const rolesQuery = useQuery({
    queryKey: ["roles", "all"],
    enabled: open && offersRole,
    queryFn: () => unwrap(api.GET("/api/v1/Roles", { params: { query: {} } })),
  })
  // Only what the server says this administrator may assign; absent (an older
  // API) keeps every role, as on the user's page.
  const roles = (rolesQuery.data ?? []).filter(
    (role) => Boolean(role.id) && role.canGrant !== false
  )

  const schema = React.useMemo(
    () =>
      z
        .object({
          email: z.string().optional(),
          password: z.string().optional(),
          // Required when an administrator creates an account; an edit may
          // leave them empty, as an account created without a name has them
          // (OI-215).
          firstName: z.string(),
          lastName: z.string(),
          phoneNumber: z.string().optional(),
          preferredLanguage: z.string().optional(),
          timeZone: z.string().optional(),
          requirePasswordChange: z.boolean(),
          accountType: z.enum(ACCOUNT_TYPES),
          roleId: z.string().optional(),
        })
        .superRefine((values, ctx) => {
          if (!isEdit) {
            for (const path of ["firstName", "lastName"] as const) {
              if (values[path].length === 0) {
                ctx.addIssue({
                  code: "custom",
                  path: [path],
                  message: t("validation.required"),
                })
              }
            }
            if (!values.email || !EMAIL_RE.test(values.email)) {
              ctx.addIssue({
                code: "custom",
                path: ["email"],
                message: t("validation.email"),
              })
            }
            const passwordMessage = passwordIssue(values.password ?? "", policy)
            if (passwordMessage) {
              ctx.addIssue({
                code: "custom",
                path: ["password"],
                message: passwordMessage,
              })
            }
          }
        }),
    [isEdit, policy, t]
  )

  type Values = z.infer<typeof schema>
  type FormFailure = { feedback: ApiErrorFeedback; values: Values }

  const form = useForm<Values>({
    resolver: zodResolver(schema),
    defaultValues: {
      email: "",
      password: "",
      firstName: "",
      lastName: "",
      phoneNumber: "",
      preferredLanguage: "",
      timeZone: "",
      requirePasswordChange: true,
      accountType: defaultAccountType,
      roleId: "",
    },
  })
  const [formFailure, setFormFailure] = React.useState<FormFailure | null>(null)

  // Reset the form when opening for a different record. A new account starts
  // with a generated password, so the easy path is one NIST SP 800-63B-4
  // §3.1.1.1 accepts (a password the owner chooses, or one assigned at
  // random); the administrator can still replace it. The policy is not read
  // here: its arrival must not reset what was typed. The effect below fits
  // the prefill to it.
  React.useEffect(() => {
    if (!open) return
    form.reset({
      email: user?.email ?? "",
      password: user ? "" : generatePassword(),
      firstName: user?.firstName ?? "",
      lastName: user?.lastName ?? "",
      phoneNumber: user?.phoneNumber ?? "",
      preferredLanguage: user?.preferredLanguage ?? "",
      timeZone: user?.timeZone ?? "",
      requirePasswordChange: true,
      accountType: defaultAccountType,
      roleId: "",
    })
  }, [open, user, defaultAccountType, form])

  // A minimum above the generator's twenty, known at opening or arriving
  // after it, lengthens a prefill nobody has touched; a typed password is
  // left alone.
  React.useEffect(() => {
    if (!open || user || !policy) return
    if (form.getFieldState("password").isDirty) return
    if ((form.getValues("password") ?? "").length >= policy.minimumLength) return
    form.setValue("password", generatePassword(policy))
  }, [open, user, policy, form])

  /**
   * The role is assigned after the account exists, by the same request the user
   * page sends. A refusal must not read as "the account was not created", or it
   * is created again: it comes back as a sentence for the dialog that shows the
   * password. One that needs a recent proof waits until that dialog is closed.
   */
  const assignFirstRole = async (
    userId: string | undefined,
    roleId: string | undefined
  ): Promise<Pick<CreatedAccount, "roleProblem" | "assignRole">> => {
    if (!userId || !roleId) return { roleProblem: null, assignRole: null }
    const role = roles.find((candidate) => candidate.id === roleId)?.name ?? ""
    const problem = (error: unknown) =>
      t("users.initialRoleNotAssigned", {
        role,
        reason: getErrorMessage(error),
      })
    const send = async () => {
      const { error } = await api.POST("/api/v1/Users/{id}/roles", {
        params: { path: { id: userId } },
        body: { roleId, expiresAt: null },
      })
      if (error) throw error
    }
    try {
      await send()
      return { roleProblem: null, assignRole: null }
    } catch (error) {
      if (!needsRecentProof(error))
        return { roleProblem: problem(error), assignRole: null }
      return {
        roleProblem: t("users.initialRoleNeedsProof", { role }),
        assignRole: async () => {
          try {
            await withRecentProof(send)
            void queryClient.invalidateQueries({ queryKey: ["users"] })
            void queryClient.invalidateQueries({
              queryKey: ["role-users", roleId],
            })
            toast.success(t("common.changesSaved"))
          } catch (refusal) {
            toast.error(problem(refusal))
          }
        },
      }
    }
  }

  const mutation = useMutation({
    mutationFn: async (values: Values) => {
      if (isEdit && user?.id) {
        const { error } = await api.PUT("/api/v1/Users/{id}", {
          params: { path: { id: user.id } },
          body: {
            firstName: values.firstName,
            lastName: values.lastName,
            phoneNumber: emptyToNull(values.phoneNumber),
            preferredLanguage: emptyToNull(values.preferredLanguage),
            timeZone: emptyToNull(values.timeZone),
          },
        })
        if (error) throw error
        return
      }
      const { data, error } = await api.POST("/api/v1/Users", {
        body: {
          email: values.email ?? "",
          password: values.password ?? "",
          firstName: values.firstName,
          lastName: values.lastName,
          phoneNumber: emptyToNull(values.phoneNumber),
          preferredLanguage: emptyToNull(values.preferredLanguage),
          timeZone: emptyToNull(values.timeZone),
          requirePasswordChange: values.requirePasswordChange,
          accountType: ACCOUNT_TYPE_CODES[values.accountType],
        },
      })
      if (error) throw error
      return {
        account: data,
        ...(await assignFirstRole(data?.id, values.roleId)),
      }
    },
    // Gone from the mutation cache as soon as nothing observes it: its
    // variables hold the new account's password (see onSuccess).
    gcTime: 0,
    onSuccess: (data, values) => {
      void queryClient.invalidateQueries({ queryKey: ["users"] })
      if (values.roleId) {
        void queryClient.invalidateQueries({
          queryKey: ["role-users", values.roleId],
        })
      }
      setFormFailure(null)
      setDetailsOpen(false)
      onOpenChange(false)
      if (isEdit) {
        toast.success(t("users.updated"))
        return
      }
      // The administrator hands this password over, generated or typed, so
      // it is shown once; its dialog's title says the account was created.
      // An API older than requirePasswordChange skips the member and answers
      // false: the box was ticked and nothing was recorded, so say so.
      onCreated({
        email: values.email ?? "",
        password: values.password ?? "",
        changeNotRecorded:
          values.requirePasswordChange &&
          data?.account?.mustChangePassword !== true,
        roleProblem: data?.roleProblem ?? null,
        assignRole: data?.assignRole ?? null,
      })
      // "Shown once": from here the reveal dialog holds the only copy.
      form.setValue("password", "")
      mutation.reset()
    },
    onError: (error, values) => {
      // A refused password is a domain rule, not a field name, so
      // getFieldErrors below would never place it; put every reason under the
      // control instead of one sentence in the alert.
      if (!isEdit && applyPasswordServerErrors(form, "password", error)) {
        setFormFailure(null)
        return
      }
      const fieldErrors = getFieldErrors(error)
      const availableFields: ReadonlyArray<keyof Values> = isEdit
        ? [
            "firstName",
            "lastName",
            "phoneNumber",
            "preferredLanguage",
            "timeZone",
          ]
        : [
            "email",
            "password",
            "firstName",
            "lastName",
            "phoneNumber",
            "preferredLanguage",
            "timeZone",
          ]
      const invalidFields = availableFields.filter(
        (field) => fieldErrors[field]
      )

      if (invalidFields.length > 0) {
        setFormFailure(null)
        // A folded field cannot show its error or take the focus.
        if (invalidFields.some((field) => isDetailField(field))) {
          flushSync(() => setDetailsOpen(true))
        }
        for (const field of invalidFields) {
          form.setError(field, { type: "server", message: fieldErrors[field] })
        }
        form.setFocus(invalidFields[0])
        return
      }

      setFormFailure({ feedback: getErrorFeedback(error), values })
    },
  })

  const handleOpenChange = (nextOpen: boolean) => {
    if (!nextOpen) {
      setFormFailure(null)
      setDetailsOpen(false)
    }
    onOpenChange(nextOpen)
  }

  const details = (
    <>
      <FormField
        control={form.control}
        name="phoneNumber"
        render={({ field, fieldState }) => (
          <FormItem data-invalid={fieldState.invalid}>
            <FormLabel>{t("users.phoneNumber")}</FormLabel>
            <FormControl>
              <Input placeholder="+966 50 000 0000" dir="ltr" {...field} />
            </FormControl>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="preferredLanguage"
        render={({ field, fieldState }) => (
          <FormItem data-invalid={fieldState.invalid}>
            <FormLabel>{t("users.preferredLanguage")}</FormLabel>
            <FormControl>
              <LanguageSelect
                value={field.value}
                onChange={field.onChange}
                className="w-full"
              />
            </FormControl>
            <FormMessage />
          </FormItem>
        )}
      />
      <FormField
        control={form.control}
        name="timeZone"
        render={({ field, fieldState }) => (
          <FormItem data-invalid={fieldState.invalid}>
            <FormLabel>{t("users.timeZone")}</FormLabel>
            <FormControl>
              <TimeZoneSelect value={field.value} onChange={field.onChange} />
            </FormControl>
            <FormMessage />
          </FormItem>
        )}
      />
    </>
  )

  return (
    <FormDialog
      open={open}
      onOpenChange={handleOpenChange}
      form={form}
      title={isEdit ? t("users.editTitle") : t("users.createTitle")}
      description={isEdit ? user?.email : t("users.createDescription")}
      formId="user-form"
      onSubmit={(values) => {
        setFormFailure(null)
        mutation.mutate(values)
      }}
      submitLabel={isEdit ? t("common.save") : t("common.create")}
      pending={mutation.isPending}
      size="xl"
    >
      {formFailure ? (
        <Alert variant="destructive">
          <CircleAlert />
          <AlertTitle>{formFailure.feedback.title}</AlertTitle>
          <AlertDescription>
            <p>{formFailure.feedback.description}</p>
            {formFailure.feedback.retryable ? (
              <Button
                type="button"
                size="sm"
                variant="outline"
                disabled={mutation.isPending}
                onClick={() => mutation.mutate(formFailure.values)}
              >
                {mutation.isPending ? (
                  <Spinner data-icon="inline-start" aria-hidden="true" />
                ) : (
                  <RotateCw data-icon="inline-start" />
                )}
                {formFailure.feedback.actionLabel}
              </Button>
            ) : null}
          </AlertDescription>
        </Alert>
      ) : null}

      <div className="grid gap-7 sm:grid-cols-2">
        <FormField
          control={form.control}
          name="firstName"
          render={({ field, fieldState }) => (
            <FormItem data-invalid={fieldState.invalid}>
              <FormLabel>{t("users.firstName")}</FormLabel>
              <FormControl>
                <Input {...field} />
              </FormControl>
              <FormMessage />
            </FormItem>
          )}
        />
        <FormField
          control={form.control}
          name="lastName"
          render={({ field, fieldState }) => (
            <FormItem data-invalid={fieldState.invalid}>
              <FormLabel>{t("users.lastName")}</FormLabel>
              <FormControl>
                <Input {...field} />
              </FormControl>
              <FormMessage />
            </FormItem>
          )}
        />
        {!isEdit ? (
          <>
            <FormField
              control={form.control}
              name="email"
              render={({ field, fieldState }) => (
                <FormItem data-invalid={fieldState.invalid}>
                  <FormLabel>{t("common.email")}</FormLabel>
                  <FormControl>
                    <Input
                      type="email"
                      placeholder="name@example.com"
                      dir="ltr"
                      {...field}
                    />
                  </FormControl>
                  <FormMessage />
                </FormItem>
              )}
            />
            <PasswordField
              control={form.control}
              name="password"
              label={t("users.password")}
              generate
              defaultVisible
            />
            <FormField
              control={form.control}
              name="requirePasswordChange"
              render={({ field }) => (
                <FormItem orientation="horizontal" className="sm:col-span-2">
                  <FormControl>
                    <Checkbox
                      checked={field.value}
                      onCheckedChange={(checked) =>
                        field.onChange(checked === true)
                      }
                    />
                  </FormControl>
                  <FieldContent>
                    <FormLabel className="font-normal">
                      {t("users.requirePasswordChange")}
                    </FormLabel>
                    <FormDescription>
                      {t("users.requirePasswordChangeHint")}
                    </FormDescription>
                  </FieldContent>
                </FormItem>
              )}
            />
          </>
        ) : null}
        {isEdit ? null : (
          <FormField
            control={form.control}
            name="accountType"
            render={({ field }) => (
              <FormItem className="sm:col-span-2">
                <FormLabel>{t("users.accountType")}</FormLabel>
                <FormControl>
                  <ToggleGroup
                    type="single"
                    spacing={0}
                    variant="outline"
                    // A label's htmlFor cannot name a group.
                    aria-label={t("users.accountType")}
                    value={field.value}
                    // A second click on the chosen one clears the group; an
                    // account always has a type.
                    onValueChange={(next) => next && field.onChange(next)}
                  >
                    {ACCOUNT_TYPES.map((type) => (
                      <ToggleGroupItem key={type} value={type}>
                        {t(`users.accountTypes.${type}`)}
                      </ToggleGroupItem>
                    ))}
                  </ToggleGroup>
                </FormControl>
                <FormDescription>{t("users.accountTypeHint")}</FormDescription>
              </FormItem>
            )}
          />
        )}
        {offersRole ? (
          <FormField
            control={form.control}
            name="roleId"
            render={({ field }) => (
              <FormItem className="sm:col-span-2">
                <FormLabel>{t("users.initialRole")}</FormLabel>
                <FormControl>
                  <SearchableSelect
                    value={field.value || undefined}
                    // Picking the chosen role again takes it back out.
                    onChange={(id) =>
                      field.onChange(id === field.value ? "" : (id ?? ""))
                    }
                    options={roles.map((role) => ({
                      id: role.id,
                      label: role.applicationName
                        ? `${role.name} (${role.applicationName})`
                        : role.name,
                      description: role.description ?? undefined,
                    }))}
                    placeholder={t("users.initialRolePlaceholder")}
                  />
                </FormControl>
                <FormMessage />
              </FormItem>
            )}
          />
        ) : null}
        {isEdit ? details : null}
      </div>
      {isEdit ? null : (
        <Collapsible open={detailsOpen} onOpenChange={setDetailsOpen}>
          <FieldGroup>
            <CollapsibleTrigger asChild>
              <Button
                type="button"
                variant="ghost"
                size="sm"
                className="group/details self-start"
              >
                {t("users.moreDetails")}
                <ChevronDown
                  data-icon="inline-end"
                  className="transition-transform group-data-[state=open]/details:rotate-180"
                />
              </Button>
            </CollapsibleTrigger>
            <CollapsibleContent>
              <div className="grid gap-7 sm:grid-cols-2">{details}</div>
            </CollapsibleContent>
          </FieldGroup>
        </Collapsible>
      )}
    </FormDialog>
  )
}

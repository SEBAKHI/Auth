import { zodResolver } from "@hookform/resolvers/zod"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import { CircleAlert, RotateCw } from "lucide-react"
import * as React from "react"
import { useForm } from "react-hook-form"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"
import { z } from "zod"

import { Alert, AlertDescription, AlertTitle } from "@authsystem/ui/alert"
import { Button } from "@authsystem/ui/button"
import { Checkbox } from "@authsystem/ui/checkbox"
import { FormDialog } from "@authsystem/ui/common/form-dialog"
import { LanguageSelect } from "@authsystem/ui/common/language-select"
import { SecretRevealDialog } from "@authsystem/ui/common/secret-reveal-dialog"
import { TimeZoneSelect } from "@authsystem/ui/common/timezone-select"
import { FieldContent } from "@authsystem/ui/field"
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
import { api } from "@authsystem/api/client"
import {
  getErrorFeedback,
  getFieldErrors,
  type ApiErrorFeedback,
} from "@authsystem/api/errors"
import { generatePassword } from "@authsystem/api/password-generator"
import { usePasswordPolicy } from "@authsystem/api/password-policy"
import type { Schemas } from "@authsystem/api/types"
import { PasswordField } from "@authsystem/auth/password-field"
import {
  applyPasswordServerErrors,
  passwordIssue,
} from "@authsystem/auth/password-rules"

const EMAIL_RE = /^[^\s@]+@[^\s@]+\.[^\s@]+$/

function emptyToNull(value: string | undefined): string | null {
  return value && value.trim().length > 0 ? value : null
}

interface CreatedAccount {
  email: string
  password: string
  /**
   * The change at first sign-in was asked for and the response does not
   * report it: an API from before `requirePasswordChange` skips the member.
   */
  changeNotRecorded: boolean
}

export function UserFormDialog(props: {
  open: boolean
  onOpenChange: (open: boolean) => void
  user?: Schemas["UserDto"]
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
            if (!nextOpen) setCreated(null)
          }}
          title={t("users.created")}
          description={[
            t("users.createdPasswordDescription", { email: created.email }),
            created.changeNotRecorded
              ? t("users.passwordChangeNotRecorded")
              : null,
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
  onCreated,
}: {
  open: boolean
  onOpenChange: (open: boolean) => void
  user?: Schemas["UserDto"]
  onCreated: (account: CreatedAccount) => void
}) {
  const { t } = useTranslation()
  const queryClient = useQueryClient()
  const isEdit = Boolean(user)
  const { policy } = usePasswordPolicy()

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
    })
  }, [open, user, form])

  // A minimum above the generator's twenty, known at opening or arriving
  // after it, lengthens a prefill nobody has touched; a typed password is
  // left alone.
  React.useEffect(() => {
    if (!open || user || !policy) return
    if (form.getFieldState("password").isDirty) return
    if ((form.getValues("password") ?? "").length >= policy.minimumLength) return
    form.setValue("password", generatePassword(policy))
  }, [open, user, policy, form])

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
        },
      })
      if (error) throw error
      return data
    },
    // Gone from the mutation cache as soon as nothing observes it: its
    // variables hold the new account's password (see onSuccess).
    gcTime: 0,
    onSuccess: (data, values) => {
      void queryClient.invalidateQueries({ queryKey: ["users"] })
      setFormFailure(null)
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
          values.requirePasswordChange && data?.mustChangePassword !== true,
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
    if (!nextOpen) setFormFailure(null)
    onOpenChange(nextOpen)
  }

  return (
    <FormDialog
      open={open}
      onOpenChange={handleOpenChange}
      form={form}
      title={isEdit ? t("users.editTitle") : t("users.createTitle")}
      description={t("users.subtitle")}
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
      </div>
    </FormDialog>
  )
}

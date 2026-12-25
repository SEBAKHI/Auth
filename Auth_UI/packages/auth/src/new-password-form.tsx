import { zodResolver } from "@hookform/resolvers/zod"
import { useForm } from "react-hook-form"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"
import { z } from "zod"

import { getErrorMessage } from "@authsystem/api/errors"
import { usePasswordPolicy } from "@authsystem/api/password-policy"
import { Button } from "@authsystem/ui/button"
import { FieldGroup } from "@authsystem/ui/field"
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@authsystem/ui/form"
import { Input } from "@authsystem/ui/input"
import { Spinner } from "@authsystem/ui/spinner"

import { PasswordField } from "./password-field"
import { applyPasswordServerErrors, passwordSchema } from "./password-rules"

export interface NewPasswordValues {
  newPassword: string
  confirmNewPassword: string
}

/**
 * A new password and its confirmation, for a page whose link or ticket already
 * says whose it is: the reset page, and the page of an account that owes a new
 * password (OI-318). What `onSubmit` throws is said here, a verdict on the
 * password under its field and anything else in a toast, and the form stays
 * for another try.
 */
export function NewPasswordForm({
  submitLabel,
  onSubmit,
}: {
  submitLabel: string
  onSubmit: (values: NewPasswordValues) => Promise<void>
}) {
  const { t } = useTranslation()
  const { policy } = usePasswordPolicy()

  const schema = z
    .object({
      newPassword: passwordSchema(policy),
      confirmNewPassword: z.string().min(1, t("validation.required")),
    })
    .refine((data) => data.newPassword === data.confirmNewPassword, {
      message: t("validation.passwordMismatch"),
      path: ["confirmNewPassword"],
    })

  const form = useForm<z.infer<typeof schema>>({
    resolver: zodResolver(schema),
    defaultValues: { newPassword: "", confirmNewPassword: "" },
  })

  const submit = async (values: z.infer<typeof schema>) => {
    try {
      await onSubmit(values)
    } catch (error) {
      if (!applyPasswordServerErrors(form, "newPassword", error)) {
        toast.error(getErrorMessage(error))
      }
    }
  }

  return (
    <Form {...form}>
      <form onSubmit={form.handleSubmit(submit)}>
        <FieldGroup>
          <PasswordField
            control={form.control}
            name="newPassword"
            label={t("auth.newPassword")}
            autoFocus
            generate
            confirmName="confirmNewPassword"
          />
          <FormField
            control={form.control}
            name="confirmNewPassword"
            render={({ field }) => (
              <FormItem>
                <FormLabel>{t("auth.confirmPassword")}</FormLabel>
                <FormControl>
                  <Input
                    type="password"
                    autoComplete="new-password"
                    {...field}
                  />
                </FormControl>
                <FormMessage />
              </FormItem>
            )}
          />
          <Button
            type="submit"
            className="w-full"
            disabled={form.formState.isSubmitting}
          >
            {form.formState.isSubmitting ? <Spinner /> : null}
            {submitLabel}
          </Button>
        </FieldGroup>
      </form>
    </Form>
  )
}

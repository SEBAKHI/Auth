import { zodResolver } from "@hookform/resolvers/zod"
import { useForm } from "react-hook-form"
import { useTranslation } from "react-i18next"
import { Link, useNavigate } from "react-router-dom"
import { toast } from "sonner"
import { z } from "zod"

import { api } from "@authsystem/api/client"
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
import { getErrorMessage } from "@authsystem/api/errors"
import { AuthLayout } from "@authsystem/ui/auth-layout"
import { Spinner } from "@authsystem/ui/spinner"

import { PasswordField } from "../password-field"
import { applyPasswordServerErrors, passwordSchema } from "../password-rules"
import { useLinkToken } from "../use-link-token"

/**
 * Sets a new password from a reset link. The token the link carries is the
 * whole credential - it identifies the user server-side, so nothing else is
 * asked for.
 */
export function ResetPasswordPage() {
  const { t } = useTranslation()
  const navigate = useNavigate()
  const token = useLinkToken()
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

  const onSubmit = async (values: z.infer<typeof schema>) => {
    try {
      const { error } = await api.POST("/api/v1/Auth/reset-password", {
        body: { token, ...values },
      })
      if (error) throw error
      toast.success(t("auth.resetSuccess"))
      navigate("/login", { replace: true })
    } catch (error) {
      if (!applyPasswordServerErrors(form, "newPassword", error)) {
        toast.error(getErrorMessage(error))
      }
    }
  }

  if (!token) {
    return (
      <AuthLayout
        title={t("auth.resetLinkInvalidTitle")}
        subtitle={t("auth.resetLinkInvalidDescription")}
        footer={
          <Link to="/login" className="underline-offset-4 hover:underline">
            {t("auth.backToSignIn")}
          </Link>
        }
      >
        <Button asChild className="w-full">
          <Link to="/forgot-password">{t("auth.requestNewResetLink")}</Link>
        </Button>
      </AuthLayout>
    )
  }

  return (
    <AuthLayout
      title={t("auth.resetTitle")}
      subtitle={t("auth.resetSubtitle")}
      footer={
        <Link to="/login" className="underline-offset-4 hover:underline">
          {t("auth.backToSignIn")}
        </Link>
      }
    >
      <Form {...form}>
        <form onSubmit={form.handleSubmit(onSubmit)}>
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
              {form.formState.isSubmitting ? (
                <Spinner />
              ) : null}
              {t("auth.resetPassword")}
            </Button>
          </FieldGroup>
        </form>
      </Form>
    </AuthLayout>
  )
}

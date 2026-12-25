import { useTranslation } from "react-i18next"
import { Link, useNavigate } from "react-router-dom"
import { toast } from "sonner"

import { api } from "@authsystem/api/client"
import { AuthLayout } from "@authsystem/ui/auth-layout"
import { Button } from "@authsystem/ui/button"

import { NewPasswordForm, type NewPasswordValues } from "../new-password-form"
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

  const resetPassword = async (values: NewPasswordValues) => {
    const { error } = await api.POST("/api/v1/Auth/reset-password", {
      body: { token, ...values },
    })
    if (error) throw error
    toast.success(t("auth.resetSuccess"))
    navigate("/login", { replace: true })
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
      <NewPasswordForm
        submitLabel={t("auth.resetPassword")}
        onSubmit={resetPassword}
      />
    </AuthLayout>
  )
}

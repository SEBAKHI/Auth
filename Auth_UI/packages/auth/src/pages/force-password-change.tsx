import { useTranslation } from "react-i18next"
import { Link, Navigate, useLocation, useNavigate } from "react-router-dom"
import { toast } from "sonner"

import { getErrorCodes, getErrorMessage } from "@authsystem/api/errors"
import { AuthLayout } from "@authsystem/ui/auth-layout"

import { type SignInOutcome, useAuth } from "../auth-context"
import { useFlowBranding } from "../flow-branding"
import { type HeldSignIn, useLoginCompletion } from "../login-completion"
import { NewPasswordForm, type NewPasswordValues } from "../new-password-form"
import { toAccountsSearch } from "../return-to"
import { isProof } from "../sign-in-marker"

/** What the completion rule carried here, read again rather than trusted. */
function readHeldSignIn(state: unknown): HeldSignIn | null {
  const raw = (
    state as { heldSignIn?: { [Key in keyof HeldSignIn]?: unknown } } | null
  )?.heldSignIn
  if (typeof raw?.ticket !== "string" || !raw.ticket) return null
  return {
    ticket: raw.ticket,
    proof: isProof(raw.proof) ? raw.proof : null,
    signedInWithPasskey: raw.signedInWithPasskey === true,
  }
}

/**
 * The new password an account owes, between a sign-in and its session (OI-318).
 * The server accepted the sign-in and signed nobody in: it answered with a
 * ticket, which this page sends back with the password the person chose. That
 * request's answer is the session, and it ends as the sign-in would have ended,
 * with what the completion rule carried here.
 *
 * The ticket is in the history entry, so a refresh keeps the page. A visit
 * without one, and a ticket that has ended, go back to the sign-in page with
 * the pending authorize request, as does the way out under the form.
 */
export function ForcePasswordChangePage() {
  const { t } = useTranslation()
  const { signInWithNewPassword } = useAuth()
  const navigate = useNavigate()
  const heldSignIn = readHeldSignIn(useLocation().state)
  const { returnTo, reason, complete } = useLoginCompletion()
  const { layout: appHeader } = useFlowBranding({ returnTo })
  const signInAgain = {
    pathname: "/login",
    search: toAccountsSearch(returnTo, reason),
  }

  if (!heldSignIn) return <Navigate to={signInAgain} replace />

  const choosePassword = async (values: NewPasswordValues) => {
    let result: SignInOutcome
    try {
      result = await signInWithNewPassword(
        heldSignIn.ticket,
        values.newPassword,
        values.confirmNewPassword
      )
    } catch (error) {
      if (!getErrorCodes(error).includes("Auth.SessionExpired")) throw error
      toast.error(getErrorMessage(error))
      navigate(signInAgain, { replace: true })
      return
    }
    toast.success(t("profile.passwordChanged"))
    complete(result, {
      proof: heldSignIn.proof ?? undefined,
      signedInWithPasskey: heldSignIn.signedInWithPasskey,
    })
  }

  return (
    <AuthLayout
      title={t("auth.forceTitle")}
      subtitle={t("auth.forceSubtitle")}
      {...appHeader}
      footer={
        <Link
          to={signInAgain}
          replace
          className="underline-offset-4 hover:underline"
        >
          {t("auth.backToSignIn")}
        </Link>
      }
    >
      <NewPasswordForm
        submitLabel={t("auth.changePassword")}
        onSubmit={choosePassword}
      />
    </AuthLayout>
  )
}

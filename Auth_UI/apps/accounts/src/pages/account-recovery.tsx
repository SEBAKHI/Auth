import { zodResolver } from "@hookform/resolvers/zod"
import { Info, KeyRound, TriangleAlert } from "lucide-react"
import * as React from "react"
import { useForm } from "react-hook-form"
import { useTranslation } from "react-i18next"
import { Link, useLocation } from "react-router-dom"
import { toast } from "sonner"
import { z } from "zod"

import { api } from "@authsystem/api/client"
import { getErrorCodes, getErrorMessage } from "@authsystem/api/errors"
import { useAuth, type LoginResult } from "@authsystem/auth/auth-context"
import { deletionCancelledOutcome } from "@authsystem/auth/deletion-cancelled"
import { ExternalProviders } from "@authsystem/auth/external/external-providers"
import {
  noteAnswerPastNonceCheck,
  reportNonceRefusal,
  resetNonceRefusals,
} from "@authsystem/auth/external/nonce-refusals"
import type { ExternalCredential } from "@authsystem/auth/external/recovery-navigation"
import { useLoginCompletion, type CompletionOptions } from "@authsystem/auth/login-completion"
import { PasskeyButton } from "@authsystem/auth/passkey/passkey-button"
import { passkeyFailureMessage } from "@authsystem/auth/passkey/passkey-errors"
import { passkeyRequiredNotice } from "@authsystem/auth/passkey/passkey-required"
import {
  usePasskeySignIn,
  type PasskeyOutcome,
} from "@authsystem/auth/passkey/use-passkey-sign-in"
import type { AuthenticationResponseJSON } from "@authsystem/auth/passkey/webauthn"
import { toAccountsSearch } from "@authsystem/auth/return-to"
import { isSignInOnly } from "@authsystem/auth/sign-in-only"
import { Alert, AlertDescription } from "@authsystem/ui/alert"
import { AuthLayout } from "@authsystem/ui/auth-layout"
import { Button } from "@authsystem/ui/button"
import { ResendCodeButton } from "@authsystem/ui/common/resend-code-button"
import { Field, FieldDescription, FieldGroup, FieldLabel } from "@authsystem/ui/field"
import {
  Form,
  FormControl,
  FormDescription,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@authsystem/ui/form"
import { Input } from "@authsystem/ui/input"
import { Spinner } from "@authsystem/ui/spinner"

const EMAIL_RE = /^[^\s@]+@[^\s@]+\.[^\s@]+$/

/** A resend waits as long as the server's per-address window asks. */
const RESEND_COOLDOWN_MS = 60_000

interface LocationState {
  /** Prefills the email field (password sign-in attempt carried it over). */
  email?: string
  /** Server-localized pending-deletion message, including the deadline. */
  message?: string
  /** Still-valid external credential from a failed provider sign-in. */
  external?: ExternalCredential
}

/**
 * Grace-period account recovery. Reached three ways: a password login that hit
 * the pending-deletion gate (email + message in state), an external login that
 * hit it (credential in state — restore is one click), or the recovery link
 * from the confirmation email. Recovering cancels the deletion, restores the
 * account, and signs the user in. A passkey sign-in that hit the gate lands
 * here too (S20): its way back is the passkey choice under the form (D-S20-6
 * (a)), "cancel the deletion with your passkey", which asks for the same
 * options as the sign-in and spends them on the recovery.
 *
 * The emailed link is the case that shaped this page. It is a bare URL with no
 * token, no address and no hint of how the account signs in, so it arrives with
 * no state at all — and for as long as this screen offered only an email and
 * password form, it was a dead end for exactly the accounts most likely to
 * follow it. An account created with "Continue with Google" has no password
 * hash, so the form could never be satisfied, while the mail it came from
 * promised the account could be restored at any time before the deadline.
 *
 * Hence the provider buttons below the form. They do not sign in — a pending
 * deletion would refuse that anyway — they capture the credential into
 * `external`, which drops the page into the one-click branch it already had.
 */
export function AccountRecoveryPage() {
  const { t } = useTranslation()
  const { recoverAccount, recoverAccountExternal, recoverWithPasskey } = useAuth()
  const location = useLocation()
  const state = location.state as LocationState | null
  const { returnTo, reason, complete, challenge } = useLoginCompletion()
  // A phone app's sign-in comes here with its request and only signs in: no
  // provider under the form, and the way back is that same sign-in page.
  const signInOnly = isSignInOnly(returnTo)

  // Seeded from router state (arrived from a failed sign-in) and otherwise
  // filled by the provider buttons (arrived cold from the email).
  const [external, setExternal] = React.useState<ExternalCredential | undefined>(
    state?.external
  )
  const [needsTwoFactor, setNeedsTwoFactor] = React.useState(false)
  // The password entry of an account whose second factor is the emailed code
  // (S24): the server asks for that code, which is sent only on request, with the
  // same credentials. A recovery code is accepted either way.
  const [needsEmailCode, setNeedsEmailCode] = React.useState(false)
  const [emailCodeSent, setEmailCodeSent] = React.useState<{
    maskedEmail: string
    resendAt: Date
    sendsRemaining: number
  }>()
  const [sendingEmailCode, setSendingEmailCode] = React.useState(false)
  const sendingRef = React.useRef(false)
  const [externalCode, setExternalCode] = React.useState("")
  const [externalPending, setExternalPending] = React.useState(false)
  // The recovery was accepted but issued no session (D-151-1 (b)): its sentence.
  const [outcome, setOutcome] = React.useState<string | null>(null)
  // S20 (D-S20-4 (ii-s)): an entry answered that this account signs in with its
  // passkey alone. The sentence stays above the passkey choice, which takes the focus.
  const [passkeyNotice, setPasskeyNotice] = React.useState<string | null>(null)
  const passkeyButtonRef = React.useRef<HTMLButtonElement>(null)

  const schema = z.object({
    email: z
      .string()
      .min(1, t("validation.required"))
      .regex(EMAIL_RE, t("validation.email")),
    password: z.string().min(1, t("validation.required")),
    twoFactorCode: z.string().optional(),
  })

  const form = useForm<z.infer<typeof schema>>({
    resolver: zodResolver(schema),
    defaultValues: {
      email: state?.email ?? "",
      password: "",
      twoFactorCode: "",
    },
  })

  const onRecovered = React.useCallback(
    (result: LoginResult, options?: CompletionOptions) => {
      // Defensive: recovery answers 2FA inline, but honor a challenge anyway.
      if (result.status === "twoFactorRequired") {
        challenge(result.challengeToken, result.methods)
        return
      }
      complete(result, { ...options, welcome: t("accountDeletion.restored") })
    },
    [challenge, complete, t]
  )

  // The passkey choice (D-S20-6 (a)): the same answers as the other entries. An
  // account that is not waiting for deletion is told so as the password entry
  // tells it (User.InvalidCredentials); a cancelled deletion without a session is
  // the outcome (D-151-1 (b)).
  const recoverByPasskey = async (
    credential: AuthenticationResponseJSON
  ): Promise<PasskeyOutcome> => {
    try {
      // A passkey sign-in: no offer to add one follows it (OI-280 PR B, T-B9 a).
      onRecovered(await recoverWithPasskey(credential), { signedInWithPasskey: true })
      return { leaving: true }
    } catch (error) {
      const cancelled = deletionCancelledOutcome(error)
      if (cancelled) {
        setOutcome(cancelled)
        return { leaving: true }
      }
      if (getErrorCodes(error).includes("User.InvalidCredentials")) {
        toast.error(getErrorMessage(error))
        return {}
      }
      return { message: passkeyFailureMessage(error) }
    }
  }
  const passkey = usePasskeySignIn({ onCredential: recoverByPasskey })
  // An entry answered that the account recovers with its passkey alone: the
  // choice below says how, and passkeys run here, so it is asked for at once.
  const { confirm: confirmPasskeys } = passkey
  const askForPasskey = React.useCallback(
    (notice: string) => {
      setPasskeyNotice(notice)
      confirmPasskeys()
    },
    [confirmPasskeys]
  )
  // The choice takes the focus once it can be pressed (a disabled button cannot
  // hold it, so one still on its way gets it when its options arrive).
  const passkeyReady = passkey.phase === "ready"
  React.useEffect(() => {
    if (passkeyNotice && passkeyReady) passkeyButtonRef.current?.focus()
  }, [passkeyNotice, passkeyReady])

  const handleRecoveryError = React.useCallback(
    (error: unknown) => {
      const cancelled = deletionCancelledOutcome(error)
      if (cancelled) {
        setOutcome(cancelled)
        return
      }
      const notice = passkeyRequiredNotice(error)
      if (notice) {
        // A provider's credential cannot recover this account: the page goes back
        // to the branch that shows the sentence and the passkey choice, or the
        // provider's entry would answer with nothing at all on screen (F1).
        setExternal(undefined)
        askForPasskey(notice)
        return
      }
      const codes = getErrorCodes(error)
      if (codes.includes("User.TwoFactorRequired")) {
        setNeedsTwoFactor(true)
        return
      }
      // The emailed code's account: the field, and the button that sends it.
      if (codes.includes("TwoFactor.RecoveryEmailCodeRequired")) {
        setNeedsTwoFactor(true)
        setNeedsEmailCode(true)
        if (emailCodeSent) toast.error(getErrorMessage(error))
        return
      }
      toast.error(getErrorMessage(error))
    },
    [askForPasskey, emailCodeSent]
  )

  // The code goes only with the credentials that recover the account, and only
  // when asked: nothing is recovered and nobody signs in by sending it.
  const sendEmailCode = async () => {
    if (sendingRef.current) return
    const values = form.getValues()
    if (!values.email || !values.password) return
    sendingRef.current = true
    setSendingEmailCode(true)
    try {
      const { data, error } = await api.POST("/api/v1/Auth/deletion/recover", {
        body: { email: values.email, password: values.password, sendEmailCode: true },
      })
      if (error) throw error
      const maskedEmail =
        data && "maskedEmail" in data ? (data.maskedEmail ?? "") : ""
      // None left: no resend is offered, since it could only be refused.
      const sendsRemaining =
        data && "sendsRemaining" in data ? Number(data.sendsRemaining ?? 0) : 0
      setEmailCodeSent({
        maskedEmail,
        resendAt: new Date(Date.now() + RESEND_COOLDOWN_MS),
        sendsRemaining,
      })
      form.setValue("twoFactorCode", "")
      toast.success(t("auth.emailCodeSentTo", { email: maskedEmail }))
    } catch (error) {
      const notice = passkeyRequiredNotice(error)
      if (notice) askForPasskey(notice)
      else toast.error(getErrorMessage(error))
    } finally {
      sendingRef.current = false
      setSendingEmailCode(false)
    }
  }

  const onSubmit = async (values: z.infer<typeof schema>) => {
    try {
      const result = await recoverAccount(
        values.email,
        values.password,
        values.twoFactorCode || undefined
      )
      onRecovered(result)
    } catch (error) {
      handleRecoveryError(error)
    }
  }

  const onSubmitExternal = async () => {
    if (!external) return
    setExternalPending(true)
    try {
      const result = await recoverAccountExternal(
        external.provider,
        external.idToken,
        external.nonce,
        externalCode || undefined
      )
      resetNonceRefusals()
      onRecovered(result)
    } catch (error) {
      // This credential can never succeed again: the server refused its nonce (the
      // cookie expired, or this browser does not keep it), or the token itself is no
      // longer valid. Back to the provider buttons for a fresh one, rather than keep a
      // credential, and its two-step field, that fail the same way on every press.
      const codes = getErrorCodes(error)
      if (
        codes.includes("ExternalAuth.NonceRequired") ||
        codes.includes("ExternalAuth.TokenVerificationFailed")
      ) {
        setExternal(undefined)
        setNeedsTwoFactor(false)
        setExternalCode("")
        if (!reportNonceRefusal(error)) toast.error(getErrorMessage(error))
        return
      }
      noteAnswerPastNonceCheck(error)
      handleRecoveryError(error)
    } finally {
      setExternalPending(false)
    }
  }

  const footer = (
    <Link
      to={{
        pathname: "/login",
        search: signInOnly ? toAccountsSearch(returnTo, reason) : "",
      }}
      className="underline-offset-4 hover:underline"
    >
      {t("auth.backToSignIn")}
    </Link>
  )

  // D-151-1 (b): the deletion is cancelled, and the account keeps the state that
  // refuses it a session (deactivated, not yet activated, locked by an
  // administrator). The outcome replaces the form and the provider buttons: there
  // is nothing left to recover, and a second press would only be refused.
  if (outcome) {
    return (
      <AuthLayout title={t("accountDeletion.recoveryTitle")} footer={footer}>
        <Alert>
          <Info />
          <AlertDescription>{outcome}</AlertDescription>
        </Alert>
      </AuthLayout>
    )
  }

  return (
    <AuthLayout title={t("accountDeletion.recoveryTitle")} footer={footer}>
      <div className="flex flex-col gap-6">
        {/*
          Two sentences with two different jobs, and only the first is always
          true. The alert states the FACT — the account is deactivated and dated
          for deletion — which holds on every path into this screen. The
          instruction to confirm credentials describes the form, so it appears
          only while the form does.

          Conflating them is what produced the defect: the text was picked by
          how the visitor ARRIVED (router state present or not) rather than by
          what is on screen, so opening the emailed link and then signing in
          with a provider left "confirm your credentials below" sitting above a
          single button and no fields to confirm anything in.

          The two fact variants are one sentence, not two messages: the server's
          carries the exact deadline because the failed sign-in told us; the
          local one cannot, because a cold-opened link identifies no account.
        */}
        <Alert variant="destructive">
          <TriangleAlert />
          <AlertDescription>
            <p>{state?.message ?? t("accountDeletion.recoveryFallback")}</p>
            {external ? null : (
              <p>{t("accountDeletion.confirmCredentials")}</p>
            )}
          </AlertDescription>
        </Alert>

        {external ? (
          <FieldGroup>
            {needsTwoFactor ? (
              <Field>
                <FieldLabel htmlFor="recovery-2fa">
                  {t("accountDeletion.twoFactorCode")}
                </FieldLabel>
                {/* Not numeric: a recovery code (XXXX-XXXX) goes here too, and
                    it is transcribed exactly, so it is pinned LTR. */}
                <Input
                  id="recovery-2fa"
                  dir="ltr"
                  autoComplete="one-time-code"
                  autoFocus
                  value={externalCode}
                  onChange={(event) => setExternalCode(event.target.value)}
                />
                <FieldDescription>
                  {t("accountDeletion.twoFactorCodeAppOrRecovery")}
                </FieldDescription>
              </Field>
            ) : null}
            <Button
              className="w-full"
              disabled={externalPending}
              onClick={() => void onSubmitExternal()}
            >
              {externalPending ? <Spinner /> : null}
              {t("accountDeletion.restoreAccount")}
            </Button>
          </FieldGroup>
        ) : (
          <Form {...form}>
            <form onSubmit={form.handleSubmit(onSubmit)}>
              <FieldGroup>
                <FormField
                  control={form.control}
                  name="email"
                  render={({ field }) => (
                    <FormItem>
                      <FormLabel>{t("auth.email")}</FormLabel>
                      <FormControl>
                        <Input
                          type="email"
                          dir="ltr"
                          autoComplete="username"
                          autoFocus
                          {...field}
                        />
                      </FormControl>
                      <FormMessage />
                    </FormItem>
                  )}
                />
                <FormField
                  control={form.control}
                  name="password"
                  render={({ field }) => (
                    <FormItem>
                      <FormLabel>{t("auth.password")}</FormLabel>
                      <FormControl>
                        <Input
                          type="password"
                          autoComplete="current-password"
                          {...field}
                        />
                      </FormControl>
                      <FormMessage />
                    </FormItem>
                  )}
                />
                {needsTwoFactor ? (
                  <FormField
                    control={form.control}
                    name="twoFactorCode"
                    render={({ field }) => (
                      <FormItem>
                        <FormLabel>
                          {t("accountDeletion.twoFactorCode")}
                        </FormLabel>
                        <FormControl>
                          {/* Not numeric: a recovery code (XXXX-XXXX) goes here
                              too, transcribed exactly, so pinned LTR. */}
                          <Input
                            dir="ltr"
                            autoComplete="one-time-code"
                            autoFocus
                            {...field}
                          />
                        </FormControl>
                        <FormDescription aria-live="polite">
                          {needsEmailCode
                            ? emailCodeSent
                              ? `${t("auth.emailCodeSentTo", { email: emailCodeSent.maskedEmail })} ${t("auth.emailCodeNewestOnly")}`
                              : t("accountDeletion.twoFactorCodeEmailOrRecovery")
                            : t("accountDeletion.twoFactorCodeAppOrRecovery")}
                        </FormDescription>
                        <FormMessage />
                      </FormItem>
                    )}
                  />
                ) : null}
                {needsEmailCode ? (
                  emailCodeSent ? (
                    emailCodeSent.sendsRemaining > 0 ? (
                      <ResendCodeButton
                        availableAt={emailCodeSent.resendAt}
                        pending={sendingEmailCode}
                        onResend={() => void sendEmailCode()}
                      />
                    ) : null
                  ) : (
                    <Button
                      type="button"
                      variant="secondary"
                      className="w-full"
                      disabled={sendingEmailCode}
                      onClick={() => void sendEmailCode()}
                    >
                      {sendingEmailCode ? <Spinner /> : null}
                      {t("auth.emailMeACode")}
                    </Button>
                  )
                ) : null}
                <Button
                  type="submit"
                  className="w-full"
                  disabled={form.formState.isSubmitting}
                >
                  {form.formState.isSubmitting ? (
                    <Spinner />
                  ) : null}
                  {t("accountDeletion.restoreAccount")}
                </Button>
              </FieldGroup>
            </form>
          </Form>
        )}

        {/* The passkey choice: nothing while passkeys do not run here. */}
        {external ? null : (
          <>
            {passkeyNotice ? (
              <Alert data-testid="passkey-required-note">
                <KeyRound />
                <AlertDescription>{passkeyNotice}</AlertDescription>
              </Alert>
            ) : null}
            <PasskeyButton
              ceremony={passkey}
              label={t("accountDeletion.recoverWithPasskey")}
              buttonRef={passkeyButtonRef}
            />
          </>
        )}

        {/*
          The other way in, for an account that has no password to type above.
          Capture mode, not sign-in: the credential lands in `external` and the
          branch above takes over, so two-factor and the restore call are the
          same code that already served the sign-in route. Renders nothing when
          no provider is enabled, and nothing once a credential is held.
        */}
        {external || signInOnly ? null : (
          <ExternalProviders
            onCredential={(credential) => setExternal(credential)}
          />
        )}
      </div>
    </AuthLayout>
  )
}

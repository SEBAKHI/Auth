import { useMutation } from "@tanstack/react-query"
import * as React from "react"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"

import { api } from "@authsystem/api/client"
import { getErrorCodes, getErrorMessage } from "@authsystem/api/errors"
import { unwrap } from "@authsystem/api/helpers"
import type { Schemas } from "@authsystem/api/types"
import { Alert, AlertDescription, AlertTitle } from "@authsystem/ui/alert"
import { Button } from "@authsystem/ui/button"
import { AuthenticatorApps } from "@authsystem/ui/common/authenticator-apps"
import { CopyButton } from "@authsystem/ui/common/copy-button"
import { QrCode } from "@authsystem/ui/common/qr-code"
import { VerifyEmailDialog } from "@authsystem/ui/common/verify-email-dialog"
import { OneTimeCodeField } from "@authsystem/ui/common/one-time-code-field"
import { Field, FieldDescription, FieldGroup, FieldLabel } from "@authsystem/ui/field"
import { Input } from "@authsystem/ui/input"
import { Spinner } from "@authsystem/ui/spinner"

import { ReauthenticateDialog } from "./reauthenticate-dialog"
import { STALE_TWO_FACTOR_CODES } from "./two-factor-codes"

/**
 * Whole minutes until an emailed code expires, by the server's expiry. Bounded
 * to the range the server allows (Email:OtpExpirationMinutes is 1-60), so a
 * badly set device clock cannot print a nonsense number; undefined when the
 * answer carried no expiry.
 */
function minutesUntil(
  expiresAt: string | null | undefined
): number | undefined {
  const milliseconds = expiresAt ? Date.parse(expiresAt) - Date.now() : NaN
  if (!Number.isFinite(milliseconds)) return undefined
  return Math.min(60, Math.max(1, Math.round(milliseconds / 60_000)))
}

/**
 * A new secret, as an authenticator app is given it: the apps to install, the QR
 * code, and the key for typing in by hand. One panel for every place a secret is
 * handed out — the first factor (below) and a replacement authenticator (the
 * profile's security tab).
 */
export function AuthenticatorKeyPanel({
  secret,
  description,
}: {
  secret: Pick<Schemas["TwoFactorSetupResponse"], "qrCodeUri" | "manualEntryKey">
  description: string
}) {
  const { t } = useTranslation()

  return (
    <>
      <p className="text-sm text-muted-foreground">{description}</p>
      {/* Above the QR: the app has to exist before the code is any use. */}
      <AuthenticatorApps />
      <div className="flex justify-center">
        <QrCode value={secret.qrCodeUri} />
      </div>
      <Field>
        <FieldLabel htmlFor="manual-entry-key">
          {t("profile.manualEntry")}
        </FieldLabel>
        <div className="flex items-center gap-2">
          {/* A base32 secret typed into an authenticator by hand — pinned
              LTR so an RTL profile cannot right-align or reorder it. */}
          <Input
            id="manual-entry-key"
            readOnly
            dir="ltr"
            value={secret.manualEntryKey}
            className="font-mono text-xs"
          />
          <CopyButton value={secret.manualEntryKey} />
        </div>
      </Field>
    </>
  )
}

/** The account whose first factor is being set up. */
export interface TwoFactorEnrollmentAccount {
  id?: string | null
  email?: string | null
  /** Undefined when the caller does not know; the server then says so on send. */
  emailConfirmed?: boolean | null
}

/**
 * Switching two-factor authentication on: setup (the QR code and the key), the
 * code emailed to the confirmed address while the server asks for it (X02), and
 * the authenticator code that enables it.
 *
 * On an account whose second factor is the emailed code (S24), the app takes its
 * place, and only with a proof that the emailed code may go: a code emailed for
 * that, or a recovery code (D-T34 B, OI-220 (6)). An emailed proof is the mailbox
 * proof too, so the X02 code is then never asked as well; a recovery code proves no
 * mailbox, so it may be. Shown when the caller knows the account's factor, and
 * whenever the server answers that the proof is needed.
 *
 * One implementation, used by the profile's security tab and by the page that
 * stands between a platform administrator without a factor and the console
 * (S08). It lives in this package because the account package depends on it, not
 * the other way round.
 *
 * Enabling also upgrades the session it runs in on the server, so a caller that
 * needs the new authority refreshes its token once {@link onEnabled} runs.
 */
export function TwoFactorEnrollment({
  account,
  replacesEmailCode = false,
  onEnabled,
  onStale,
  onSignInAgain,
  passkeyOnly = false,
}: {
  account: TwoFactorEnrollmentAccount
  /** The account's second factor is the emailed code, which the app replaces. */
  replacesEmailCode?: boolean
  /** The factor is on: the recovery codes to show the user once, never again. */
  onEnabled: (recoveryCodes: string[]) => void
  /** The caller's picture of two-factor is out of date: refetch it. */
  onStale?: () => void
  /**
   * The way out of the window that proves the person again, for a caller that must
   * not sign out: an application's pending request would be lost (S23).
   */
  onSignInAgain?: () => void
  /**
   * The account's qualifying factor is a passkey, and passkeys run (S20, T-C7):
   * binding the app needs a proof of two factors, which only the passkey gives,
   * so the window asks for it alone.
   */
  passkeyOnly?: boolean
}) {
  const { t } = useTranslation()

  // The proof that the emailed code may go (S24): a code emailed for that, or a
  // recovery code. Known up front from the caller, or learnt from the server.
  const [replacing, setReplacing] = React.useState(replacesEmailCode)
  const [proofCode, setProofCode] = React.useState("")
  const [proofIsRecoveryCode, setProofIsRecoveryCode] = React.useState(false)
  const [proofSent, setProofSent] = React.useState<{
    sentTo: string
    minutes?: number
    sendsRemaining: number
  }>()

  const [setup, setup_set] = React.useState<Schemas["TwoFactorSetupResponse"]>()
  const [code, setCode] = React.useState("")
  // The request a stale sign-in refused, sent again once the person proved themself (D-152-5,
  // REVIEW-FIXES 152 F26): what was typed stays under the window. Set while it is open.
  const [resume, setResume] = React.useState<(() => void) | null>(null)
  // The account's FIRST factor, while email is on, also needs a code sent to its
  // address: shown when setup says so, or when enable answers that it is needed.
  const [emailStep, setEmailStep] = React.useState(false)
  const [emailCode, setEmailCode] = React.useState("")
  const [emailCodeSent, setEmailCodeSent] = React.useState<{
    sentTo: string
    minutes?: number
  }>()
  // Every send mails a new code and retires the previous one, so a second click
  // landing before the button re-renders disabled would make the first email's
  // code useless: the latch is set synchronously, in the handler. Enable is not
  // repeatable either — a second request finds the emailed code spent by the
  // first — and a send during an enable retires the code being checked, so the
  // two latches also keep each other out.
  const sendingEmailCode = React.useRef(false)
  const enabling = React.useRef(false)
  // The code goes only to a confirmed address. A provider sign-in whose address
  // differs from the account's leaves the account's own unconfirmed, so the step
  // offers to confirm it first rather than a send that can only be refused.
  const [recipientUnavailable, setRecipientUnavailable] = React.useState(false)
  const [confirmAddressOpen, setConfirmAddressOpen] = React.useState(false)
  const addressUnconfirmed =
    Boolean(account.id && account.email) &&
    (account.emailConfirmed === false || recipientUnavailable)

  const clearSetup = () => {
    setup_set(undefined)
    setCode("")
    setEmailStep(false)
    setEmailCode("")
    setEmailCodeSent(undefined)
    setRecipientUnavailable(false)
    setProofCode("")
    setProofSent(undefined)
  }

  // The X02 mailbox code is asked only while the server wants it and the proof that
  // the emailed code may go is not itself an emailed code.
  const needsMailboxCode = emailStep && !(replacing && !proofIsRecoveryCode)

  /*
   * One answer to a failure for setup, the email code and enable, keyed by the
   * published code — never by the status: TwoFactor.LockedOut is a 403 as well,
   * and only a stale sign-in is fixed by a proof of the person, which then sends
   * the refused request again (`again`), with what was typed.
   */
  const onTwoFactorError = (error: unknown, again: () => void) => {
    const codes = getErrorCodes(error)
    if (codes.includes("Auth.ReauthenticationRequired")) {
      setResume(() => again)
      return
    }

    toast.error(getErrorMessage(error))

    // A setting changed after setup: the server now wants the emailed code.
    if (codes.includes("TwoFactor.EmailCodeRequired")) {
      setEmailStep(true)
    }

    // The address was not confirmed after all: offer to confirm it.
    if (codes.includes("TwoFactor.EmailCodeRecipientUnavailable")) {
      setRecipientUnavailable(true)
    }

    // The account's factor is the emailed code: the app replaces it only with a
    // proof that it may go.
    if (codes.includes("TwoFactor.ReplacementProofRequired")) {
      setReplacing(true)
    }

    if (STALE_TWO_FACTOR_CODES.some((stale) => codes.includes(stale))) {
      clearSetup()
      onStale?.()
    }
  }

  const setupMutation = useMutation({
    // The answer holds a secret (recovery codes or a new key): never kept
    // in the mutation cache once the component is done with it.
    gcTime: 0,
    mutationFn: () => unwrap(api.POST("/api/v1/auth/2fa/setup")),
    onSuccess: (data) => {
      setup_set(data)
      setCode("")
      // An API without the member (an older build) needs no email step.
      setEmailStep(data?.emailCodeRequired === true)
      setEmailCode("")
      setEmailCodeSent(undefined)
    },
    onError: (error) => onTwoFactorError(error, () => setupMutation.mutate()),
  })

  const sendEmailCodeMutation = useMutation({
    mutationFn: () => unwrap(api.POST("/api/v1/auth/2fa/email-code")),
    onSuccess: (data) => {
      // Email was switched off, or the rule, since setup: no code is needed.
      if (data?.emailCodeRequired !== true) {
        setEmailStep(false)
        setEmailCodeSent(undefined)
        return
      }
      setEmailCodeSent({
        sentTo: data.sentTo ?? "",
        minutes: minutesUntil(data.expiresAt),
      })
      // The send retired any earlier code, so one typed from an older email
      // could only fail — and count against the five tries.
      setEmailCode("")
    },
    onError: (error) => onTwoFactorError(error, () => sendEmailCode()),
  })

  // The code that lets the emailed factor go: the switch-off's own send, which
  // answers 202 with where it went.
  const sendProofMutation = useMutation({
    mutationFn: async () => {
      const { data, error } = await api.POST("/api/v1/auth/2fa/email/disable", {
        body: {},
      })
      if (error) throw error
      // Asked without a code, the answer is the 202 that says where the code went;
      // the generated type also allows the 204 a switch-off answers, hence the cast.
      return data as
        | {
            maskedEmail?: string | null
            expiresAt?: string | null
            sendsRemaining?: number | string | null
          }
        | undefined
    },
    onSuccess: (data) => {
      setProofSent({
        sentTo: data?.maskedEmail ?? "",
        minutes: minutesUntil(data?.expiresAt),
        sendsRemaining: Number(data?.sendsRemaining ?? 0),
      })
      setProofCode("")
    },
    onError: (error) => onTwoFactorError(error, () => sendProof()),
  })

  const sendProof = () => {
    if (sendingEmailCode.current || enabling.current) return
    sendingEmailCode.current = true
    sendProofMutation.mutate(undefined, {
      onSettled: () => {
        sendingEmailCode.current = false
      },
    })
  }

  const sendEmailCode = () => {
    if (sendingEmailCode.current || enabling.current) return
    sendingEmailCode.current = true
    sendEmailCodeMutation.mutate(undefined, {
      onSettled: () => {
        sendingEmailCode.current = false
      },
    })
  }

  const enableMutation = useMutation({
    // The answer holds a secret (recovery codes or a new key): never kept
    // in the mutation cache once the component is done with it.
    gcTime: 0,
    mutationFn: () =>
      unwrap(
        api.POST("/api/v1/auth/2fa/enable", {
          body: {
            code,
            ...(needsMailboxCode ? { emailCode } : {}),
            ...(replacing
              ? {
                  replacementProofCode: proofCode,
                  replacementProofIsRecoveryCode: proofIsRecoveryCode,
                }
              : {}),
          },
        })
      ),
    onSuccess: (data) => {
      toast.success(t("profile.twoFactorEnabledToast"))
      clearSetup()
      onEnabled(data?.recoveryCodes ?? [])
    },
    onError: (error) => onTwoFactorError(error, () => enable()),
  })

  const enable = () => {
    if (enabling.current || sendingEmailCode.current) return
    enabling.current = true
    enableMutation.mutate(undefined, {
      onSettled: () => {
        enabling.current = false
      },
    })
  }

  return (
    <>
      {setup ? (
        <div className="flex max-w-md flex-col gap-3">
          <AuthenticatorKeyPanel
            secret={setup}
            description={t("profile.setupTwoFactorBody")}
          />
          {replacing ? (
            <>
              <Alert>
                <AlertTitle>{t("profile.replaceEmailCodeTitle")}</AlertTitle>
                <AlertDescription>
                  {t("profile.replaceEmailCodeBody")}
                </AlertDescription>
              </Alert>
              <OneTimeCodeField
                id="replacement-proof"
                label={
                  proofIsRecoveryCode
                    ? t("auth.recoveryCode")
                    : t("profile.replaceEmailCodeProof")
                }
                value={proofCode}
                onChange={setProofCode}
                recovery={proofIsRecoveryCode}
                autoComplete="off"
              >
                <FieldDescription aria-live="polite">
                  {proofIsRecoveryCode
                    ? t("profile.replaceEmailCodeRecoveryHint")
                    : proofSent
                      ? [
                          t("profile.twoFactorEmailCodeSentTo", {
                            email: proofSent.sentTo,
                          }),
                          proofSent.minutes === undefined
                            ? null
                            : t("profile.twoFactorEmailCodeExpiresIn", {
                                minutes: proofSent.minutes,
                              }),
                        ]
                          .filter(Boolean)
                          .join(" ")
                      : t("profile.replaceEmailCodeProofHint")}
                </FieldDescription>
                {/* None left: no resend, which could only be refused. */}
                {proofIsRecoveryCode || proofSent?.sendsRemaining === 0 ? null : (
                  <Button
                    type="button"
                    variant="secondary"
                    size="sm"
                    className="w-fit"
                    onClick={sendProof}
                    disabled={
                      sendProofMutation.isPending || enableMutation.isPending
                    }
                  >
                    {sendProofMutation.isPending ? (
                      <Spinner data-icon="inline-start" />
                    ) : null}
                    {proofSent
                      ? t("profile.twoFactorEmailCodeResend")
                      : t("profile.twoFactorEmailCodeSend")}
                  </Button>
                )}
                <Button
                  type="button"
                  variant="link"
                  className="w-fit px-0 text-muted-foreground"
                  onClick={() => {
                    setProofIsRecoveryCode((previous) => !previous)
                    setProofCode("")
                  }}
                >
                  {proofIsRecoveryCode
                    ? t("profile.replaceEmailCodeUseEmail")
                    : t("auth.useRecoveryCode")}
                </Button>
              </OneTimeCodeField>
            </>
          ) : null}
          {needsMailboxCode && addressUnconfirmed ? (
            <Alert>
              <AlertTitle>
                {t("profile.twoFactorEmailUnconfirmedTitle")}
              </AlertTitle>
              <AlertDescription>
                <p>{t("profile.twoFactorEmailUnconfirmed")}</p>
                {/* secondary, not outline: outline sets no text colour and
                    would inherit the description's muted one, reading as
                    disabled. */}
                <Button
                  variant="secondary"
                  size="sm"
                  onClick={() => setConfirmAddressOpen(true)}
                >
                  {t("profile.twoFactorEmailConfirm")}
                </Button>
              </AlertDescription>
            </Alert>
          ) : null}
          {needsMailboxCode && !addressUnconfirmed ? (
            <OneTimeCodeField
              id="enable-email-code"
              label={t("profile.twoFactorEmailCode")}
              value={emailCode}
              onChange={setEmailCode}
              // "one-time-code" stays on the app-code field alone: with two, a
              // password manager filling the authenticator code picks the
              // first one, which is this.
              autoComplete="off"
            >
              {/* Says where the code went — the address it was sent to — so a
                  code that does not arrive can be told from one sent elsewhere. */}
              <FieldDescription aria-live="polite">
                {emailCodeSent
                  ? [
                      t("profile.twoFactorEmailCodeSentTo", {
                        email: emailCodeSent.sentTo,
                      }),
                      emailCodeSent.minutes === undefined
                        ? null
                        : t("profile.twoFactorEmailCodeExpiresIn", {
                            minutes: emailCodeSent.minutes,
                          }),
                    ]
                      .filter(Boolean)
                      .join(" ")
                  : t("profile.twoFactorEmailCodeHint")}
              </FieldDescription>
              <Button
                type="button"
                variant="secondary"
                size="sm"
                className="w-fit"
                onClick={sendEmailCode}
                disabled={
                  sendEmailCodeMutation.isPending || enableMutation.isPending
                }
              >
                {sendEmailCodeMutation.isPending ? (
                  <Spinner data-icon="inline-start" />
                ) : null}
                {emailCodeSent
                  ? t("profile.twoFactorEmailCodeResend")
                  : t("profile.twoFactorEmailCodeSend")}
              </Button>
            </OneTimeCodeField>
          ) : null}
          <FieldGroup>
            <OneTimeCodeField
              id="enable-code"
              label={t("auth.twoFactorCode")}
              value={code}
              onChange={setCode}
            />
            <Button
              className="w-fit"
              onClick={enable}
              disabled={
                !code ||
                (needsMailboxCode && (addressUnconfirmed || !emailCode)) ||
                (replacing && !proofCode) ||
                enableMutation.isPending ||
                sendEmailCodeMutation.isPending ||
                sendProofMutation.isPending
              }
            >
              {enableMutation.isPending ? <Spinner /> : null}
              {t("auth.verify")}
            </Button>
          </FieldGroup>
        </div>
      ) : (
        <Button
          className="w-fit"
          onClick={() => setupMutation.mutate()}
          disabled={setupMutation.isPending}
        >
          {setupMutation.isPending ? <Spinner /> : null}
          {t("profile.enableTwoFactor")}
        </Button>
      )}

      {/* Mounted only while needed, so closing it resets it. Nothing here was lost: the
          page stays as it was under it, and the proof sends the refused request again —
          setup, a code's send or Enable — with what was typed, once. */}
      {resume ? (
        <ReauthenticateDialog
          open
          onOpenChange={(open) => !open && setResume(null)}
          passkey={passkeyOnly}
          onSignInAgain={onSignInAgain}
          onProved={() => resume()}
        />
      ) : null}

      {/* The account's own address, confirmed through the user-id path: it
          answers 204 and signs nobody in a second time. */}
      {confirmAddressOpen && account.id && account.email ? (
        <VerifyEmailDialog
          open
          onOpenChange={setConfirmAddressOpen}
          email={account.email}
          userId={account.id}
          onVerified={() => {
            setRecipientUnavailable(false)
            onStale?.()
          }}
        />
      ) : null}
    </>
  )
}

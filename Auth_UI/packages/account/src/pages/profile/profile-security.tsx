import { zodResolver } from "@hookform/resolvers/zod"
import { useMutation, useQueryClient } from "@tanstack/react-query"
import { ShieldCheck } from "lucide-react"
import * as React from "react"
import { useForm } from "react-hook-form"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"
import { z } from "zod"

import { OneTimeCodeField } from "@authsystem/ui/common/one-time-code-field"
import { SecretRevealDialog } from "@authsystem/ui/common/secret-reveal-dialog"
import { Badge } from "@authsystem/ui/badge"
import { Button } from "@authsystem/ui/button"
import {
  Card,
  CardContent,
  CardDescription,
  CardFooter,
  CardHeader,
  CardTitle,
} from "@authsystem/ui/card"
import {
  Field,
  FieldDescription,
  FieldGroup,
  FieldLegend,
  FieldSeparator,
  FieldSet,
} from "@authsystem/ui/field"
import {
  Form,
  FormControl,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@authsystem/ui/form"
import { Input } from "@authsystem/ui/input"
import { api } from "@authsystem/api/client"
import { PasswordField } from "@authsystem/auth/password-field"
import {
  applyPasswordServerErrors,
  passwordSchema,
} from "@authsystem/auth/password-rules"
import { ReauthenticateDialog, type ReauthenticationProof } from "@authsystem/auth/reauthenticate-dialog"
import { RemovePasswordCard } from "./remove-password-card"
import {
  clearRecoveryCodeSignIn,
  hasRecoveryCodeSignIn,
} from "@authsystem/auth/recovery-code-notice"
import { SetPasswordPanel } from "@authsystem/auth/set-password-panel"
import { STALE_TWO_FACTOR_CODES } from "@authsystem/auth/two-factor-codes"
import { TwoFactorEnrollment } from "@authsystem/auth/two-factor-enrollment"
import { getErrorCodes, getErrorMessage } from "@authsystem/api/errors"
import { usePasswordPolicy } from "@authsystem/api/password-policy"
import type { Schemas } from "@authsystem/api/types"
import { Spinner } from "@authsystem/ui/spinner"

import {
  RecoveryCodesNotice,
  RegenerateRecoveryCodesDialog,
  ReplaceAuthenticatorDialog,
} from "./two-factor-maintenance"
import { useRecoveryCodesRemaining } from "./two-factor-status"
import { AccessRecoveryWarnings } from "./access-recovery-warnings"
import { EmailCodeCard } from "./email-code-card"
import { usePasskeys } from "./passkey-list"
import { PasskeysCard } from "./passkeys-card"

function ChangePasswordCard({ email }: { email?: string | null }) {
  const { t } = useTranslation()
  const { policy } = usePasswordPolicy()

  const schema = z
    .object({
      currentPassword: z.string().min(1, t("validation.required")),
      newPassword: passwordSchema(policy),
      confirmNewPassword: z.string().min(1, t("validation.required")),
    })
    .refine((data) => data.newPassword === data.confirmNewPassword, {
      message: t("validation.passwordMismatch"),
      path: ["confirmNewPassword"],
    })

  const form = useForm<z.infer<typeof schema>>({
    resolver: zodResolver(schema),
    defaultValues: {
      currentPassword: "",
      newPassword: "",
      confirmNewPassword: "",
    },
  })

  const mutation = useMutation({
    mutationFn: async (values: z.infer<typeof schema>) => {
      const { error } = await api.POST("/api/v1/Auth/change-password", {
        // terminateSessions is deliberately NOT sent. Omitting it leaves the
        // decision to the operator's Session:TerminateSessionsOnPasswordChange
        // setting, which defaults to true. Sending false overrode that switch
        // outright, so the console offered "sign out everywhere on password
        // change", showed it turned on, and every other browser stayed signed
        // in — the reset page never sent it, which is why only reset worked.
        body: values,
      })
      if (error) throw error
    },
    onSuccess: () => {
      toast.success(t("profile.passwordChanged"))
      form.reset()
    },
    onError: (error) => {
      if (!applyPasswordServerErrors(form, "newPassword", error)) {
        toast.error(getErrorMessage(error))
      }
    },
  })

  return (
    <Card>
      <CardHeader>
        <CardTitle className="text-base">
          {t("profile.changePassword")}
        </CardTitle>
      </CardHeader>
      <CardContent>
        <Form {...form}>
          <form
            onSubmit={form.handleSubmit((values) => mutation.mutate(values))}
          >
            <FieldGroup className="max-w-md">
              <FormField
                control={form.control}
                name="currentPassword"
                render={({ field }) => (
                  <FormItem>
                    <FormLabel>{t("auth.currentPassword")}</FormLabel>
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
              <PasswordField
                control={form.control}
                name="newPassword"
                label={t("auth.newPassword")}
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
                className="w-fit"
                disabled={mutation.isPending}
              >
                {mutation.isPending ? (
                  <Spinner />
                ) : null}
                {t("profile.changePassword")}
              </Button>
            </FieldGroup>
          </form>
        </Form>
      </CardContent>
      {/* The way out for somebody who does not know the current password (S14):
          outside the form, so it neither submits nor clears it. */}
      {email ? (
        <CardFooter>
          <SetPasswordPanel
            email={email}
            body={t("auth.forgotCurrentPassword")}
            variant="outline"
          />
        </CardFooter>
      ) : null}
    </Card>
  )
}

function TwoFactorCard({
  me,
  passkeysRun = false,
}: {
  me: Schemas["UserDto"]
  /** Passkeys run here (their list answered): a passkey account binds the app with it. */
  passkeysRun?: boolean
}) {
  const { t } = useTranslation()
  const queryClient = useQueryClient()
  // The authenticator app itself (S24): the account flag also says "on" for an
  // emailed code, whose card is its own. An API that does not send the member
  // (an older build) has the app as the only factor, so its flag is the answer.
  const enabled = me.totpEnabled ?? Boolean(me.twoFactorEnabled)
  // A policy keeps the app (S08): its switch-off would be refused, so the card says
  // why instead of offering it (review of #107).
  const keptByPolicy = me.twoFactorRequiredByPolicy === true
  // So would it be for whoever administers the platform without a password: the
  // mailbox alone would open the account. A password first, then the app may go.
  const needsPasswordFirst =
    me.hasPassword === false && (me.permissions?.length ?? 0) > 0
  const replacesEmailCode = me.emailCodeEnabled === true

  const [disableCode, setDisableCode] = React.useState("")
  // A recovery code switches the factor off for a user whose phone is gone.
  const [useRecoveryCode, setUseRecoveryCode] = React.useState(false)
  const [recoveryCodes, setRecoveryCodes] = React.useState<string>()
  // Open with the reason it is shown for: the recency every change needs (the
  // window's own text), or, for new codes and a new app, a recent proof of two
  // factors; and what goes on once it is given, when the page still holds it.
  const [reauthenticate, setReauthenticate] = React.useState<{
    description?: string
    onProved?: (proof: ReauthenticationProof) => void
  }>()
  const [regenerateOpen, setRegenerateOpen] = React.useState(false)
  const [replaceOpen, setReplaceOpen] = React.useState(false)

  // AM-S08-1: the count of recovery codes left, and the notice a sign-in with a
  // recovery code leaves — read once, cleared once shown.
  const remaining = useRecoveryCodesRemaining(me, enabled)
  const [signedInWithRecoveryCode, setSignedInWithRecoveryCode] =
    React.useState(() => hasRecoveryCodeSignIn(me.id))
  React.useEffect(() => {
    if (signedInWithRecoveryCode) clearRecoveryCodeSignIn(me.id)
  }, [signedInWithRecoveryCode, me.id])

  const invalidateMe = () => queryClient.invalidateQueries({ queryKey: ["me"] })

  // New codes from either dialog: shown once, and the warning that led there is
  // answered.
  const showNewCodes = (codes: string[]) => {
    setRegenerateOpen(false)
    setReplaceOpen(false)
    setSignedInWithRecoveryCode(false)
    void invalidateMe()
    if (codes.length) setRecoveryCodes(codes.join("\n"))
  }

  // A dialog asked for a proof stays open under the window, with what was typed, and goes on from
  // the proof by itself (D-152-5, REVIEW-FIXES 152 F26, F27): the dialog knows what it held, and
  // what a proof with the app's code leaves unusable.
  const changeHandlers = {
    onReauthenticate: (resume: (proof: ReauthenticationProof) => void) =>
      setReauthenticate({
        description: t("profile.twoFactorChangeNeedsRecentSignIn"),
        onProved: resume,
      }),
    onStale: () => void invalidateMe(),
  }

  /*
   * One answer to a failure of disable, keyed by the published code — never by
   * the status: TwoFactor.LockedOut is a 403 as well, and only a stale sign-in can
   * be fixed by signing in again. Switching it on answers its own failures
   * (TwoFactorEnrollment).
   */
  const onDisableError = (error: unknown) => {
    const codes = getErrorCodes(error)
    if (codes.includes("Auth.ReauthenticationRequired")) {
      // The guard refused before the code was counted, so it can be sent again as it is: unless
      // the proof just spent the app's time step, which no code up to it can pass.
      setReauthenticate({
        onProved: ({ spentAppCode }) => {
          if (spentAppCode && !useRecoveryCode) {
            setDisableCode("")
            toast.info(t("profile.twoFactorNextCode"))
          } else {
            disableMutation.mutate()
          }
        },
      })
      return
    }

    toast.error(getErrorMessage(error))

    if (STALE_TWO_FACTOR_CODES.some((stale) => codes.includes(stale))) {
      void invalidateMe()
    }
  }

  const disableMutation = useMutation({
    mutationFn: async () => {
      const { error } = await api.POST("/api/v1/auth/2fa/disable", {
        body: { code: disableCode, useRecoveryCode },
      })
      if (error) throw error
    },
    onSuccess: () => {
      toast.success(t("profile.twoFactorDisabledToast"))
      setDisableCode("")
      setUseRecoveryCode(false)
      void invalidateMe()
    },
    onError: onDisableError,
  })

  const toggleRecoveryCode = () => {
    setUseRecoveryCode((previous) => !previous)
    setDisableCode("")
  }

  return (
    <Card>
      <CardHeader>
        <CardTitle className="flex items-center gap-2 text-base">
          <ShieldCheck className="size-4" />
          {t("profile.twoFactor")}
          <Badge variant={enabled ? "default" : "secondary"}>
            {enabled ? t("common.enabled") : t("common.disabled")}
          </Badge>
        </CardTitle>
        <CardDescription>
          {enabled
            ? t("profile.twoFactorEnabled")
            : t("profile.twoFactorDisabled")}
          {remaining !== null
            ? ` ${t("profile.recoveryCodesRemaining", { count: remaining })}`
            : null}
        </CardDescription>
      </CardHeader>
      <CardContent className="flex flex-col gap-4">
        {enabled ? (
          <FieldGroup className="max-w-md">
            <RecoveryCodesNotice
              remaining={remaining}
              signedInWithRecoveryCode={signedInWithRecoveryCode}
              onRegenerate={() => setRegenerateOpen(true)}
            />
            <Field orientation="horizontal" className="flex-wrap">
              <Button variant="outline" onClick={() => setRegenerateOpen(true)}>
                {t("profile.regenerateRecoveryCodes")}
              </Button>
              <Button variant="outline" onClick={() => setReplaceOpen(true)}>
                {t("profile.replaceAuthenticator")}
              </Button>
            </Field>
            <FieldSeparator />
            {keptByPolicy || needsPasswordFirst ? (
              <p
                className="text-sm text-muted-foreground"
                data-testid={
                  keptByPolicy
                    ? "two-factor-required-by-policy"
                    : "two-factor-needs-password"
                }
              >
                {keptByPolicy
                  ? t("profile.twoFactorRequiredByPolicy")
                  : t("profile.twoFactorNeedsPassword")}
              </p>
            ) : (
            <>
            <OneTimeCodeField
              id="disable-code"
              label={
                useRecoveryCode
                  ? t("auth.recoveryCode")
                  : t("auth.twoFactorCode")
              }
              value={disableCode}
              onChange={setDisableCode}
              recovery={useRecoveryCode}
            >
              <FieldDescription>
                {t("profile.twoFactorDisableSignsOutOthers")}
              </FieldDescription>
            </OneTimeCodeField>
            <Field orientation="horizontal">
              <Button
                variant="destructive"
                onClick={() => disableMutation.mutate()}
                disabled={!disableCode || disableMutation.isPending}
              >
                {disableMutation.isPending ? (
                  <Spinner />
                ) : null}
                {t("profile.disableTwoFactor")}
              </Button>
              <Button
                type="button"
                variant="link"
                className="text-muted-foreground"
                onClick={toggleRecoveryCode}
              >
                {useRecoveryCode
                  ? t("auth.useAuthenticatorCode")
                  : t("auth.useRecoveryCode")}
              </Button>
            </Field>
            </>
            )}
          </FieldGroup>
        ) : (
          <TwoFactorEnrollment
            // Re-mounted when the account's factor changes, so the replacement
            // step follows the emailed code being switched on or off.
            key={replacesEmailCode ? "replaces-email-code" : "first-factor"}
            account={me}
            replacesEmailCode={replacesEmailCode}
            onEnabled={(codes) => {
              void invalidateMe()
              if (codes.length) setRecoveryCodes(codes.join("\n"))
            }}
            onStale={() => void invalidateMe()}
            passkeyOnly={
              passkeysRun && me.qualifyingMfa === true && me.totpEnabled !== true
            }
          />
        )}
      </CardContent>

      {/* Outside the branch above: the account refetch that flips the card to
          "enabled" must not take the codes away before they are saved. */}
      <SecretRevealDialog
        open={Boolean(recoveryCodes)}
        onOpenChange={(open) => !open && setRecoveryCodes(undefined)}
        title={t("profile.recoveryCodesTitle")}
        description={t("profile.recoveryCodesBody")}
        value={recoveryCodes ?? ""}
        multiline
      />

      {/* Mounted only while open, so closing one resets it. */}
      {regenerateOpen ? (
        <RegenerateRecoveryCodesDialog
          onOpenChange={setRegenerateOpen}
          onRegenerated={showNewCodes}
          {...changeHandlers}
        />
      ) : null}
      {replaceOpen ? (
        <ReplaceAuthenticatorDialog
          onOpenChange={setReplaceOpen}
          onReplaced={showNewCodes}
          {...changeHandlers}
        />
      ) : null}

      {/* Mounted only while needed, so closing it resets it. */}
      {reauthenticate ? (
        <ReauthenticateDialog
          open
          onOpenChange={(open) => !open && setReauthenticate(undefined)}
          description={reauthenticate.description}
          onProved={reauthenticate.onProved}
        />
      ) : null}
    </Card>
  )
}

function SetPasswordCard({ email }: { email: string }) {
  const { t } = useTranslation()

  return (
    <Card>
      <CardHeader>
        <CardTitle className="text-base">{t("profile.setPassword")}</CardTitle>
      </CardHeader>
      <CardContent>
        <SetPasswordPanel email={email} />
      </CardContent>
    </Card>
  )
}

export function ProfileSecurity({ me }: { me: Schemas["UserDto"] }) {
  const { t } = useTranslation()
  /*
   * An account created by signing in with Google has no password, so the change
   * form below asked it for a current password it could never supply - the form
   * was not merely awkward, it was unsubmittable. `hasPassword` has been on
   * UserDto and on this very query all along with nothing reading it.
   *
   * Compared against `false` rather than negated: the generated type marks it
   * optional, so an API that stops sending it would otherwise hide the change
   * form from everyone. Failing back to the change form is the safe direction.
   */
  const hasNoPassword = me.hasPassword === false && Boolean(me.email)
  // S20: null while passkeys do not run here, and the section reads as before.
  const passkeys = usePasskeys()
  const passkeysRun = passkeys.data != null

  return (
    <div className="flex flex-col gap-6">
      <AccessRecoveryWarnings me={me} passkeys={passkeys.data} />
      {hasNoPassword ? (
        <SetPasswordCard email={me.email!} />
      ) : (
        <>
          <ChangePasswordCard email={me.email} />
          <RemovePasswordCard me={me} />
        </>
      )}
      {/* One section for the second step as a whole (OI-243, D-243 (3)), holding
          its two methods; each card keeps its own behaviour. */}
      {/* min-w-0: a fieldset is as wide as its widest content by default. */}
      <FieldSet className="min-w-0">
        <FieldLegend>{t("profile.twoStepVerification")}</FieldLegend>
        <FieldDescription>
          {passkeysRun
            ? t("profile.twoStepVerificationBodyWithPasskeys")
            : t("profile.twoStepVerificationBody")}
        </FieldDescription>
        {/* The safest first; nothing at all while passkeys do not run. */}
        <PasskeysCard me={me} passkeys={passkeys} />
        <TwoFactorCard me={me} passkeysRun={passkeysRun} />
        <EmailCodeCard me={me} />
      </FieldSet>
    </div>
  )
}

import { zodResolver } from "@hookform/resolvers/zod"
import { Info } from "lucide-react"
import * as React from "react"
import { useForm } from "react-hook-form"
import { useTranslation } from "react-i18next"
import { Link, useLocation, useNavigate } from "react-router-dom"
import { toast } from "sonner"
import { z } from "zod"

import { privacyPolicyUrl } from "@authsystem/api/env"
import { getErrorCodes, getErrorMessage } from "@authsystem/api/errors"
import { Alert, AlertDescription } from "@authsystem/ui/alert"
import { AuthLayout } from "@authsystem/ui/auth-layout"
import { useSignInOptions } from "@authsystem/ui/branding"
import { Button } from "@authsystem/ui/button"
import { FieldGroup } from "@authsystem/ui/field"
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

import { useBotCheck } from "@authsystem/auth/bot-defense/bot-check"
import { startSignUpCode } from "@authsystem/auth/email-code"
import { ExternalProviders } from "@authsystem/auth/external/external-providers"
import { useFlowBranding } from "@authsystem/auth/flow-branding"
import { PasskeyRequiredProvider } from "@authsystem/auth/passkey/passkey-required"
import { useReloadOnRestore } from "@authsystem/auth/reload-on-restore"
import { getValidReturnTo } from "@authsystem/auth/return-to"
import { isSignInOnly } from "@authsystem/auth/sign-in-only"

import { savePendingRegistration } from "./registration-flow"

const EMAIL_RE = /^[^\s@]+@[^\s@]+\.[^\s@]+$/

/**
 * First of the three sign-up screens: the address, and nothing else.
 *
 * Nothing about the person is asked for until the address has proven itself
 * with the code the server mails to it, so a form here that took a name and a
 * password would only be collecting what the server will refuse to store. The
 * server answers this request identically for every address — free, already
 * registered, or reserved — and so does this screen: every address goes on to
 * the code screen. The message differs, seen only by the mailbox's holder: a
 * registration code, a sign-in code for an address that already has an account
 * (the code screen then signs it in, OI-215), or a notice.
 *
 * The provider buttons sit OUTSIDE the form on purpose. A Google or Apple
 * identity proves its own mailbox and skips the code entirely.
 *
 * Where a sign-up cannot happen the page says so and points to the sign-in
 * (REVIEW 110 F10, F1): before an address is typed when the public options say
 * sign-up is closed — a hint, possibly from a cached copy, while the server
 * still answers every address alike — and once the server refuses the start
 * because it sends no email, since then no code could reach anyone. A payload
 * that says nothing of email is never read as "email off".
 *
 * Back to this page asks the server again rather than reviving it (OI-150).
 */
export function RegisterPage() {
  useReloadOnRestore()
  const { t, i18n } = useTranslation()
  const navigate = useNavigate()
  // A pending authorize request rides in the query string across all three
  // screens; each link and navigation carries it forward unchanged.
  const { search } = useLocation()
  const returnTo = getValidReturnTo(search)
  const { layout: appHeader } = useFlowBranding({ returnTo })
  // A phone app's request: nothing links here from it, and a typed address
  // finds the same closed door, without the providers.
  const signInOnly = isSignInOnly(returnTo)
  const signInOptions = useSignInOptions()
  const [noEmail, setNoEmail] = React.useState(false)
  // S13: the sign-up starts with a code start, which carries the bot check's token.
  const botCheck = useBotCheck("email-code")
  const unavailable =
    signInOnly || signInOptions?.selfRegistrationOpen === false
      ? "closed"
      : noEmail
        ? "noEmail"
        : null

  const schema = z.object({
    email: z
      .string()
      .trim()
      .min(1, t("validation.required"))
      .regex(EMAIL_RE, t("validation.email")),
  })

  const form = useForm<z.infer<typeof schema>>({
    resolver: zodResolver(schema),
    defaultValues: { email: "" },
  })

  const onSubmit = async (values: z.infer<typeof schema>) => {
    const bot = await botCheck.prepare("email-code")
    if (!bot.proceed) return
    try {
      // The sign-in page's start (OI-215): an address that already has an
      // account receives a sign-in code, and the code screen signs it in.
      savePendingRegistration(
        await startSignUpCode(values.email, i18n.language, bot.token)
      )
      navigate({ pathname: "/register/verify", search })
    } catch (error) {
      if (getErrorCodes(error).includes("User.EmailCodeSignInUnavailable")) {
        setNoEmail(true)
        return
      }
      toast.error(getErrorMessage(error))
    } finally {
      if (bot.token) botCheck.spent()
    }
  }

  // The provider's account signs in with its passkey alone (D-S20-4 (ii-s)): the
  // sign-in page has the passkey, and a toast here would go with nothing offered.
  const providers = signInOnly ? null : (
    <PasskeyRequiredProvider
      onPasskeyRequired={() =>
        navigate(
          { pathname: "/login", search },
          { state: { email: form.getValues("email") } }
        )
      }
    >
      <ExternalProviders recoveryPath="/account-recovery" />
    </PasskeyRequiredProvider>
  )

  if (unavailable) {
    return (
      <AuthLayout
        title={t(
          unavailable === "closed"
            ? "auth.registerClosedTitle"
            : "auth.registerTitle"
        )}
        {...appHeader}
      >
        <div className="flex flex-col gap-4">
          <Alert data-testid="register-unavailable">
            <Info />
            <AlertDescription>
              {t(
                unavailable === "closed"
                  ? "auth.registerClosed"
                  : "auth.registerUnavailable"
              )}
            </AlertDescription>
          </Alert>
          <Button asChild className="w-full">
            <Link to={{ pathname: "/login", search }}>{t("auth.signIn")}</Link>
          </Button>
        </div>
        {/* Google and Apple have their own switch (Registration:AllowExternalProvisioning),
            and neither needs email: their door stays where it always was. */}
        {providers}
      </AuthLayout>
    )
  }

  return (
    <AuthLayout
      title={t("auth.registerTitle")}
      subtitle={t("auth.registerSubtitle")}
      {...appHeader}
      footer={
        <span>
          {t("auth.haveAccount")}{" "}
          <Link
            to={{ pathname: "/login", search }}
            className="underline-offset-4 hover:underline"
          >
            {t("auth.signIn")}
          </Link>
        </span>
      }
      // GDPR Art. 13(1) fixes the disclosure at the moment personal data is
      // obtained, and registration is that moment — this page offered no route
      // to the notice at all. A bare link, not a combined "I have read and
      // agree" box: KVKK principle decision 2026/347 requires the disclosure to
      // be separate from consent, and permits asking only for confirmation of
      // reading, never approval of its content.
      pageFooter={
        <a
          href={privacyPolicyUrl(i18n.language)}
          className="underline-offset-4 hover:underline"
        >
          {t("auth.privacyPolicy")}
        </a>
      }
    >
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
                      autoComplete="username"
                      autoFocus
                      placeholder="name@example.com"
                      dir="ltr"
                      {...field}
                    />
                  </FormControl>
                  <FormDescription>{t("auth.registerEmailHint")}</FormDescription>
                  <FormMessage />
                </FormItem>
              )}
            />
            {botCheck.field}
            <Button
              type="submit"
              className="w-full"
              disabled={form.formState.isSubmitting}
            >
              {form.formState.isSubmitting ? (
                <>
                  <Spinner data-icon="inline-start" />
                  {t("auth.sendingCode")}
                </>
              ) : (
                t("auth.sendCode")
              )}
            </Button>
          </FieldGroup>
        </form>
      </Form>
      {providers}
    </AuthLayout>
  )
}

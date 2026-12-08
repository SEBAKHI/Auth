import { CookieIcon, TriangleAlert } from "lucide-react"
import { useTranslation } from "react-i18next"

import { Alert, AlertDescription } from "@authsystem/ui/alert"
import { Button } from "@authsystem/ui/button"

import { COOKIE_ADVICE_AFTER, useNonceRefusals } from "./nonce-refusals"

/**
 * The email exit, named only where the page has one a person can always complete. The
 * recovery page (the buttons in capture mode) asks for a password there, which an account
 * that signs in only with Google or Apple does not have: naming it would be a dead end.
 */
function useWithEmailExit(capture: boolean) {
  const { t } = useTranslation()
  return (text: string) =>
    capture ? text : `${text} ${t("auth.externalNonceEmailFallback")}`
}

/**
 * The server could not hand out a sign-in nonce (refused twice, or unreachable), so the
 * provider was not opened: a person who went on would only be refused after choosing an
 * account. Says so, and offers the same button again, which asks anew.
 */
export function NonceUnavailableNotice({
  provider,
  onRetry,
  capture = false,
}: {
  provider: string
  onRetry: () => void
  /** The buttons hand the credential to the page (the recovery page): no email exit. */
  capture?: boolean
}) {
  const { t } = useTranslation()
  const withEmailExit = useWithEmailExit(capture)
  return (
    <Alert className="w-80" data-testid="external-nonce-unavailable">
      <TriangleAlert />
      <AlertDescription>
        {withEmailExit(t("auth.externalNonceUnavailable", { provider }))}
        <Button type="button" variant="outline" size="sm" onClick={onRetry}>
          {t("common.retry")}
        </Button>
      </AlertDescription>
    </Alert>
  )
}

/**
 * From the second refusal of the nonce in a row: this browser is not keeping the sign-in
 * cookie for this site, so another try would fail the same way. Names what helps: allowing
 * the cookie, or, where the page has one, the email sign-in on this same page.
 */
export function NonceCookieAdvice({ capture = false }: { capture?: boolean }) {
  const { t } = useTranslation()
  const withEmailExit = useWithEmailExit(capture)
  const refusals = useNonceRefusals()
  if (refusals < COOKIE_ADVICE_AFTER) return null
  return (
    <Alert data-testid="external-nonce-cookie-blocked">
      <CookieIcon />
      <AlertDescription>
        {withEmailExit(t("auth.externalNonceCookieBlocked"))}
      </AlertDescription>
    </Alert>
  )
}

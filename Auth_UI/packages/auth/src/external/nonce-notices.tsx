import { CookieIcon, TriangleAlert } from "lucide-react"
import { useTranslation } from "react-i18next"

import { Alert, AlertDescription } from "@authsystem/ui/alert"
import { Button } from "@authsystem/ui/button"

import { COOKIE_ADVICE_AFTER, useNonceRefusals } from "./nonce-refusals"

/**
 * The server could not hand out a sign-in nonce (refused twice, or unreachable), so the
 * provider was not opened: a person who went on would only be refused after choosing an
 * account. Says so, and offers the same button again, which asks anew.
 */
export function NonceUnavailableNotice({
  provider,
  onRetry,
}: {
  provider: string
  onRetry: () => void
}) {
  const { t } = useTranslation()
  return (
    <Alert className="w-80" data-testid="external-nonce-unavailable">
      <TriangleAlert />
      <AlertDescription>
        {t("auth.externalNonceUnavailable", { provider })}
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
 * the cookie, or the email sign-in on this same page.
 */
export function NonceCookieAdvice() {
  const { t } = useTranslation()
  const refusals = useNonceRefusals()
  if (refusals < COOKIE_ADVICE_AFTER) return null
  return (
    <Alert data-testid="external-nonce-cookie-blocked">
      <CookieIcon />
      <AlertDescription>
        {t("auth.externalNonceCookieBlocked")}
      </AlertDescription>
    </Alert>
  )
}

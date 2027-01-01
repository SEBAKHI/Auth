import { useTranslation } from "react-i18next"

import { Alert, AlertDescription } from "@authsystem/ui/alert"

import { useAuth } from "../auth-context"

/**
 * What a first passkey costs an account that administers the platform and has no authenticator app
 * (REVIEW 160 F2, D-160-2 (b)): it becomes the account's only qualifying factor, and the password,
 * emailed-code and provider doors then refuse it (D-S20-4 (ii-s)), whatever the enforcement switch
 * says. One plain sentence above «Add a passkey», on the offer, on the set-up page and on the card
 * of the account's home (OI-357), and nothing for anyone else. The card stands there at every visit, so
 * its role is the quiet one.
 *
 * Who administers the platform is read from the auth context: the account's platform permissions,
 * or the server withholding them until a second factor (`mfa_req`, which only a platform
 * administrator ever carries). For display only: the server holds the rule.
 */
export function PasskeyOnlyNotice({
  totpEnabled,
  role = "alert",
}: {
  totpEnabled: boolean | null | undefined
  role?: "alert" | "note"
}) {
  const { t } = useTranslation()
  const { permissions, mfaRequirement } = useAuth()
  const administers = mfaRequirement !== "none" || permissions.length > 0
  if (!administers || totpEnabled === true) return null
  return (
    <Alert role={role} data-testid="passkey-only-notice">
      <AlertDescription>{t("auth.passkeyOffer.onlyWayIn")}</AlertDescription>
    </Alert>
  )
}

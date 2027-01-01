import * as React from "react"

import { toNumber } from "@authsystem/api/helpers"
import type { Schemas } from "@authsystem/api/types"

import { platformAuthenticatorAvailable } from "./webauthn"

/**
 * What the offer after a sign-in and the card on the account's home (OI-357) both ask before they
 * suggest a first passkey. Apart from `passkey-offer.ts`, which travels with every sign-in page.
 */

/**
 * Whether this device can make a passkey of its own (D-B6); null while it has not answered, and
 * while `ask` is false: a page that suggests nothing asks nothing.
 */
export function useDeviceCanMakePasskey(ask = true): boolean | null {
  const [canMake, setCanMake] = React.useState<boolean | null>(null)
  React.useEffect(() => {
    if (!ask) return
    let current = true
    void platformAuthenticatorAvailable().then((available) => {
      if (current) setCanMake(available)
    })
    return () => {
      current = false
    }
  }, [ask])
  return canMake
}

/**
 * Whether the account holds no passkey and adding one cannot end in N9 (email off with no factor,
 * D-B9). An answer that says nothing of its passkeys is no.
 */
export function mayAddFirstPasskey(
  account: Pick<Schemas["UserDto"], "passkeyCount" | "emailCodeAvailable" | "qualifyingMfa">
): boolean {
  const { passkeyCount } = account
  return (
    passkeyCount !== null &&
    passkeyCount !== undefined &&
    toNumber(passkeyCount) === 0 &&
    (account.emailCodeAvailable === true || account.qualifyingMfa === true)
  )
}

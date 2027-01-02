import { toNumber } from "@authsystem/api/helpers"
import type { Schemas } from "@authsystem/api/types"

import { useAuth } from "../auth-context"
import type { RememberedAccount } from "../remembered-accounts"

/**
 * A passkey beside the one the account holds (OI-358 B): what adding it takes, and when the offer
 * after a sign-in suggests it. The server's gate decides (`PasskeyRegistrationGate`); these say it
 * beforehand, so that no page starts, and no window asks for, what the gate then refuses.
 */

/** `UserPasskey.MaxLivePerAccount`, held equal by another-passkey.test.ts. */
export const MAX_PASSKEYS_PER_ACCOUNT = 10

/**
 * Whether the signed-in account administers the platform, as the auth context tells it: its
 * platform permissions, or the server withholding them until a second factor (`mfa_req`, which only
 * a platform administrator ever carries). For display only: the server holds the rule.
 */
export function useAdministersPlatform(): boolean {
  const { permissions, mfaRequirement } = useAuth()
  return mfaRequirement !== "none" || permissions.length > 0
}

/**
 * Whether adding a passkey needs the passkey the account holds: it is its only factor, and either
 * the account administers the platform or no email can prove its mailbox. Any other account gives
 * the proof its first passkey asked for. Not for the authenticator app, whose set-up beside a
 * passkey always needs that passkey.
 */
export function additionNeedsPasskey(
  account: Pick<Schemas["UserDto"], "qualifyingMfa" | "totpEnabled" | "emailCodeAvailable">,
  administersPlatform: boolean
): boolean {
  return (
    account.qualifyingMfa === true &&
    account.totpEnabled !== true &&
    (administersPlatform || account.emailCodeAvailable !== true)
  )
}

/**
 * Whether the offer suggests a passkey to an account that holds one: this browser keeps the account
 * and none of the ways it came in by is a passkey (an entry from before the ways were kept says none
 * yet), the addition can be finished without the one it holds, and there is room for another. A
 * browser that does not keep the account (a Google or Apple sign-in, storage blocked) cannot know
 * that its passkey is here, nor learn it from the addition: offered there, it would be at every sign-in.
 */
export function mayAddPasskeyForThisBrowser(
  account: Pick<
    Schemas["UserDto"],
    "id" | "passkeyCount" | "qualifyingMfa" | "totpEnabled" | "emailCodeAvailable"
  >,
  administersPlatform: boolean,
  accountsHere: readonly RememberedAccount[]
): boolean {
  const held = toNumber(account.passkeyCount ?? 0)
  const here = accountsHere.find((kept) => kept.id.toLowerCase() === account.id?.toLowerCase())
  return (
    held > 0 &&
    held < MAX_PASSKEYS_PER_ACCOUNT &&
    here !== undefined &&
    here.ways?.includes("passkey") !== true &&
    !additionNeedsPasskey(account, administersPlatform)
  )
}

import type { SignInMethod, SignInOptions } from "@authsystem/ui/branding"

import type { PasskeyLookup } from "./passkey-lookup"
import type { RememberedAccount, SignInWay } from "./remembered-accounts"

/**
 * Which way the sign-in page starts an address with, and what it carries across
 * a "sign in again" (OI-215, OI-358).
 *
 * THE STARTING WAY (owner, 2027-01-02). Each browser starts with the last way
 * that worked there for THAT account, kept with the account in the list
 * (remembered-accounts.ts); an account this browser does not know starts with
 * the deployment's way, never with the one another person used. The other ways
 * stay one press away.
 *
 * THE LAST METHOD (D-215-4) was one word for the whole browser. It is written no
 * more, and read for one case: an account listed before the ways were kept,
 * which starts as it did until its next sign-in.
 *
 * THE FULL-PROOF REASON. The "sign in again" dialog signs out before a security
 * change; the route guard then brings the person to the sign-in page. A sign-in
 * by code from there asks the server for full proof, so an account with a
 * password proves it too — otherwise the fresh session would prove only the
 * mailbox and the change would ask again, forever. The reason lives in
 * `sessionStorage` (this tab only) so that it survives the sign-out and the
 * redirect, and it can only make a sign-in harder: a forged one costs its
 * forger a password prompt, nothing else.
 *
 * THE PASSKEY REASON (S20, T-C7). The same slot, with another word: the account's
 * qualifying second factor is a passkey, and the change asked for a session that
 * proved two factors. Neither the password nor the emailed code can give one,
 * only the passkey, so the page offers the passkey first. A code sign-in from
 * there still proves the password too. A forged one costs its forger a
 * reordered page.
 *
 * Every read and write is wrapped: a browser that blocks storage falls back to
 * the deployment's setting and to an ordinary sign-in.
 */

export const LAST_SIGN_IN_METHOD_KEY = "auth.signIn.lastMethod"
export const FULL_PROOF_KEY = "auth.signIn.fullProof"

export function readLastSignInMethod(): SignInMethod | null {
  try {
    const value = window.localStorage.getItem(LAST_SIGN_IN_METHOD_KEY)
    return value === "code" || value === "password" ? value : null
  } catch {
    return null
  }
}

/** What the page knows about an address when it decides. */
export interface StartingWayFacts {
  /** The deployment's options; null until the branding answers. */
  options: SignInOptions | null
  /** The address's entry in this browser's list, if it has one. */
  account: RememberedAccount | undefined
  /** The way the person chose for this address on this visit. */
  chosen: SignInMethod | null
  /** The server, or the "sign in again" window, asked for the passkey. */
  passkeyAsked: boolean
  /** The method the server named for the account (S23, D-S23-3 (c)). */
  serverNamed: SignInMethod | null
  /** Whether the address holds a passkey; "off" while passkeys do not run. */
  lookup: PasskeyLookup
  /** The browser-wide word kept before OI-358. */
  lastMethod: SignInMethod | null
}

/**
 * The one rule for what follows an address, typed or pressed in the list
 * (OI-358): the way the person chose for it, else the one the server asked for
 * or named, else the newest way that worked here for the account, else the
 * deployment's — the first of them that can run now. The code runs while the
 * deployment sends email; the passkey unless the lookup said the address has
 * none or that passkeys are off, so a question that got no answer does not
 * overrule a passkey that worked here.
 */
export function startingWay({
  options,
  account,
  chosen,
  passkeyAsked,
  serverNamed,
  lookup,
  lastMethod,
}: StartingWayFacts): SignInWay {
  const holdsPasskey = lookup === "passkey"
  // Listed before the ways were kept: as it started then, a passkey first.
  const ways: readonly (SignInWay | null)[] = account
    ? (account.ways ?? [holdsPasskey ? "passkey" : null, lastMethod])
    : []
  const inOrder: (SignInWay | null | undefined)[] = [
    chosen,
    passkeyAsked && holdsPasskey ? "passkey" : null,
    serverNamed,
    ...ways,
    options?.primaryMethod,
  ]
  const canRun = (way: SignInWay | null | undefined): way is SignInWay => {
    if (way === "code") return options?.codeSignInOffered === true
    if (way === "passkey") return lookup !== "none" && lookup !== "off"
    return way === "password"
  }
  return inOrder.find(canRun) ?? "password"
}

const FULL_PROOF = "1"
const PASSKEY_FIRST = "passkey"

export function requestFullProof(): void {
  try {
    window.sessionStorage.setItem(FULL_PROOF_KEY, FULL_PROOF)
  } catch {
    // Not carried: the code sign-in then proves the mailbox only, and the
    // change asks for a fresh sign-in again, which the password answers.
  }
}

/** The "sign in again" dialog of an account whose qualifying factor is a passkey. */
export function requestPasskeySignIn(): void {
  try {
    window.sessionStorage.setItem(FULL_PROOF_KEY, PASSKEY_FIRST)
  } catch {
    // Not carried: the page opens as usual, with the passkey button in its place.
  }
}

function readReason(): string | null {
  try {
    return window.sessionStorage.getItem(FULL_PROOF_KEY)
  } catch {
    return null
  }
}

export function isFullProofRequested(): boolean {
  const reason = readReason()
  return reason === FULL_PROOF || reason === PASSKEY_FIRST
}

/** Whether the page should offer the passkey first (T-C7). */
export function isPasskeySignInRequested(): boolean {
  return readReason() === PASSKEY_FIRST
}

/**
 * A sign-in ended in a session: the reason that asked for it is answered. How it
 * ended is the completion rule's to keep, with the account.
 */
export function signInEnded(): void {
  try {
    window.sessionStorage.removeItem(FULL_PROOF_KEY)
  } catch {
    // Nothing to clear where nothing could be written.
  }
}

/**
 * A sign-in that ends at the second step ends on another screen. The method
 * rides with its challenge, in memory only, and the second step's screen passes
 * it on as the sign-in's proof. One slot: a newer challenge replaces an
 * abandoned one.
 */
let pendingChallengeMethod: { challengeToken: string; method: SignInMethod } | null =
  null

export function rememberMethodForChallenge(
  challengeToken: string,
  method: SignInMethod
): void {
  pendingChallengeMethod = { challengeToken, method }
}

/**
 * The method the sign-in page recorded for this challenge, without spending it;
 * null when the challenge did not start there (OI-275: the proof the
 * completion keeps with its marker).
 */
export function methodForChallenge(challengeToken: string): SignInMethod | null {
  return pendingChallengeMethod?.challengeToken === challengeToken
    ? pendingChallengeMethod.method
    : null
}

export function challengeEnded(challengeToken: string): void {
  if (pendingChallengeMethod?.challengeToken !== challengeToken) return
  pendingChallengeMethod = null
  signInEnded()
}

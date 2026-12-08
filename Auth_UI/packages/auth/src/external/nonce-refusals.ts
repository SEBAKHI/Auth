import * as React from "react"
import { toast } from "sonner"

import {
  getErrorCodes,
  getErrorMessage,
  getErrorStatus,
} from "@authsystem/api/errors"

/**
 * Consecutive `ExternalAuth.NonceRequired` refusals in this page, shared by the Google
 * and Apple buttons and the recovery page.
 *
 * Every click fetches a fresh nonce, so one refusal is ordinary (a slow person, a nonce
 * spent in another tab) and the server's own "please try again" is right. A second in a
 * row means this browser is not keeping or not sending the sign-in cookie, and trying
 * again cannot help: the page then says what can (S10 T-5). Module state, so it starts
 * at zero with each page load; any answer from past the nonce check resets it.
 */
let consecutive = 0
const listeners = new Set<() => void>()

function emit() {
  for (const listener of listeners) listener()
}

/** True when the error is the server's refusal of the sign-in nonce. */
export function isNonceRefusal(error: unknown): boolean {
  return getErrorCodes(error).includes("ExternalAuth.NonceRequired")
}

/** Counts one refusal and returns how many came in a row. */
export function recordNonceRefusal(): number {
  consecutive += 1
  emit()
  return consecutive
}

/** A provider sign-in went through: the browser keeps the cookie after all. */
export function resetNonceRefusals(): void {
  if (consecutive === 0) return
  consecutive = 0
  emit()
}

/**
 * The server's answers that do not show the nonce check passed: the refusal itself, and a
 * provider the server does not offer, which it answers before the check. The buttons never
 * send a request the validation step would refuse.
 */
const NOT_PAST_THE_NONCE_CHECK: readonly string[] = [
  "ExternalAuth.NonceRequired",
  "ExternalAuth.ProviderNotSupported",
]

/**
 * Notes an error from a provider sign-in or recovery that is not a nonce refusal. A server
 * answer from past the nonce check (an unverified email, a pending deletion, a refused
 * token) shows this browser kept the cookie, so the count starts over. A network failure
 * and the rate limiter's 429 say nothing about the cookie, and keep it.
 */
export function noteAnswerPastNonceCheck(error: unknown): void {
  const codes = getErrorCodes(error)
  if (codes.length === 0 || getErrorStatus(error) === 429) return
  if (codes.some((code) => NOT_PAST_THE_NONCE_CHECK.includes(code))) return
  resetNonceRefusals()
}

/** From the second refusal in a row, the advice replaces "try again". */
export const COOKIE_ADVICE_AFTER = 2

/**
 * Handles a refusal of the nonce, if that is what the error is: the server's "try
 * again" the first time, and nothing from the second on, where the cookie advice on the
 * page says what to do instead. Returns false for any other error, after noting it.
 */
export function reportNonceRefusal(error: unknown): boolean {
  if (!isNonceRefusal(error)) {
    noteAnswerPastNonceCheck(error)
    return false
  }
  if (recordNonceRefusal() < COOKIE_ADVICE_AFTER)
    toast.error(getErrorMessage(error))
  return true
}

function subscribe(listener: () => void) {
  listeners.add(listener)
  return () => {
    listeners.delete(listener)
  }
}

/** The current count, re-rendering when it changes. */
export function useNonceRefusals(): number {
  return React.useSyncExternalStore(
    subscribe,
    () => consecutive,
    () => 0
  )
}

import { requestKey } from "./sign-in-marker"

/**
 * A phone app's sign-in only signs in: no page of it creates an account or
 * offers an external provider (ADR 0010).
 *
 * The authorize endpoint adds one word, `sign_in_only=true`, after the pending
 * request of an address the deployment listed as an app's. Like the sign-in
 * reason it is a display word: the server never reads it back, adds it again on
 * every redirect of that request, and a dropped one shows the ordinary page,
 * which gains its reader nothing.
 *
 * It holds for that request alone, on every page of it. Most of those pages are
 * reached with the request in router state, without the address the word came
 * on, so the page the tab arrived at notes it: the request's key, in memory and,
 * for a reload, in this tab's storage (never the request itself), each request
 * under its own. Another request, or none, is an ordinary sign-in.
 */

const STORAGE_PREFIX = "auth.signIn.only."
const PARAM = "sign_in_only"

const noted = new Set<string>()

/** Notes the word when the address the tab arrived at carries it for `request`. */
export function noteSignInOnly(request: string | null, search: string): void {
  if (!request || new URLSearchParams(search).get(PARAM) !== "true") return

  const key = requestKey(request)
  noted.add(key)
  try {
    window.sessionStorage.setItem(STORAGE_PREFIX + key, "true")
  } catch {
    // Kept in memory only: a reload of a page without the word forgets it.
  }
}

/** Whether the pages of this (validated) pending request only sign in. */
export function isSignInOnly(request: string | null): boolean {
  if (!request) return false

  const key = requestKey(request)
  if (noted.has(key)) return true
  try {
    return window.sessionStorage.getItem(STORAGE_PREFIX + key) === "true"
  } catch {
    return false
  }
}

/** The word as a query part to follow the pending request, or nothing. */
export function signInOnlyQuery(request: string): string {
  return isSignInOnly(request) ? `&${PARAM}=true` : ""
}

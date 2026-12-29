import createClient, { type Middleware } from "openapi-fetch"

import { BOT_DEFENSE_REFUSED_EVENT } from "@authsystem/api/bot-defense-event"
import { API_BASE_URL } from "@authsystem/api/env"
import { DEVICE_ID_HEADER, getDeviceId } from "@authsystem/api/device-id"
import type { PublishedErrorCode } from "@authsystem/api/error-codes.generated"
import { readProblem } from "@authsystem/api/errors"
import { MFA_REQUIRED_EVENT } from "@authsystem/api/mfa-requirement"
import { retryAfterSeconds } from "@authsystem/api/retry-after"
import i18n from "@authsystem/i18n"
import {
  answerSignal,
  emitSessionExpired,
  hasFreshAccessToken,
  publishAccessToken,
  startTabSync,
  waitForBroadcastAccessToken,
  withRefreshLock,
} from "@authsystem/api/tab-sync"
import {
  REFRESH_SENTINEL,
  clearLogoutPending,
  clearRefreshPending,
  clearTokens,
  confirmCookie,
  currentGeneration,
  finishRenewal,
  generationSignal,
  getAccessToken,
  getLogoutPendingSession,
  getRefreshToken,
  getRefusedRefresh,
  hasSession,
  isForcedRefresh,
  isLogoutPending,
  legacyRefreshToken,
  markForcedRefresh,
  markRefreshPending,
  noteCookieMissing,
  noteTokenAccepted,
  recordRefusedRefresh,
  renewalId,
  setTokens,
  signOutSignal,
} from "@authsystem/api/token-store"
import type { paths, Schemas } from "./types"

const REFRESH_PATH = "/api/v1/Auth/refresh"
const LOGOUT_PATH = "/api/v1/Auth/logout"
const COOKIE_LOGOUT_PATH = "/api/v1/Auth/logout/cookie"
const END_SESSION_PATH = "/api/v1/Auth/end-session"
const LOGIN_PATH = "/api/v1/Auth/login"
const TWO_FACTOR_VERIFY_PATH = "/api/v1/auth/2fa/verify"
// The emailed second factor's code at sign-in (S24): anonymous like verify, and
// its expired-challenge answer is a 401 that must not read as an expired session.
const TWO_FACTOR_SIGN_IN_EMAIL_CODE_PATH = "/api/v1/auth/2fa/verify/email-code"
// Verify-first sign-up: the three steps of creating an account, the last of
// which mints the session. All three are made by someone who has none.
const REGISTRATION_START_PATH = "/api/v1/Auth/registration/start"
const REGISTRATION_VERIFY_PATH = "/api/v1/Auth/registration/verify"
const REGISTRATION_COMPLETE_PATH = "/api/v1/Auth/registration/complete"
// Sign-in by emailed code (OI-215): the address, the code, then the sign-in or
// the grace-period recovery it leads to. All four are made by someone who has no
// session yet, and the last two mint one.
const EMAIL_CODE_START_PATH = "/api/v1/Auth/email-code/start"
const EMAIL_CODE_VERIFY_PATH = "/api/v1/Auth/email-code/verify"
const EMAIL_CODE_SIGN_IN_PATH = "/api/v1/Auth/email-code/sign-in"
const EMAIL_CODE_RECOVER_PATH = "/api/v1/Auth/email-code/recover"
// The new password an account owes before its sign-in ends (OI-318). The ticket
// that sign-in left is the credential, and whoever holds it has no session yet.
const NEW_PASSWORD_SIGN_IN_PATH = "/api/v1/Auth/change-password/sign-in"
// An application's organization-creation step. Authenticated by the single
// sign-on cookie ALONE, so it acts for the user the authorize endpoint sees: the
// SPA's bearer would be ignored, and a 401 there means "no SSO session", not
// "this tab's token expired" - refreshing on it would end a session that is fine.
const ORGANIZATION_SETUP_PATH = "/api/v1/Auth/organization-setup"
/**
 * The consent page's state and its Agree (OI-293 P5): authenticated by the single sign-on cookie
 * alone, like the organization step, so a 401 there says "sign in to IAM again" and nothing about
 * this tab's own session.
 */
const DELEGATION_CONSENT_PATH = "/api/v1/Auth/delegation-consent"
// The account bar of linked applications: authenticated by the single sign-on cookie, so
// its 401 says nothing about this tab's token. Its frames never load this client
// (apps/accounts/src/embed/embed-api.ts); listed so no page that does can refresh on it.
const ACCOUNT_BAR_PATH = "/api/v1/Auth/account-bar"
// A sign-in with a passkey (S20): its options, the sign-in itself, and the recovery
// of an account waiting for deletion. Made by someone who has no session yet (the
// two-factor page makes them from a session it is about to replace): the passkey
// is the credential, so a bearer here would only spend a refresh for nothing. None
// answers 401 for a dead token, so none may end this tab's session.
const PASSKEY_ASSERTION_OPTIONS_PATH = "/api/v1/auth/passkeys/assertion/options"
const PASSKEY_ASSERTION_VERIFY_PATH = "/api/v1/auth/passkeys/assertion/verify"
const PASSKEY_ASSERTION_RECOVER_PATH = "/api/v1/auth/passkeys/assertion/recover"
// The sign-in page's question after the address (OI-280): does it have a passkey here?
// Asked by someone who has no session yet, and anonymous on the server: a bearer would
// only spend a refresh, and its 401, were there one, says nothing about this tab's token.
const PASSKEY_LOOKUP_PATH = "/api/v1/auth/passkeys/lookup"
// They read nothing about the caller, so none waits for a refresh or is stopped by one: a
// forgotten password, an invitation, what every page shows.
const SESSIONLESS_PATHS = [
  "/api/v1/Auth/external-providers",
  "/api/v1/Auth/external-nonce",
  "/api/v1/Auth/external/google/code",
  "/api/v1/Auth/external-login",
  "/api/v1/Auth/forgot-password",
  "/api/v1/Auth/reset-password",
  "/api/v1/Auth/verify-email",
  "/api/v1/Auth/resend-verification-email",
  "/api/v1/Auth/deletion/request",
  "/api/v1/Auth/deletion/confirm",
  "/api/v1/Auth/deletion/recover",
  "/api/v1/Auth/deletion/recover-external",
  "/api/v1/Invitations/preview",
  "/api/v1/Invitations/register",
  "/api/v1/Platform/branding",
  "/api/v1/Platform/password-policy",
  "/api/v1/Platform/bot-defense",
  "/api/v1/privacy-policy/published",
] as const satisfies readonly (keyof paths)[]

export { SESSION_EXPIRED_EVENT } from "@authsystem/api/tab-sync"

/**
 * Error codes that mean the refresh token itself is finished, so keeping it can
 * only lead to replaying it. Keyed on the problem's `code` and never on the
 * status class: `Auth.ApplicationInactive` is also a 403 but leaves the
 * token perfectly valid, and a 429 from a CDN or WAF is indistinguishable from
 * an application 4xx by status alone — treating those as final would sign the
 * whole fleet out during a traffic spike. Anything not listed here (unparseable
 * body, 429, 5xx, transport failure) is "unknown": keep the token, do not
 * replay it.
 */
const FINAL_REFRESH_REJECTIONS = new Set<PublishedErrorCode>([
  "Auth.TokenRevoked",
  "Auth.RefreshTokenRevoked",
  "Auth.RefreshTokenNotFound",
  "Auth.RefreshTokenExpired",
  "User.NotFound",
  "User.AccountLocked",
  "User.AccountLockedUntil",
])

/** What a refresh came to. */
export type RefreshResult =
  /** A usable access token is stored: refreshed now, or adopted from another tab or request. */
  | { status: "fresh" }
  /**
   * No session is held here any more: the server said it is over, with a code
   * from FINAL_REFRESH_REJECTIONS, or it was signed out.
   */
  | { status: "ended" }
  /**
   * No new token, and nothing said about the session, which stays as it was.
   * `answer` is what the server said when that is a 429 or a 5xx; null stands for
   * no answer at all, and for one that is not the server's word (a proxy's 403, a
   * 200 nobody can read). Shared by every caller: read it through {@link failureOf}.
   */
  | { status: "unavailable"; answer: Response | null }
  /**
   * Not asked: the refused token is itself the product of a forced refresh, so
   * its refusal is not about its age. The session stays.
   */
  | { status: "refused" }

export interface RefreshOptions {
  /**
   * The access token the server just refused (S12): refresh even though it has
   * not expired. A token can be refused while unexpired — its signing key was
   * withdrawn, its session ended, its authority changed — and waiting for its
   * expiry would leave every request failing until then. `null` when this tab
   * holds none. The refused value itself is never adopted back, and a value
   * that a forced refresh produced is not forced again until a request with it
   * succeeds.
   */
  rejected?: string | null
  /** The generation this is asked for, when the call comes later than it: see {@link sharedRefresh}. */
  generation?: number
}

type UnavailableRefresh = Extract<RefreshResult, { status: "unavailable" }>

const FRESH: RefreshResult = { status: "fresh" }
const ENDED: RefreshResult = { status: "ended" }
const NO_ANSWER: RefreshResult = { status: "unavailable", answer: null }

/**
 * What the caller of a refresh that is not available is given: the server's
 * answer, a copy of its own (a body is read once, and a refresh has many
 * callers), or else the throw a request without an answer makes.
 */
export function failureOf({ answer }: UnavailableRefresh): Response {
  if (!answer) throw new TypeError("The session could not be refreshed")
  return answer.clone()
}

/** How long a 429 on a forced refresh holds the next attempt off when it names no wait. */
const DEFAULT_RETRY_AFTER_SECONDS = 30

/**
 * The wait the server asked for when `rejected` was last refreshed for (S12),
 * as the answer it gave then; null once it is over, or when there was none.
 */
function recordedWait(
  rejected: string,
  now = Date.now()
): RefreshResult | null {
  const notBefore = getRefusedRefresh(rejected)
  if (notBefore === null || now >= notBefore) return null

  const code: PublishedErrorCode = "Http.RateLimited"
  return {
    status: "unavailable",
    answer: new Response(JSON.stringify({ status: 429, code }), {
      status: 429,
      headers: {
        "Content-Type": "application/problem+json",
        "Retry-After": String(Math.ceil((notBefore - now) / 1000)),
      },
    }),
  }
}

/** De-duplicates concurrent refreshes within this tab into one lock acquisition. */
let refreshPromise: Promise<RefreshResult> | null = null

/** The bearer token a request carried, or null when it carried none. */
function bearerOf(request: Request): string | null {
  const header = request.headers.get("Authorization")
  return header?.startsWith("Bearer ") ? header.slice("Bearer ".length) : null
}

async function finalRejectionCode(response: Response): Promise<PublishedErrorCode | null> {
  const { code } = await readProblem(response)
  return FINAL_REFRESH_REJECTIONS.has(code as PublishedErrorCode)
    ? (code as PublishedErrorCode)
    : null
}

/**
 * The raw refresh request. The body holds the real token of a session that still
 * has one (legacy mode, or a session about to migrate); otherwise only the
 * renewal's name, and the browser attaches the app's HttpOnly refresh cookie,
 * which `credentials: "include"` makes it send and store across origins.
 */
function sendRefresh(
  body: Schemas["RefreshTokenRequest"],
  signal: AbortSignal
): Promise<Response> {
  return fetch(`${API_BASE_URL}${REFRESH_PATH}`, {
    method: "POST",
    headers: {
      "Content-Type": "application/json",
      "Accept-Language": i18n.language,
    },
    credentials: "include",
    body: JSON.stringify(body),
    signal,
  })
}

/**
 * A failed response rewritten as its problem with the transport status in it
 * ({@link readProblem}), so every error a call returns - including an empty 401
 * from the authentication layer or a proxy's HTML 502 - is an object that
 * classifies by what actually happened. Headers such as Retry-After survive.
 */
async function withTransportStatus(response: Response): Promise<Response> {
  const headers = new Headers(response.headers)
  headers.set("Content-Type", "application/problem+json")
  headers.delete("Content-Length")
  headers.delete("Content-Encoding")

  return new Response(JSON.stringify(await readProblem(response)), {
    status: response.status,
    statusText: response.statusText,
    headers,
  })
}

/**
 * A 403 for the platform authority the server withholds until this session
 * proves a second factor (S08) is not an ordinary refusal: the page asked for
 * something the account may do, once the session completes the step. Says so,
 * and leaves the failure to its caller as it is.
 */
async function announceMfaRequirement(failure: Response): Promise<void> {
  const { code } = await readProblem(failure.clone())
  if (code === "TwoFactor.RequiredByPolicy") {
    window.dispatchEvent(new Event(MFA_REQUIRED_EVENT))
  }
}

/** The bot check's refusals of a request (S13): each makes the pages read its configuration again. */
const BOT_DEFENSE_REFUSALS: ReadonlySet<string> = new Set<PublishedErrorCode>([
  "BotDefense.TokenMissing",
  "BotDefense.TokenRejected",
  "BotDefense.Unavailable",
])

/**
 * A request the bot check refused (S13, REVIEW 167 F6) tells the pages so: one
 * that could not read the check's configuration reads it again and shows it.
 */
async function announceBotDefenseRefusal(failure: Response): Promise<void> {
  const { code } = await readProblem(failure.clone())
  if (code && BOT_DEFENSE_REFUSALS.has(code)) {
    window.dispatchEvent(new Event(BOT_DEFENSE_REFUSED_EVENT))
  }
}

/**
 * Refreshes the session for a new pair. Only ever called while holding the
 * cross-tab refresh lock. The mode is read from storage HERE, inside the lock,
 * on every refresh — never cached — so a tab whose session another tab just
 * migrated sends no token rather than one that is already spent:
 *   - a real token stored: send it in the body (legacy mode, or the one-time
 *     migration of a session stored before the cookie);
 *   - the sentinel, or storage unreadable: name the renewal and let the cookie ride.
 *
 * Its answer is about the session it was asked for. Once a sign-out or a sign-in
 * has begun another generation, it is given up on, and neither stores a token nor
 * clears one.
 */
async function performRefresh(forced: boolean): Promise<RefreshResult> {
  const generation = currentGeneration()
  const legacyToken = legacyRefreshToken()
  const viaCookie = legacyToken === null

  const end = (): RefreshResult => {
    if (generation === currentGeneration()) clearTokens()
    return ENDED
  }
  // Nothing was said about the session, so it stays. A body token does not: the
  // server may have spent it, and it is given no second answer.
  const unavailable = (answer: Response | null): RefreshResult =>
    viaCookie ? { status: "unavailable", answer } : end()

  let res: Response | null
  let renewal: string | null = null
  if (legacyToken) {
    // Recorded before the request so that a context which dies mid-flight can
    // tell, on its next load, that it spent the token without learning the
    // outcome — see reconcilePendingRefresh(). Never re-sent: if this request
    // rotated it, the replay would be reported as theft.
    markRefreshPending(legacyToken)
    res = await sendRefresh(
      { refreshToken: legacyToken },
      generationSignal()
    ).catch(() => null)
    // Any settled fetch means this context is alive and has handled the
    // outcome. The marker exists only for the case where no handler ever ran.
    clearRefreshPending()
  } else {
    // Named, so an answer that never arrives can be asked for again: here once,
    // straight away and still inside the lock, and by any later refresh of this
    // browser. One limit for both sends; a refresh that never settled would hold
    // the lock, and every tab behind it.
    renewal = renewalId()
    const named = { renewalId: renewal }
    const signal = answerSignal(generationSignal())
    res = await sendRefresh(named, signal)
      .catch(() => sendRefresh(named, signal))
      .catch(() => null)
  }

  if (!res) return unavailable(null)

  if (!res.ok) {
    const answer = await withTransportStatus(res)
    // Rate-limited: the server spent nothing, a body token included.
    if (answer.status === 429) return { status: "unavailable", answer }

    const code = await finalRejectionCode(answer.clone())
    if (code) {
      // The first refresh of a cookie sign-in found no cookie: the browser
      // refused to store or send it. Remembered so the login page can say so.
      if (
        viaCookie &&
        code === "Auth.RefreshTokenNotFound" &&
        generation === currentGeneration()
      ) {
        noteCookieMissing()
      }
      return end()
    }
    return unavailable(answer.status >= 500 ? answer : null)
  }

  let data: Schemas["TokenResponse"]
  try {
    data = (await res.json()) as Schemas["TokenResponse"]
  } catch {
    return unavailable(null)
  }
  if (!data?.accessToken || !data?.refreshToken) return unavailable(null)

  // The refresh value is stored as delivered: the sentinel (cookie mode,
  // including a migration that just moved a stored token into the cookie) or a
  // real token (legacy).
  if (!setTokens(data.accessToken, data.refreshToken, generation)) return ENDED
  if (viaCookie && data.refreshToken === REFRESH_SENTINEL) confirmCookie()

  if (forced) markForcedRefresh(data.accessToken)
  publishAccessToken(data.accessToken, forced)
  // Stored, and told to every tab: the next refresh is another renewal.
  if (renewal) finishRenewal(renewal)
  return FRESH
}

/**
 * True when this tab holds a usable access token other than `rejected`: one
 * another tab or request obtained while this caller queued. The refused value
 * itself never counts, however fresh its expiry says it is.
 */
function holdsReplacementFor(rejected: string | null): boolean {
  const stored = getAccessToken()
  return stored !== null && stored !== rejected && hasFreshAccessToken()
}

/**
 * Refreshes the token pair, serialised across every tab of this origin. The one
 * refresh primitive: every caller goes through it.
 *
 * The refresh token ROTATES on use and the server treats a second presentation
 * as theft, so callers must never race their own refresh — always go through
 * this. The in-tab promise below collapses a burst of 401s; the lock inside
 * withRefreshLock() collapses the tabs.
 *
 * With `rejected` (S12) it refreshes although the access token has not
 * expired: whoever holds the lock first refreshes, and every other caller
 * refused on the same token adopts the result instead. See RefreshOptions.
 *
 * What it comes to is about the session it was asked for. When that one was
 * signed out or replaced before the end of the wait, the caller gets no token,
 * whatever this browser holds by then: a request that waited must not go out for
 * the next person.
 */
export function sharedRefresh(options: RefreshOptions = {}): Promise<RefreshResult> {
  return refreshFor(options, true)
}

/**
 * The body of {@link sharedRefresh}. `honourRecord` false is step-up's: it
 * neither reads nor writes the record of refused tokens, so a step-up the
 * server could not answer can be tried again at once, as before.
 */
function refreshFor(options: RefreshOptions, honourRecord: boolean): Promise<RefreshResult> {
  const forced = options.rejected !== undefined
  const rejected = options.rejected ?? null

  // Noted before the wait: see sharedRefresh.
  const generation = options.generation ?? currentGeneration()
  const forItsSession = (result: RefreshResult): RefreshResult => {
    if (generation === currentGeneration()) return result
    return hasSession() ? NO_ANSWER : ENDED
  }

  if (refreshPromise) {
    // The refresh under way is shared, except where its outcome says nothing of
    // this caller. A forced one shares only that no refresh is available, and
    // otherwise decides again: the refused token may have been replaced (adopted
    // below), or found still "fresh" by an ordinary refresh. An ordinary one does
    // not share that another caller's token was not worth a refresh.
    return refreshPromise.then((result) => {
      const shared = forced
        ? result.status === "unavailable"
        : result.status !== "refused"
      return shared
        ? forItsSession(result)
        : refreshFor({ ...options, generation }, honourRecord)
    })
  }

  // Captured before queueing so that, once we hold the lock, we can tell
  // whether another context rotated while we waited.
  const observed = getRefreshToken()

  refreshPromise = withRefreshLock(async (): Promise<RefreshResult> => {
    // Nothing is asked for a session that is over, and whoever shares this for
    // the one that is here now decides again.
    if (generation !== currentGeneration()) return { status: "refused" }

    // A tab that rotated while we queued broadcasts its access token; adopting
    // it is what makes concurrent tabs cost one network refresh, not N.
    if (forced) {
      if (holdsReplacementFor(rejected)) return FRESH
      // The refused token is itself the product of a forced refresh that no
      // request has succeeded with: its refusal is not about its age, and
      // forcing again would spend a refresh per request. The session stays; it
      // refreshes as usual once that token expires.
      if (rejected !== null && isForcedRefresh(rejected))
        return { status: "refused" }
      // The server asked to wait before this value is refreshed for again, in
      // this tab or another: answered as it was, with no request.
      const wait =
        honourRecord && rejected !== null ? recordedWait(rejected) : null
      if (wait) return wait
    } else if (hasFreshAccessToken()) {
      return FRESH
    }
    if (!hasSession()) return ENDED

    if (getRefreshToken() !== observed) {
      // Someone rotated under us, so their access token is already in flight.
      // Missing it is not a failure — we simply spend the CURRENT session below,
      // which is a legitimate rotation rather than a reuse. (In cookie mode the
      // stored value never changes and the browser always sends the newest
      // cookie in its jar, so this branch is legacy mode's alone.)
      await waitForBroadcastAccessToken()
      if (forced ? holdsReplacementFor(rejected) : hasFreshAccessToken()) return FRESH
      if (!hasSession()) return ENDED
    }

    const result = await performRefresh(forced)
    if (
      honourRecord &&
      rejected !== null &&
      result.status === "unavailable" &&
      result.answer?.status === 429
    ) {
      const seconds =
        retryAfterSeconds(result.answer) ?? DEFAULT_RETRY_AFTER_SECONDS
      recordRefusedRefresh(rejected, Date.now() + seconds * 1000)
    }
    return result
  }).finally(() => {
    refreshPromise = null
  })

  return refreshPromise.then(forItsSession)
}

/**
 * Refreshes now, even though the access token this tab holds is still valid, and
 * resolves true once a new one is stored.
 *
 * For the moment the session changed on the server while its token did not: a
 * second factor proved inside the session (step-up, or switching two-factor on)
 * — the platform authority a withheld token lacks comes back only with a newly
 * minted one. A caller of the one primitive ({@link sharedRefresh}), with the
 * token this tab holds as the refused one: it waits for a refresh already under
 * way (whose request may predate the change), then refuses whatever token this
 * tab holds after it. A token another tab rotated meanwhile is adopted instead.
 * It postdates the change only when that rotation began after it: one already
 * under way when the change landed was minted before it, and what needed the
 * change is refused once more (a step-up then asks for its proof again). The
 * token is never dropped meanwhile, so the tab is never left without one.
 *
 * A refusal that ends the session ends it here, as a request's would. An
 * unknown outcome (network, 5xx) or a rate limit keeps the session and the
 * token it had, and resolves false: the caller may try again.
 */
export async function refreshSessionNow(): Promise<boolean> {
  const generation = currentGeneration()
  if (refreshPromise) {
    await refreshPromise.catch(() => NO_ANSWER)
  }

  const result = await refreshFor(
    { rejected: getAccessToken(), generation },
    false
  )
  if (result.status === "fresh") return true

  if (!hasSession()) emitSessionExpired()
  return false
}

/**
 * Returns an access token that is not known to be expired, refreshing first
 * when needed. Non-client callers (raw fetch, e.g. multipart uploads) must use
 * this instead of reading the token store directly, or they will send stale
 * tokens after the access-token lifetime.
 *
 * When no refresh is available the session stays, and the request that needed
 * the token is not to be sent: resolves with the server's answer, for the caller
 * to give as its own, or throws as a request without an answer does. Null means
 * that there is no session.
 */
export async function ensureFreshAccessToken(): Promise<
  string | Response | null
> {
  if (hasFreshAccessToken()) return getAccessToken()
  if (!hasSession()) return null

  const result = await sharedRefresh()
  if (result.status === "unavailable") return failureOf(result)
  if (result.status === "fresh") return getAccessToken()

  if (!hasSession()) emitSessionExpired()
  return null
}

/** What a sign-out did on the server (see endCookieSession). */
export type CookieSignOutOutcome =
  /** The session is over: ended now, or already dead. */
  | "ended"
  /** The cookie belongs to another session (a newer sign-in); it was left alone. */
  | "kept"
  /** The server's own refusal, which asking again does not change: nothing is confirmed. */
  | "refused"
  /** No answer that settles it (network, rate limit, 5xx, a proxy's page): try again later. */
  | "unknown"

/**
 * Tells the server that a cookie session is signed out, after this browser has let
 * go of it.
 *
 * With `accessToken`, the one this tab held until then, while it is valid. Without
 * one, or when the server does not take it (it answers 401 before anything runs
 * once the token was refused), with the HttpOnly refresh cookie alone: it would
 * otherwise outlive a sign-out the screen reports as done. `sessionId` binds the
 * cookie's to the session the user meant to end: when the cookie now belongs to
 * another session, the server keeps it.
 *
 * Raw fetches: they may run under the refresh lock (completePendingLogout), where
 * the typed client's middleware would re-enter it. One limit for both, and both are
 * given up on, as "unknown", when somebody signs in. `keepalive` lets a request that
 * has left outlive its page: for the click, whose page may be closed right after.
 */
export async function endCookieSession(
  sessionId: string | null,
  accessToken: string | null = null,
  keepalive = true
): Promise<CookieSignOutOutcome> {
  const signal = answerSignal(signOutSignal())
  const send = (path: string, body: object, headers?: HeadersInit) =>
    fetch(`${API_BASE_URL}${path}`, {
      method: "POST",
      headers: {
        "Content-Type": "application/json",
        "Accept-Language": i18n.language,
        ...headers,
      },
      credentials: "include",
      body: JSON.stringify(body),
      keepalive,
      signal,
    }).catch(() => null)

  if (accessToken) {
    const res = await send(
      LOGOUT_PATH,
      { logoutAllDevices: false },
      { Authorization: `Bearer ${accessToken}` }
    )
    if (res?.ok) return "ended"
  }

  const res = await send(COOKIE_LOGOUT_PATH, sessionId ? { sessionId } : {})
  const answer = (await res?.json().catch(() => null)) as {
    ended?: boolean
    code?: string
  } | null
  if (!res || signal.aborted) return "unknown"
  if (res.ok) return answer?.ended === false ? "kept" : "ended"

  // The server's own refusals carry a code (ADR 0001), and all but the rate limit and
  // a 5xx are final (no first-party list: legacy mode, where the sign-out already took
  // the token out of storage). One without a code comes from something in front of the
  // server, and may pass.
  const final = res.status < 500 && res.status !== 429 && Boolean(answer?.code)
  return final ? "refused" : "unknown"
}

/**
 * Ends the single sign-on session that this browser's cookie names, for the
 * sign-out page. True once the server confirmed it (204: ended now, or none was
 * left), and false for anything else, a sign-in since (`over`) included.
 *
 * Without a header or a body, so the browser asks the server nothing first: the
 * request leaves with the click, and `keepalive` lets it outlive the page. It
 * needs no bearer token: the cookie is all the server reads.
 */
export async function endBrowserSignIn(over: AbortSignal): Promise<boolean> {
  if (over.aborted) return false
  const res = await fetch(`${API_BASE_URL}${END_SESSION_PATH}`, {
    method: "POST",
    credentials: "include",
    keepalive: true,
    signal: answerSignal(over),
  }).catch(() => null)
  return res?.status === 204
}

/**
 * Finishes a sign-out whose request never reached the server, before the app
 * shows anything signed in (AuthProvider awaits it ahead of its bootstrap), and
 * again every few seconds while nobody is signed in there.
 *
 * In cookie mode, clearing local state no longer ends a session: the refresh
 * cookie lives on in the browser. So a sign-out that failed on the network
 * leaves `auth.logoutPending` (with the session it was for), and this ends that
 * session with the cookie, under the refresh lock so no refresh races it. If the
 * session key is still here (the tab was closed mid sign-out) and the server
 * ended it, or refused for good, the local session goes too. Anything unknown
 * keeps the marker for the next time.
 *
 * Returns what came of it, or null when there was nothing to ask.
 */
export async function completePendingLogout(): Promise<CookieSignOutOutcome | null> {
  if (!isLogoutPending()) return null

  return withRefreshLock(async () => {
    if (!isLogoutPending()) return null

    const sessionId = getLogoutPendingSession()
    const held = hasSession()
    // Without a session to bind to, a session in storage may be a newer sign-in.
    if (!sessionId && held) {
      clearLogoutPending()
      return null
    }

    // No page to outlive here, and a browser that refuses `keepalive` on a request
    // it has to ask about first still finishes the sign-out this way.
    const outcome = await endCookieSession(sessionId, null, false)
    if (outcome === "unknown") return outcome

    clearLogoutPending()
    // One stored since is a newer sign-in's.
    if (outcome !== "kept" && held) clearTokens()
    return outcome
  })
}

/**
 * The endpoints that need no session: those that establish one, those that the
 * single sign-on cookie authenticates, and those that read nothing about the
 * caller. They carry no bearer token and wait for no refresh. Held to the
 * server's own list of the paths that need no sign-in by
 * client-refresh-deferred.test.ts.
 *
 * Matched on the whole path, case-insensitively — NOT as a substring. A
 * substring test made "/api/v1/Auth/login-history" an auth-flow request because
 * it starts with the login path, so the client sent it with no Authorization
 * header, took the inevitable 401, and skipped the retry as well. Any future
 * route beginning with one of these words would have hit the same trap, and it
 * fails as a bare 401 with nothing pointing at the cause.
 *
 * Case-insensitive because the API's own routes are inconsistent: the login and
 * refresh paths capitalise the controller ("/api/v1/Auth/…") while the
 * two-factor ones do not ("/api/v1/auth/2fa/…"). Under the old exact-case
 * substring test the two-factor constant never matched anything at all.
 */
const ANONYMOUS_PATHS = new Set(
  [
    REFRESH_PATH,
    LOGIN_PATH,
    TWO_FACTOR_VERIFY_PATH,
    TWO_FACTOR_SIGN_IN_EMAIL_CODE_PATH,
    REGISTRATION_START_PATH,
    REGISTRATION_VERIFY_PATH,
    REGISTRATION_COMPLETE_PATH,
    EMAIL_CODE_START_PATH,
    EMAIL_CODE_VERIFY_PATH,
    EMAIL_CODE_SIGN_IN_PATH,
    EMAIL_CODE_RECOVER_PATH,
    NEW_PASSWORD_SIGN_IN_PATH,
    ORGANIZATION_SETUP_PATH,
    DELEGATION_CONSENT_PATH,
    ACCOUNT_BAR_PATH,
    PASSKEY_ASSERTION_OPTIONS_PATH,
    PASSKEY_ASSERTION_VERIFY_PATH,
    PASSKEY_ASSERTION_RECOVER_PATH,
    PASSKEY_LOOKUP_PATH,
    ...SESSIONLESS_PATHS,
  ].map((path) => path.toLowerCase())
)

function lowerCasePathname(url: string): string | null {
  try {
    return new URL(url, API_BASE_URL).pathname.toLowerCase()
  } catch {
    return null
  }
}

function isAuthFlow(url: string): boolean {
  const pathname = lowerCasePathname(url)
  return pathname !== null && ANONYMOUS_PATHS.has(pathname)
}

/**
 * The sign-in page's two passkey questions, answered 404 while passkeys are off: the
 * options on every load, and the lookup after the address (OI-280, REVIEW 159 F4).
 * That 404 is the shipped default, not a failure. Their callers read the status
 * alone, so the body is not read: a visitor whose every other request succeeds never
 * downloads the error codes (published-codes.ts), and the lookup's answer never waits
 * for them inside its three seconds, where a slow link would turn "off" into "unknown"
 * and the page would ask again at every "Continue".
 */
const PASSKEYS_OFF_PATHS = new Set(
  [PASSKEY_ASSERTION_OPTIONS_PATH, PASSKEY_LOOKUP_PATH].map((path) => path.toLowerCase())
)

function isPasskeysOffAnswer(request: Request, response: Response): boolean {
  if (response.status !== 404) return false
  const pathname = lowerCasePathname(request.url)
  return pathname !== null && PASSKEYS_OFF_PATHS.has(pathname)
}

const authMiddleware: Middleware = {
  async onRequest({ request }) {
    // Culture signal for backend localization (errors, validation, emails) —
    // sent on every request, including the anonymous login flow.
    request.headers.set("Accept-Language", i18n.language)

    // Which browser this is. A transport header rather than a body field,
    // because it describes the client and not the command: it used to ride in
    // the body of each request that mints a session, which made every such
    // endpoint responsible for remembering it. verify-email did not, so the
    // sign-in that completes registration was recorded under a signature
    // derived from an EMPTY device id, and the next real login — which did send
    // one — hashed to something else and was filed as a second browser, with a
    // "new device" email to match. Sent here, beside Accept-Language and above
    // the auth-flow early return, no endpoint can omit it and none has to know
    // about it. The IP and user agent already worked this way; this was the one
    // client fact that did not.
    //
    // On commands only: every endpoint that reads it is a POST, and a custom
    // header turns a cross-origin request into one the browser must clear with
    // an OPTIONS preflight first. On a GET it bought nothing and cost every
    // anonymous read of a sign-in page (branding, sign-in providers) one more
    // round trip before it could start.
    const deviceId = getDeviceId()
    if (deviceId && request.method !== "GET" && request.method !== "HEAD") {
      request.headers.set(DEVICE_ID_HEADER, deviceId)
    }

    if (isAuthFlow(request.url)) return request

    // Proactively refresh an expired/missing access token so requests rarely 401.
    // Without one the request is not sent, and the server's answer to the refresh
    // is the answer of the request.
    const token = await ensureFreshAccessToken()
    if (token instanceof Response) return token

    if (token) {
      request.headers.set("Authorization", `Bearer ${token}`)
    }
    return request
  },

  async onResponse({ request, response }) {
    if (response.ok) {
      // A token that a forced refresh produced has now been accepted (S12).
      const presented = bearerOf(request)
      if (presented) noteTokenAccepted(presented)
      return response
    }
    if (request.method === "HEAD") return response
    if (isPasskeysOffAnswer(request, response)) return response
    const failure = await withTransportStatus(response)
    if (response.status === 403) await announceMfaRequirement(failure)
    if (response.status === 400) await announceBotDefenseRefusal(failure)
    if (response.status !== 401 || isAuthFlow(request.url)) return failure

    if (!hasSession()) {
      emitSessionExpired()
      return failure
    }

    // A 401 on a request that presented no token was a foregone conclusion, and
    // refreshing on it would spend the same dead token a second time, which the
    // server reports as reuse. A sign-out's goes on with the cookie
    // (endCookieSession) and waits for no refresh.
    const rejected = bearerOf(request)
    if (
      rejected === null ||
      lowerCasePathname(request.url) === LOGOUT_PATH.toLowerCase()
    ) {
      return failure
    }

    // The token was refused, perhaps before it expired: its signing key was
    // withdrawn, or its session ended (S12). Force one refresh for that value so
    // a query retry succeeds. Only a final code there ends the session, and it
    // has already cleared it. When no refresh is available, that is what the
    // caller is told: nobody has said that its session is no longer valid.
    const result = await sharedRefresh({ rejected })
    if (result.status === "unavailable") return failureOf(result)
    if (!hasSession()) emitSessionExpired()
    return failure
  },
}

/**
 * The single, fully typed API client used across the app. Credentials are
 * included so the HttpOnly IdP session cookie is set at login and cleared at
 * logout (CORS restricts this to the explicitly allowed origins).
 */
export const api = createClient<paths>({
  baseUrl: API_BASE_URL,
  credentials: "include",
})
api.use(authMiddleware)

// Must run before anything reads the token store: it recovers from a refresh
// whose context died mid-flight, and asks the other tabs for a live access
// token so this one can skip its startup refresh entirely.
startTabSync()

/**
 * Token storage.
 *
 * Security posture:
 *   - Access token  -> kept in memory only, never written to disk. It is also
 *     published to the other same-origin tabs over a BroadcastChannel (see
 *     tab-sync.ts) so they can adopt a rotation instead of racing their own.
 *     That widens its reach from one tab to every tab of the origin; it does NOT
 *     widen it to disk, and nothing outside the origin can open that channel.
 *   - Refresh token -> NOT readable by this code once the API delivers it as a
 *     cookie. For the platform's own apps (IdentityProvider:FirstPartySpaOrigins
 *     with SpaRefreshCookieEnabled) the API sets it in a per-app HttpOnly,
 *     Secure, SameSite=Strict `__Host-` cookie on its own host, and the response
 *     body carries REFRESH_SENTINEL in its place. The browser attaches the cookie
 *     to the credentialed refresh request; no script — ours, an XSS, a hostile
 *     dependency — can read it or carry the session to another machine.
 *
 * `auth.refreshToken` stays the one session key, whichever mode the server
 * chose (the server decides; this code follows what it finds in storage):
 *   - REFRESH_SENTINEL: cookie mode. The key is only the session hint that says
 *     "there is a session to resume on reload".
 *   - any other value: a real token, still delivered in the body. That is the
 *     legacy mode, used while the switch is off, and the state a session stored
 *     before the switch is in until its first refresh migrates it to the cookie.
 * The key is never removed on migration — only on sign-out or a final refusal —
 * so an older bundle open in another tab, whose `storage` listener reads a
 * removal as a sign-out, never sees one (tab-sync.ts).
 *
 * The refresh token is SINGLE USE: the server rotates it and treats a second
 * presentation of the same value as theft, revoking every token the account
 * has. Whether it sits in localStorage or in the cookie jar, every tab of the
 * origin shares one copy, so every mutation here has a cross-tab consequence.
 * Read tab-sync.ts before changing anything below.
 */

import { decodeJwt } from "@authsystem/api/jwt"

const REFRESH_TOKEN_KEY = "auth.refreshToken"

/**
 * What the API puts in `refreshToken` when the real token went into the cookie.
 * Also what this app stores. Never a credential: sending it back is harmless,
 * and the server reads it as "no token in the body".
 */
export const REFRESH_SENTINEL = "__cookie__"

/**
 * LEGACY mode only: records the refresh token a context is about to spend, so
 * that a context which dies mid-flight can tell on the next load that it
 * consumed a token without ever learning the outcome. Replaying such a token is
 * what the server reports as reuse. See reconcilePendingRefresh().
 */
const PENDING_REFRESH_KEY = "auth.refreshPending"

/**
 * COOKIE mode: the name of the renewal under way, a random id (S14). A renewal
 * whose answer never arrived is asked again under the same name, by whichever tab
 * or load comes next, and the server gives it the same answer: the browser still
 * holds the cookie the first one spent, and has no way to know. No secret: it
 * says nothing without that cookie. See renewalId().
 */
const RENEWAL_ID_KEY = "auth.renewalId"
const RENEWAL_ID = /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i

/**
 * A sign-out whose request never reached the server. The cookie it should have
 * revoked is still valid, so the next load of the app retries the sign-out before
 * it shows anything signed in (auth-context.tsx). Holds a time, no secret.
 */
const LOGOUT_PENDING_KEY = "auth.logoutPending"

/**
 * Whether the cookie of a fresh cookie-mode sign-in has been proven by a refresh
 * yet: "unconfirmed" until the first refresh succeeds, "blocked" when that first
 * refresh found no cookie — the browser refused to store or send it. The login
 * page reads "blocked" to explain why the session ended.
 *
 * "unconfirmed" lives in sessionStorage, for this browser session only (OI-154).
 * Without "Stay signed in" the cookie is a browser-session cookie, which the
 * browser drops when it closes; the marker goes with it. A first refresh after a
 * restart then finds neither the cookie nor the marker, and blames nothing: the
 * session ended because the browser closed, and saying the browser refused the
 * cookie would send the next person at a shared computer to change a setting
 * that is fine. "blocked" lives in localStorage, for the login page of any tab.
 */
const COOKIE_CHECK_KEY = "auth.cookieCheck"

/**
 * The access token the last FORCED refresh produced (S12), until a request
 * carrying it succeeds. A forced refresh answers a token the server refused
 * before it expired; when its replacement is refused as well, the refusal is
 * not about the token's age, and forcing again would spend the session's
 * refresh token on every request. Origin-wide, like the session key: a success
 * in any tab lifts the guard for all of them. Only the token's `jti` is
 * written — never the token, which stays in memory (see the header above).
 */
const FORCED_REFRESH_KEY = "auth.forcedRefresh"

/**
 * A refused access token whose forced refresh the server answered with a wait
 * (429, S12): until when no other is asked for it. Without it, every request
 * still carrying that token would meet its 401 and ask again, exactly when the
 * server is busiest. The wait is all it keeps: after any other failure the next
 * refused request asks again, or "Try again" could do nothing for as long as
 * that token lives. Origin-wide like FORCED_REFRESH_KEY, holding the token's
 * `jti` and never the token; cleared with the session and by any newly stored
 * pair.
 */
const REFUSED_REFRESH_KEY = "auth.refusedRefresh"

let accessToken: string | null = null

/**
 * This tab's copy of the forced-refresh record, for when localStorage cannot be
 * read. Set by the tab that refreshed and, through the tab channel's `forced`
 * flag, by every tab that adopted the token (tab-sync.ts).
 */
let forcedInMemory: string | null = null

/** This tab's copy of the refused-refresh record, for when localStorage cannot be read. */
let refusedInMemory: string | null = null

/** This tab's copy of the renewal's name, for when localStorage cannot be read. */
let renewalInMemory: string | null = null

/**
 * Where localStorage cannot be read at all (a locked-down private mode), the
 * session state lives here instead. It starts TRUE so a load makes exactly one
 * attempt to resume a session from the cookie, and the first failed refresh
 * turns it off.
 */
let memorySession = true

/**
 * Bumped whenever the session is torn down or replaced by a sign-in. A refresh
 * that started before must not write its result afterwards, or it would
 * resurrect a session the user just ended, or put the old session's token over
 * the new one's; nor may its refusal clear the session that came after it.
 */
let generation = 0

/** Gives up on what was asked for this generation, when it is over. */
let generationOver = new AbortController()

/** Gives up on the sign-outs the server has not answered, when somebody signs in. */
let signOutsOver = new AbortController()

function read(key: string): string | null | undefined {
  try {
    return localStorage.getItem(key)
  } catch {
    return undefined
  }
}

function write(key: string, value: string): void {
  try {
    localStorage.setItem(key, value)
  } catch {
    /* storage unavailable (private mode) */
  }
}

function remove(key: string): void {
  try {
    localStorage.removeItem(key)
  } catch {
    /* ignore */
  }
}

/** This browser session's storage; unavailable reads as "nothing recorded". */
function readSession(key: string): string | null {
  try {
    return window.sessionStorage.getItem(key)
  } catch {
    return null
  }
}

function writeSession(key: string, value: string): void {
  try {
    window.sessionStorage.setItem(key, value)
  } catch {
    /* storage unavailable (private mode) */
  }
}

function removeSession(key: string): void {
  try {
    window.sessionStorage.removeItem(key)
  } catch {
    /* ignore */
  }
}

export function getAccessToken(): string | null {
  return accessToken
}

export function setAccessToken(token: string | null): void {
  accessToken = token
}

/** Snapshot of the session generation, to be passed back to setTokens(). */
export function currentGeneration(): number {
  return generation
}

/**
 * Aborted when this generation is over, for a renewal: its late answer would write
 * the cookie of a session that was signed out, over the one of whoever came next.
 */
export function generationSignal(): AbortSignal {
  return generationOver.signal
}

/**
 * Aborted when a sign-in stores a session, for a sign-out: its late answer removes
 * the browser's cookies, which are the new session's by then.
 */
export function signOutSignal(): AbortSignal {
  return signOutsOver.signal
}

function startNewGeneration(): void {
  generation += 1
  generationOver.abort()
  generationOver = new AbortController()
}

/** Gives up on the sign-outs still on their way: a session was stored since. */
export function dropSignOuts(): void {
  signOutsOver.abort()
  signOutsOver = new AbortController()
}

/** A sign-in replaced the session: what was asked for the one before no longer counts. */
export function noteSignIn(): void {
  startNewGeneration()
  dropSignOuts()
}

/**
 * The raw value of the session key: REFRESH_SENTINEL, a legacy token, or null.
 * For comparisons only — use legacyRefreshToken() for anything you would SEND.
 */
export function getRefreshToken(): string | null {
  return read(REFRESH_TOKEN_KEY) ?? null
}

/**
 * Whether there is a session to resume: the session key exists, whatever it
 * holds. This is the question the app asks at boot, before an upload retry, on
 * a 401 — never "can I read a refresh token?", which cookie mode answers "no".
 */
export function hasSession(): boolean {
  const value = read(REFRESH_TOKEN_KEY)
  return value === undefined ? memorySession : value !== null
}

/**
 * The refresh token to send in the request body, or null when there is none to
 * send — cookie mode, or no session. REFRESH_SENTINEL is never returned: it is
 * not a token, and must never be treated as one to migrate.
 */
export function legacyRefreshToken(): string | null {
  const value = getRefreshToken()
  return value && value !== REFRESH_SENTINEL ? value : null
}

/** True when the stored session is a cookie session. */
export function isCookieSession(): boolean {
  return getRefreshToken() === REFRESH_SENTINEL
}

/**
 * Stores a token pair — `refresh` as the API delivered it, real or
 * REFRESH_SENTINEL. A refresh supplies the generation it started in: when that
 * is over, the session was torn down or replaced while it was in flight and the
 * result is dropped; the return value says whether the pair was stored. A
 * sign-in supplies none (noteSignIn), and ends a sign-out that is still asked for:
 * the cookie that one was for is gone, and its mark would speak for a new session.
 */
export function setTokens(
  access: string,
  refresh: string,
  expectedGeneration?: number
): boolean {
  if (expectedGeneration === undefined) {
    noteSignIn()
    forgetRenewal()
    clearLogoutPending()
  } else if (expectedGeneration !== generation) return false

  accessToken = access
  memorySession = true
  write(REFRESH_TOKEN_KEY, refresh)
  // A new pair: whatever was recorded about a refused token is over.
  refusedInMemory = null
  remove(REFUSED_REFRESH_KEY)
  return true
}

export function clearTokens(): void {
  startNewGeneration()
  accessToken = null
  memorySession = false
  forcedInMemory = null
  refusedInMemory = null
  remove(REFRESH_TOKEN_KEY)
  remove(PENDING_REFRESH_KEY)
  forgetRenewal()
  remove(FORCED_REFRESH_KEY)
  remove(REFUSED_REFRESH_KEY)
}

/**
 * What the forced-refresh record holds for `token`: its `jti`, or, for a token
 * without one, the token itself — kept in memory only, never written.
 */
function forcedRecordOf(token: string): { id: string; persist: boolean } {
  const jti = decodeJwt(token)?.jti
  return typeof jti === "string" && jti
    ? { id: `jti:${jti}`, persist: true }
    : { id: token, persist: false }
}

/** A forced refresh just produced `token`: record it for every tab of the origin. */
export function markForcedRefresh(token: string): void {
  const record = forcedRecordOf(token)
  forcedInMemory = record.id
  if (record.persist) write(FORCED_REFRESH_KEY, record.id)
}

/**
 * Another tab's forced refresh produced `token`, which this tab adopted. Only
 * this tab's copy is set: the producer already wrote the origin-wide record, and
 * writing it again could restore a guard that a success has lifted meanwhile.
 */
export function adoptForcedRefresh(token: string): void {
  forcedInMemory = forcedRecordOf(token).id
}

/** True when `token` came from a forced refresh and no request with it has succeeded yet. */
export function isForcedRefresh(token: string): boolean {
  const record = forcedRecordOf(token)
  const stored = record.persist ? read(FORCED_REFRESH_KEY) : undefined
  return stored === undefined ? forcedInMemory === record.id : stored === record.id
}

/** No other forced refresh for the refused `token` before `notBefore` (epoch ms), in any tab of the origin. */
export function recordRefusedRefresh(token: string, notBefore: number): void {
  const record = forcedRecordOf(token)
  const value = JSON.stringify({ id: record.id, notBefore })
  refusedInMemory = value
  if (record.persist) write(REFUSED_REFRESH_KEY, value)
}

/** From when a forced refresh may be asked again for the refused `token` (epoch ms), or null when no wait was recorded. */
export function getRefusedRefresh(token: string): number | null {
  const record = forcedRecordOf(token)
  const stored = record.persist ? read(REFUSED_REFRESH_KEY) : undefined
  const value = stored === undefined ? refusedInMemory : stored
  if (!value) return null
  try {
    const parsed = JSON.parse(value) as { id?: unknown; notBefore?: unknown }
    return parsed.id === record.id && typeof parsed.notBefore === "number"
      ? parsed.notBefore
      : null
  } catch {
    return null // unreadable: nothing recorded
  }
}

/** A request carrying `token` succeeded: a later refusal of it is worth a forced refresh again. */
export function noteTokenAccepted(token: string): void {
  const stored = read(FORCED_REFRESH_KEY)
  if (forcedInMemory === null && !stored) return

  const { id } = forcedRecordOf(token)
  if (forcedInMemory === id) forcedInMemory = null
  if (stored === id) remove(FORCED_REFRESH_KEY)
}

/** LEGACY: records that `token` is being spent right now. */
export function markRefreshPending(token: string): void {
  write(PENDING_REFRESH_KEY, token)
}

export function clearRefreshPending(): void {
  remove(PENDING_REFRESH_KEY)
}

export function getPendingRefresh(): string | null {
  return read(PENDING_REFRESH_KEY) ?? null
}

/** The name on record, or null: anything that is not one would be refused with every renewal. */
function knownRenewal(): string | null {
  const stored = read(RENEWAL_ID_KEY)
  const id = stored === undefined ? renewalInMemory : stored
  return id && RENEWAL_ID.test(id) ? id : null
}

/** COOKIE: the name to renew under: the unfinished renewal's, or a new one, kept for every tab. */
export function renewalId(): string {
  const known = knownRenewal()
  if (known) return known

  const id = crypto.randomUUID()
  renewalInMemory = id
  write(RENEWAL_ID_KEY, id)
  return id
}

/** COOKIE: the renewal `id` has its answer. A later one, begun meanwhile by another tab, keeps its name. */
export function finishRenewal(id: string): void {
  if (knownRenewal() === id) forgetRenewal()
}

function forgetRenewal(): void {
  renewalInMemory = null
  remove(RENEWAL_ID_KEY)
}

/**
 * Records that a sign-out has not reached the server yet, and which session it
 * was for (the access token's `sid`, when known). The retry ends that session
 * only: if the cookie belongs to a newer sign-in by then, it is left alone.
 */
export function markLogoutPending(sessionId: string | null, now = Date.now()): void {
  write(LOGOUT_PENDING_KEY, JSON.stringify({ at: now, sid: sessionId }))
}

/** The session a pending sign-out was for, or null when it is unknown. */
export function getLogoutPendingSession(): string | null {
  const value = read(LOGOUT_PENDING_KEY)
  if (!value) return null
  try {
    const parsed = JSON.parse(value) as { sid?: unknown }
    return typeof parsed?.sid === "string" && parsed.sid ? parsed.sid : null
  } catch {
    return null
  }
}

export function clearLogoutPending(): void {
  remove(LOGOUT_PENDING_KEY)
}

export function isLogoutPending(): boolean {
  const value = read(LOGOUT_PENDING_KEY)
  return value !== null && value !== undefined
}

/**
 * A cookie-mode sign-in just happened; its cookie is not proven yet. A note
 * left by an earlier session that the browser refused goes: this is a new one.
 */
export function markCookieUnconfirmed(): void {
  writeSession(COOKIE_CHECK_KEY, "unconfirmed")
  remove(COOKIE_CHECK_KEY)
}

/** The first refresh presented the cookie successfully. */
export function confirmCookie(): void {
  removeSession(COOKIE_CHECK_KEY)
}

/**
 * The first refresh after a cookie-mode sign-in found no cookie. Recorded only
 * while unconfirmed in this browser session, so neither a cookie that worked and
 * later expired nor a browser-session cookie the browser dropped on closing is
 * blamed on the browser.
 */
export function noteCookieMissing(): void {
  if (readSession(COOKIE_CHECK_KEY) === "unconfirmed") {
    write(COOKIE_CHECK_KEY, "blocked")
    removeSession(COOKIE_CHECK_KEY)
  }
}

/** A sign-in that did not use the cookie: nothing to prove, nothing to blame. */
export function clearCookieCheck(): void {
  remove(COOKIE_CHECK_KEY)
  removeSession(COOKIE_CHECK_KEY)
}

/** True when the last session ended because the browser withheld the cookie. */
export function isCookieBlocked(): boolean {
  return read(COOKIE_CHECK_KEY) === "blocked"
}

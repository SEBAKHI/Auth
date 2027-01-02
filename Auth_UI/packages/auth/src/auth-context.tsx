/* eslint-disable react-refresh/only-export-components */
import { useQueryClient } from "@tanstack/react-query"
import * as React from "react"

import {
  api,
  completePendingLogout,
  endCookieSession,
  SESSION_EXPIRED_EVENT,
  type CookieSignOutOutcome,
} from "@authsystem/api/client"
import { getErrorStatus } from "@authsystem/api/errors"
import { claimToArray, decodeJwt } from "@authsystem/api/jwt"
import {
  MFA_REQUIRED_EVENT,
  readMfaRequirement,
  type MfaRequirement,
} from "@authsystem/api/mfa-requirement"
import { resetUserScopedCache } from "@authsystem/api/query"
import {
  fetchWithinLimit,
  hasFreshAccessToken,
  publishAccountChanged,
  SIGN_OUT_ANSWER_AWAITED_MS,
  SIGN_OUT_RETRY_MS,
} from "@authsystem/api/tab-sync"
import {
  REFRESH_SENTINEL,
  clearCookieCheck,
  clearLogoutPending,
  clearTokens,
  currentGeneration,
  getAccessToken,
  hasSession,
  isLogoutPending,
  legacyRefreshToken,
  markCookieUnconfirmed,
  markLogoutPending,
  setTokens,
  signOutSignal,
} from "@authsystem/api/token-store"
import i18n, {
  applyLanguage,
  persistLanguage,
  SUPPORTED_LANGUAGES,
  type LanguageCode,
} from "@authsystem/i18n"
import { readFlowHints } from "@authsystem/i18n/flow-hints"
import { setActiveTimeZone } from "@authsystem/i18n/timezone"
import { setDataTableScope } from "@authsystem/ui/data-table/storage"
import type { UserInfo } from "@authsystem/api/types"

import {
  clearPendingTwoFactorChallenge,
  getPendingStaySignedIn,
  setPendingTwoFactorChallenge,
  type TwoFactorMethod,
} from "./pending-challenge"
import { toEmailCodeNextStep, type EmailCodeNextStep } from "./email-code"
import { withRetryAfter } from "./passkey/passkey-errors"
import type { AuthenticationResponseJSON } from "./passkey/webauthn"
import { permissionMatches } from "./permission-matching"
import { markRecoveryCodeSignIn } from "./recovery-code-notice"
import { accountName, refreshRememberedAccount } from "./remembered-accounts"
import { challengeEnded } from "./sign-in-method"
import { clearSignInMarker } from "./sign-in-marker"

/**
 * "unavailable": a session is held here, no account is loaded, and reading it
 * failed for a reason that is not the end of the session (S14).
 */
type AuthStatus =
  "loading" | "authenticated" | "unauthenticated" | "unavailable"

/** The signed-in account, or why it could not be read: never a rejection. */
async function readAccount(): Promise<
  { user: UserInfo } | { failure: unknown }
> {
  try {
    const { data, error } = await api.GET("/api/v1/Auth/me", {
      fetch: fetchWithinLimit,
    })
    return data ? { user: data } : { failure: error }
  } catch (failure) {
    return { failure }
  }
}

/**
 * Whether somebody else signed in since `generation`, while `account` was being
 * read: their sign-in shows its own. Without one the answer is always taken: a page
 * that ignored it would load for ever.
 */
function isReplaced(account: UserInfo, generation: number): boolean {
  const holder = decodeJwt(getAccessToken() ?? "")?.sub
  return (
    generation !== currentGeneration() &&
    typeof holder === "string" &&
    holder.toLowerCase() !== account.id?.toLowerCase()
  )
}

/**
 * Provider-specific sign-in extras: Apple sends the one-time authorization
 * code (exchanged server-side for the revocable refresh token) and, on the
 * FIRST authorization only, the user's name.
 */
export interface ExternalLoginExtras {
  authorizationCode?: string
  givenName?: string
  familyName?: string
  /** The sign-in page's "Stay signed in" box (OI-154); absent is false. */
  staySignedIn?: boolean
}

/**
 * The last step of a verify-first sign-up. The address is not a member: the
 * server knows it from the handle, and a body that named one would be a body
 * a caller could name differently.
 */
export interface CompleteRegistrationInput {
  pendingId: string
  otp: string
  /**
   * Absent when the deployment signs new accounts up without one (OI-215): the
   * account then signs in with a code emailed to it.
   */
  password?: string
  /** Absent when the deployment asks for no name (OI-215). */
  firstName?: string
  lastName?: string
  timeZone?: string
  /** The sign-in page's "Stay signed in" answer (OI-359); false where there is no box. */
  staySignedIn: boolean
}

/** The code of a sign-in by emailed code, presented to finish it (OI-215). */
export interface EmailCodeSignInInput {
  pendingId: string
  otp: string
  /**
   * Add-only: an account with a password proves it too, as the "sign in again"
   * dialog asks before a security change.
   */
  requireFullProof: boolean
  staySignedIn: boolean
}

/** The code of a sign-in by emailed code, presented to recover an account waiting for deletion. */
export interface EmailCodeRecoveryInput {
  pendingId: string
  otp: string
  /** The authenticator app's code, or a recovery code, once the server asked for it. */
  twoFactorCode?: string
  requireFullProof: boolean
}

/**
 * A sign-in by emailed code ends like any other — a session or a challenge — or,
 * with no session issued, names what comes next: the password, the recovery of
 * an account waiting for deletion, or a new account (OI-215).
 */
export type EmailCodeSignInResult =
  | LoginResult
  | { status: "nextStep"; nextStep: EmailCodeNextStep }

const KNOWN_TWO_FACTOR_METHODS: readonly TwoFactorMethod[] = [
  "totp",
  "recovery",
  "email",
]

/**
 * The server's list as this build knows it: names it does not know are dropped,
 * and a list left empty — or none at all — reads as "not said", the screen every
 * account always saw.
 */
export function toTwoFactorMethods(
  names: readonly string[] | null | undefined
): readonly TwoFactorMethod[] | null {
  const known = (names ?? []).filter((name): name is TwoFactorMethod =>
    KNOWN_TWO_FACTOR_METHODS.includes(name as TwoFactorMethod)
  )
  return known.length > 0 ? known : null
}

/**
 * A sign-in with no second step left: a session, or the ticket to choose the
 * new password the account owes before it gets one (OI-318).
 */
export type SignInOutcome =
  /** `firstSignIn`: the server said this is the first sign-in the account ever completed (OI-357). */
  | { status: "authenticated"; firstSignIn?: true }
  | { status: "passwordChangeRequired"; ticket: string }

export type LoginResult =
  | SignInOutcome
  | {
      status: "twoFactorRequired"
      challengeToken: string
      /**
       * How the second step may be completed (S24); null from a server that
       * predates the list, which means the screen every account always saw.
       */
      methods: readonly TwoFactorMethod[] | null
    }

interface AuthContextValue {
  status: AuthStatus
  /** Why the account could not be read, when the status is "unavailable". */
  accountFailure: unknown
  user: UserInfo | null
  roles: string[]
  permissions: string[]
  /**
   * What this session must still prove before its token carries the account's
   * platform authority; "none" for everyone else (S08). The server enforces it;
   * this decides which page to show.
   */
  mfaRequirement: MfaRequirement
  hasPermission: (permission: string | undefined) => boolean
  hasAnyPermission: (permissions: string[]) => boolean
  /**
   * Signs in with the password. `staySignedIn` is the sign-in page's "Stay
   * signed in" box (OI-154): absent or false, the sign-in ends with the browser.
   * `botToken` is the page's bot-check token (S13), omitted when there is none.
   */
  login: (
    email: string,
    password: string,
    staySignedIn?: boolean,
    botToken?: string
  ) => Promise<LoginResult>
  loginExternal: (
    provider: string,
    idToken: string,
    nonce?: string,
    extras?: ExternalLoginExtras
  ) => Promise<LoginResult>
  recoverAccount: (
    email: string,
    password: string,
    twoFactorCode?: string
  ) => Promise<LoginResult>
  recoverAccountExternal: (
    provider: string,
    idToken: string,
    nonce?: string,
    twoFactorCode?: string
  ) => Promise<LoginResult>
  /**
   * Completes a challenged sign-in with a code: from the authenticator app
   * ("totp"), a recovery code ("recovery"), or the emailed code ("email", S24).
   */
  completeTwoFactor: (
    challengeToken: string,
    code: string,
    method: TwoFactorMethod
  ) => Promise<SignInOutcome>
  /**
   * Chooses the new password an account owes and ends the sign-in it was asked
   * at (OI-318): the ticket stands for that sign-in's proof.
   */
  signInWithNewPassword: (
    ticket: string,
    newPassword: string,
    confirmNewPassword: string
  ) => Promise<SignInOutcome>
  completeEmailVerification: (email: string, otp: string) => Promise<LoginResult>
  completeRegistration: (input: CompleteRegistrationInput) => Promise<LoginResult>
  /** Spends a matched emailed code to sign in (OI-215). */
  signInWithEmailCode: (input: EmailCodeSignInInput) => Promise<EmailCodeSignInResult>
  /** Spends a matched emailed code to recover an account waiting for deletion. */
  recoverWithEmailCode: (input: EmailCodeRecoveryInput) => Promise<EmailCodeSignInResult>
  /**
   * Signs in with a passkey (S20): the browser's answer to the options the page
   * fetched. The passkey proves two factors, so no second step follows, and a
   * passkey of another account signs that account in. `staySignedIn` is the
   * sign-in page's box; absent or false, the sign-in ends with the browser.
   */
  loginWithPasskey: (credential: AuthenticationResponseJSON, staySignedIn?: boolean) => Promise<LoginResult>
  /**
   * Cancels the pending deletion of the passkey's account and signs it in
   * (D-S20-6 (a)), as the recovery's password, provider and emailed-code entries do.
   */
  recoverWithPasskey: (credential: AuthenticationResponseJSON) => Promise<LoginResult>
  /**
   * Signs this browser out. Settles once nothing is signed in here; with
   * `untilAnswered`, once the server has answered too (20 seconds at most), for
   * a page that leaves the app right after. `onConfirmed` is called once, when the
   * server says that the session ended: at that answer or a later one, and never
   * after a sign-in. Only then may a page say "signed out".
   */
  logout: (options?: LogoutOptions) => Promise<void>
  /**
   * A sign-out of this browser that the server has not confirmed (OI-184): asked
   * for by this tab, and refused for now or without an answer for 3 seconds. It is
   * asked for again until it is settled, and over as soon as somebody signs in.
   */
  signOutUnfinished: boolean
  /** Reads the account again. A failure ends nothing: see "unavailable". */
  refreshUser: () => Promise<void>
  /**
   * Reads the account again and says whether it could: true when the account
   * was updated; false when the read failed (a 5xx, a dropped connection), and
   * then nothing changed. A session that is really over still ends through the
   * client's 401 path. For a page that says "try again" itself.
   */
  rereadUser: () => Promise<boolean>
}

interface LogoutOptions {
  untilAnswered?: boolean
  onConfirmed?: () => void
}

const AuthContext = React.createContext<AuthContextValue | undefined>(undefined)

/**
 * Permissions/roles come from the access-token claims, falling back to /me. The
 * two-factor requirement the other way round, like the profile: /me (or the
 * sign-in's user info) first, then the token's mfa_req.
 */
function derive(user: UserInfo | null): {
  roles: string[]
  permissions: string[]
  mfaRequirement: MfaRequirement
} {
  const token = getAccessToken()
  const claims = token ? decodeJwt(token) : null

  const permissions =
    user?.permissions && user.permissions.length > 0
      ? user.permissions
      : claimToArray(claims?.permissions)
  const roles =
    user?.roles && user.roles.length > 0
      ? user.roles
      : claimToArray(claims?.roles)
  const mfaRequirement = readMfaRequirement(user?.mfaRequirement ?? claims?.mfa_req)

  return { roles, permissions, mfaRequirement }
}

export function AuthProvider({ children }: { children: React.ReactNode }) {
  // The session key says "there is a session to resume", whether it holds the
  // cookie sentinel or a legacy token (token-store.ts).
  const [status, setStatus] = React.useState<AuthStatus>(() =>
    hasSession() ? "loading" : "unauthenticated"
  )
  const [accountFailure, setAccountFailure] = React.useState<unknown>(null)
  const [user, setUser] = React.useState<UserInfo | null>(null)
  // Read from context rather than importing the singleton: the provider is
  // mounted inside QueryClientProvider in both apps, and a test that renders
  // AuthProvider with its own client must be able to observe the reset.
  const queryClient = useQueryClient()

  const { roles, permissions, mfaRequirement } = React.useMemo(() => derive(user), [user])

  // Adopt the profile's preferred language once per session, so a login on a
  // fresh browser follows the profile without fighting a mid-session toggle.
  const languageAdoptedRef = React.useRef(false)
  const applyProfilePreferences = React.useCallback(
    (profile: UserInfo | null | undefined) => {
      setActiveTimeZone(profile?.timeZone)
      // Binds stored table layouts to this account and pulls the server copy.
      // Without it, two accounts on one browser share one set of layouts.
      setDataTableScope(profile?.id ?? null)
      // The sign-in page's list shows the account as it is today: an address or
      // a name changed in Profile is put right there. Never added from here.
      if (profile) {
        refreshRememberedAccount({
          id: profile.id,
          email: profile.email,
          name: accountName(profile.firstName, profile.lastName),
        })
      }

      if (languageAdoptedRef.current) return
      languageAdoptedRef.current = true
      // An application's language is in force for this flow: its pages stay in
      // it, and nothing is stored over the user's own choice.
      if (readFlowHints().language) return
      const code = profile?.preferredLanguage
      const supported = SUPPORTED_LANGUAGES.some((l) => l.code === code)
      if (code && supported && i18n.language !== code) {
        persistLanguage(code as LanguageCode)
        void applyLanguage(code as LanguageCode)
      }
    },
    []
  )

  const loadCurrentUser = React.useCallback(async () => {
    const generation = currentGeneration()
    let read = await readAccount()
    // Refused, and the session is still held: the client renewed the token after
    // the answer. Asked once more, with that one.
    if (
      "failure" in read &&
      getErrorStatus(read.failure) === 401 &&
      hasSession()
    ) {
      read = await readAccount()
    }

    if (!hasSession()) {
      setUser(null)
      setStatus("unauthenticated")
      // The session is gone but the tab is not: whatever the previous account
      // left in the cache would otherwise be waiting for whoever signs in next.
      void resetUserScopedCache(queryClient)
      return
    }
    if ("failure" in read) {
      // Not the end of the session: only the server's final word is (S14). An
      // account already loaded stays, and so does the page over it.
      setAccountFailure(read.failure)
      setStatus((current) =>
        current === "authenticated" ? current : "unavailable"
      )
      return
    }
    if (isReplaced(read.user, generation)) return
    setUser(read.user)
    setStatus("authenticated")
    applyProfilePreferences(read.user)
  }, [applyProfilePreferences, queryClient])

  // While a sign-out is unfinished: the signal of the sign-ins since. The first of
  // them, here or in another tab, aborts it, and the sign-out is no longer spoken of.
  const [unfinishedUntil, setUnfinishedUntil] =
    React.useState<AbortSignal | null>(null)
  const signOutUnfinished = React.useSyncExternalStore(
    React.useCallback(
      (changed) => {
        unfinishedUntil?.addEventListener("abort", changed)
        return () => unfinishedUntil?.removeEventListener("abort", changed)
      },
      [unfinishedUntil]
    ),
    () => unfinishedUntil?.aborted === false
  )
  // Who asked to be told that the sign-out is confirmed, unless somebody signs in first.
  const toTellRef = React.useRef<{
    confirmed: () => void
    over: AbortSignal
  } | null>(null)

  /**
   * Follows one request of this tab that finishes a sign-out: what the page may
   * say about it, from the answer, or from its missing for 3 seconds.
   */
  const followSignOut = React.useCallback(
    async (asked: Promise<CookieSignOutOutcome | null>) => {
      const over = signOutSignal()
      // Nothing to say once the mark is gone (another tab got the answer), or
      // while a session is held here.
      const notSettled = () =>
        setUnfinishedUntil(isLogoutPending() && !hasSession() ? over : null)

      const timer = window.setTimeout(notSettled, SIGN_OUT_ANSWER_AWAITED_MS)
      const outcome = await asked
      window.clearTimeout(timer)
      if (outcome === "unknown") {
        notSettled()
        return
      }

      setUnfinishedUntil(null)
      const toTell = toTellRef.current
      toTellRef.current = null
      if (
        outcome === "ended" &&
        toTell &&
        !toTell.over.aborted &&
        !hasSession()
      )
        toTell.confirmed()
    },
    []
  )

  // Bootstrap an existing session on first load (silent refresh via middleware).
  // A sign-out that never reached the server left the refresh cookie valid, and
  // may even have left the session key (a tab closed mid sign-out). It is
  // finished FIRST (client.ts, completePendingLogout): nothing signed in is
  // shown before it settles, and a session it ended is not resumed.
  React.useEffect(() => {
    let active = true
    // Cross an async boundary before the request so bootstrap cannot create a
    // cascading render from the effect that installed it.
    const timer = window.setTimeout(() => {
      void (async () => {
        await followSignOut(completePendingLogout())
        if (!active) return
        if (!hasSession()) {
          setStatus("unauthenticated")
          return
        }
        await loadCurrentUser()
      })()
    }, 0)
    return () => {
      active = false
      window.clearTimeout(timer)
    }
  }, [followSignOut, loadCurrentUser])

  // A sign-out the server has not confirmed, and nobody signed in here since: the
  // server is asked again until it answers, and the page says so meanwhile.
  React.useEffect(() => {
    if (status !== "unauthenticated" || !isLogoutPending()) return

    let timer = 0
    let active = true
    const schedule = () => {
      timer = window.setTimeout(() => {
        void followSignOut(completePendingLogout()).then(() => {
          if (active && isLogoutPending()) schedule()
        })
      }, SIGN_OUT_RETRY_MS)
    }
    schedule()
    return () => {
      active = false
      window.clearTimeout(timer)
    }
  }, [followSignOut, status])

  // React to a non-recoverable session loss raised by the API client.
  React.useEffect(() => {
    const handler = () => {
      setUser(null)
      setStatus("unauthenticated")
      setActiveTimeZone(null)
      setDataTableScope(null)
      // The most dangerous of the four resets. An expiry ends the session
      // without anyone choosing to leave, so the app is mid-screen with its
      // queries populated, and the next sign-in on this tab is the likeliest of
      // all to be a different person. Note that scoping a key by user id could
      // not have covered this case: there is no id to scope by here.
      void resetUserScopedCache(queryClient)
    }
    window.addEventListener(SESSION_EXPIRED_EVENT, handler)
    return () => window.removeEventListener(SESSION_EXPIRED_EVENT, handler)
  }, [queryClient])

  // A background refresh withheld the platform authority while a page was open
  // (S08): read the account again, so RequireMfaSatisfied sees the requirement
  // and leaves the page that is failing. Only while this tab still believes
  // nothing is owed — once it knows, more refusals have nothing to add.
  //
  // Not through loadCurrentUser: this only brings a loaded account up to date,
  // and says whether it did. A failed read changes nothing, and the next refused
  // request raises the event again. A session that is really over still ends
  // through the client's 401 path, as everywhere else.
  const rereadUser = React.useCallback(async (): Promise<boolean> => {
    const generation = currentGeneration()
    const read = await readAccount()
    if ("failure" in read || !hasSession()) return false
    if (isReplaced(read.user, generation)) return false
    setUser(read.user)
    return true
  }, [])

  const mfaRequirementRef = React.useRef(mfaRequirement)
  const rereadingRef = React.useRef(false)
  // A layout effect: what the page shows and what the handler below knows change in
  // the same step, so a refusal right after it reads nothing.
  React.useLayoutEffect(() => {
    mfaRequirementRef.current = mfaRequirement
  }, [mfaRequirement])
  React.useEffect(() => {
    const handler = () => {
      // A page's parallel queries all fail at once: one read answers them all.
      if (mfaRequirementRef.current !== "none" || rereadingRef.current) return
      rereadingRef.current = true
      void rereadUser().finally(() => {
        rereadingRef.current = false
      })
    }
    window.addEventListener(MFA_REQUIRED_EVENT, handler)
    return () => window.removeEventListener(MFA_REQUIRED_EVENT, handler)
  }, [rereadUser])

  // Shared tail of every login variant: a 2FA challenge (no tokens yet, the
  // verify step completes the session), a new password to choose first (no
  // tokens either), or a full token response.
  // `staySignedIn` rides with a challenge to the second factor, in memory only;
  // only the password, provider, emailed-code, passkey and new-account sign-ins
  // have one to give (OI-154, OI-215, OI-359).
  const adoptLoginResponse = React.useCallback(
    (
      data: {
        token?: { accessToken: string; refreshToken: string } | null
        user?: UserInfo | null
        passwordChangeTicket?: string | null
        twoFactorChallengeToken?: string | null
        twoFactorMethods?: string[] | null
        twoFactorEmailCode?: {
          expiresAt?: string | null
          maskedEmail?: string | null
          sendsRemaining?: number | string | null
        } | null
        firstSignIn?: boolean | null
      },
      staySignedIn = false
    ): LoginResult => {
      if (data.twoFactorChallengeToken) {
        // The methods ride with the token they were offered for, in memory and
        // in the navigation state, and are dropped with it. So does the code the
        // server emailed with the challenge (D-243), in memory only.
        const methods = toTwoFactorMethods(data.twoFactorMethods)
        const sent = data.twoFactorEmailCode
        setPendingTwoFactorChallenge(
          data.twoFactorChallengeToken,
          staySignedIn,
          methods,
          sent && methods?.includes("email")
            ? {
                expiresAt: sent.expiresAt ?? null,
                maskedEmail: sent.maskedEmail ?? "",
                sendsRemaining: Number(sent.sendsRemaining ?? 0),
                receivedAt: Date.now(),
              }
            : null
        )
        return {
          status: "twoFactorRequired",
          challengeToken: data.twoFactorChallengeToken,
          methods,
        }
      }
      // The account owes a new password (OI-318). Nobody is signed in, so this
      // browser keeps what it had: only the second step, if there was one, is
      // over. An answer with a token is a session, whatever else it says.
      if (!data.token && data.passwordChangeTicket) {
        clearPendingTwoFactorChallenge()
        return {
          status: "passwordChangeRequired",
          ticket: data.passwordChangeTicket,
        }
      }
      if (!data.token || !data.user) {
        throw new Error("Login failed")
      }

      // The challenge is settled, so its mirrored destination has served its
      // purpose too. Leaving it set would let a later sign-in in the same tab
      // pick up a stale pending request and resume someone else's flow.
      clearPendingTwoFactorChallenge()
      // Before the tokens, not after: from this line on every query in the
      // cache would be read as belonging to the incoming account. The other
      // three resets should have left nothing behind, which is exactly why this
      // one is worth keeping — it is the only reset that runs on the path where
      // a mistake becomes someone else's data.
      void resetUserScopedCache(queryClient)
      // A sign-in over a session: only this tab was reset above, and the others
      // are told once the new tokens are stored. Each knows its own account.
      const replacing = hasSession()
      // The one place a sign-in stores its tokens. The refresh value is stored
      // as the API delivered it: the cookie sentinel, or a real token while the
      // cookie delivery is off. A cookie sign-in is not proven until its first
      // refresh finds the cookie (client.ts, performRefresh).
      setTokens(data.token.accessToken, data.token.refreshToken)
      if (data.token.refreshToken === REFRESH_SENTINEL) markCookieUnconfirmed()
      else clearCookieCheck()
      if (replacing) publishAccountChanged(data.user.id)
      setUser(data.user)
      setStatus("authenticated")
      applyProfilePreferences(data.user)

      return data.firstSignIn === true
        ? { status: "authenticated", firstSignIn: true }
        : { status: "authenticated" }
    },
    [applyProfilePreferences, queryClient]
  )

  const login = React.useCallback(
    async (
      email: string,
      password: string,
      staySignedIn = false,
      botToken?: string
    ): Promise<LoginResult> => {
      // The browser identifier is no longer passed here. It rides on every
      // request as a header set by the API client, so the three flows that used
      // to remember it and the two that forgot are now identical.
      const { data, error } = await api.POST("/api/v1/Auth/login", {
        // The bot-check token is omitted, not null, when there is none (BD2).
        body: { email, password, staySignedIn, ...(botToken ? { botToken } : {}) },
      })
      if (error || !data) {
        throw error ?? new Error("Login failed")
      }

      return adoptLoginResponse(data, staySignedIn)
    },
    [adoptLoginResponse]
  )

  const loginExternal = React.useCallback(
    async (
      provider: string,
      idToken: string,
      nonce?: string,
      extras?: ExternalLoginExtras
    ): Promise<LoginResult> => {
      const staySignedIn = extras?.staySignedIn ?? false
      const { data, error } = await api.POST("/api/v1/Auth/external-login", {
        body: {
          provider,
          idToken,
          nonce,
          authorizationCode: extras?.authorizationCode,
          givenName: extras?.givenName,
          familyName: extras?.familyName,
          staySignedIn,
        },
      })
      if (error || !data) {
        throw error ?? new Error("External login failed")
      }

      return adoptLoginResponse(data, staySignedIn)
    },
    [adoptLoginResponse]
  )

  // Grace-period recovery: cancels a pending account deletion, restores the
  // account and signs the user in — the response is a full login body, so it
  // rides the same shared tail.
  const recoverAccount = React.useCallback(
    async (
      email: string,
      password: string,
      twoFactorCode?: string
    ): Promise<LoginResult> => {
      const { data, error } = await api.POST("/api/v1/Auth/deletion/recover", {
        body: { email, password, twoFactorCode },
      })
      if (error || !data) {
        throw error ?? new Error("Account recovery failed")
      }
      // The 202 that says where an emailed code went (S24) answers only a request
      // that asked for one, which this never does: without a sign-in it failed.
      if ("maskedEmail" in data) {
        throw new Error("Account recovery answered with a code sent")
      }

      return adoptLoginResponse(data)
    },
    [adoptLoginResponse]
  )

  const recoverAccountExternal = React.useCallback(
    async (
      provider: string,
      idToken: string,
      nonce?: string,
      twoFactorCode?: string
    ): Promise<LoginResult> => {
      const { data, error } = await api.POST(
        "/api/v1/Auth/deletion/recover-external",
        {
          body: { provider, idToken, nonce, twoFactorCode },
        }
      )
      if (error || !data) {
        throw error ?? new Error("Account recovery failed")
      }

      return adoptLoginResponse(data)
    },
    [adoptLoginResponse]
  )

  const completeTwoFactor = React.useCallback(
    async (
      challengeToken: string,
      code: string,
      method: TwoFactorMethod
    ): Promise<SignInOutcome> => {
      // The sign-in page's choice when it opened this very challenge in this
      // document; false after a reload or on a direct load of the page (OI-154).
      const staySignedIn = getPendingStaySignedIn(challengeToken)
      const useRecoveryCode = method === "recovery"
      // `method` names the factor (S24); `useRecoveryCode` says the same thing to
      // a server that predates it, which reads the boolean alone.
      const { data, error } = await api.POST("/api/v1/auth/2fa/verify", {
        body: { challengeToken, code, useRecoveryCode, method, staySignedIn },
      })
      if (error || !data) {
        throw error ?? new Error("Two-factor verification failed")
      }

      const result = adoptLoginResponse(data)
      if (result.status === "twoFactorRequired") {
        throw new Error("Two-factor verification failed")
      }
      // The challenge is over: the sign-in page's word for it is spent, and the
      // reason that asked for the sign-in is answered; nothing when the
      // challenge did not start there.
      challengeEnded(challengeToken)
      // A recovery code is single-use: the security page says so once, with the
      // way to a new set (AM-S08-1).
      if (useRecoveryCode) markRecoveryCodeSignIn(data.user?.id)
      return result
    },
    [adoptLoginResponse]
  )

  const signInWithNewPassword = React.useCallback(
    async (
      ticket: string,
      newPassword: string,
      confirmNewPassword: string
    ): Promise<SignInOutcome> => {
      const { data, error } = await api.POST(
        "/api/v1/Auth/change-password/sign-in",
        { body: { ticket, newPassword, confirmNewPassword } }
      )
      if (error || !data) {
        throw error ?? new Error("Password change failed")
      }

      const result = adoptLoginResponse(data)
      if (result.status === "twoFactorRequired") {
        throw new Error("Password change failed")
      }
      return result
    },
    [adoptLoginResponse]
  )

  const completeEmailVerification = React.useCallback(
    async (email: string, otp: string): Promise<LoginResult> => {
      // The anonymous verify-email path confirms the address and signs the user
      // in, returning the same body as login. Feed it through the shared tail so
      // a 2FA challenge (defensive) or a full session is handled identically.
      const { data, error } = await api.POST("/api/v1/Auth/verify-email", {
        body: { email, otp },
      })
      if (error || !data) {
        throw error ?? new Error("Email verification failed")
      }

      return adoptLoginResponse(data)
    },
    [adoptLoginResponse]
  )

  const completeRegistration = React.useCallback(
    async (input: CompleteRegistrationInput): Promise<LoginResult> => {
      // The server answers with the same body a sign-in does, so the shared
      // tail adopts the new account's session exactly as it would any other.
      const { data, error } = await api.POST(
        "/api/v1/Auth/registration/complete",
        {
          body: {
            pendingId: input.pendingId,
            otp: input.otp,
            password: input.password ?? null,
            firstName: input.firstName ?? null,
            lastName: input.lastName ?? null,
            timeZone: input.timeZone ?? null,
            staySignedIn: input.staySignedIn,
          },
        }
      )
      if (error || !data) {
        throw error ?? new Error("Registration failed")
      }

      return adoptLoginResponse(data, input.staySignedIn)
    },
    [adoptLoginResponse]
  )

  // Both answer a sign-in body. With no session and no challenge in it, the body
  // names the next step instead, and nothing is adopted.
  const adoptEmailCodeResponse = React.useCallback(
    (
      data: Parameters<typeof adoptLoginResponse>[0] & {
        nextStep?: {
          step?: string | null
          passwordRequired?: boolean | null
          nameRequired?: boolean | null
        } | null
      },
      staySignedIn = false
    ): EmailCodeSignInResult => {
      if (!data.token && !data.twoFactorChallengeToken) {
        const nextStep = toEmailCodeNextStep(data.nextStep)
        if (nextStep) return { status: "nextStep", nextStep }
      }
      return adoptLoginResponse(data, staySignedIn)
    },
    [adoptLoginResponse]
  )

  const signInWithEmailCode = React.useCallback(
    async (input: EmailCodeSignInInput): Promise<EmailCodeSignInResult> => {
      const { data, error } = await api.POST("/api/v1/Auth/email-code/sign-in", {
        body: {
          pendingId: input.pendingId,
          otp: input.otp,
          requireFullProof: input.requireFullProof,
          staySignedIn: input.staySignedIn,
        },
      })
      if (error || !data) {
        throw error ?? new Error("Sign-in failed")
      }

      return adoptEmailCodeResponse(data, input.staySignedIn)
    },
    [adoptEmailCodeResponse]
  )

  const recoverWithEmailCode = React.useCallback(
    async (input: EmailCodeRecoveryInput): Promise<EmailCodeSignInResult> => {
      const { data, error } = await api.POST("/api/v1/Auth/email-code/recover", {
        body: {
          pendingId: input.pendingId,
          otp: input.otp,
          twoFactorCode: input.twoFactorCode ?? null,
          requireFullProof: input.requireFullProof,
        },
      })
      if (error || !data) {
        throw error ?? new Error("Account recovery failed")
      }

      return adoptEmailCodeResponse(data)
    },
    [adoptEmailCodeResponse]
  )

  // A passkey sign-in and the recovery with a passkey answer a sign-in body, and
  // ride the same shared tail as every other sign-in, so a page that adopts the
  // new session (the two-factor page among them) leaves through the completion
  // rule like the rest. The browser identifier rides as the client's header, as
  // for the password; a 429 keeps the wait it asked for (Retry-After).
  const loginWithPasskey = React.useCallback(
    async (credential: AuthenticationResponseJSON, staySignedIn = false): Promise<LoginResult> => {
      const { data, error, response } = await api.POST("/api/v1/auth/passkeys/assertion/verify", {
        body: { credential, deviceId: null, staySignedIn },
      })
      if (error || !data) {
        throw withRetryAfter(error ?? new Error("Passkey sign-in failed"), response)
      }

      return adoptLoginResponse(data, staySignedIn)
    },
    [adoptLoginResponse]
  )

  const recoverWithPasskey = React.useCallback(
    async (credential: AuthenticationResponseJSON): Promise<LoginResult> => {
      const { data, error, response } = await api.POST("/api/v1/auth/passkeys/assertion/recover", {
        body: { credential, deviceId: null },
      })
      if (error || !data) {
        throw withRetryAfter(error ?? new Error("Account recovery failed"), response)
      }

      return adoptLoginResponse(data)
    },
    [adoptLoginResponse]
  )

  const logout = React.useCallback(async (options?: LogoutOptions) => {
    // Written first: clearing local state below does not end a cookie session on
    // the server, so a sign-out that never reaches it is asked for again
    // (completePendingLogout), for this session only.
    const claims = decodeJwt(getAccessToken() ?? "")
    const sessionId = typeof claims?.sid === "string" ? claims.sid : null
    markLogoutPending(sessionId)
    const bodyToken = legacyRefreshToken() !== null
    const accessToken =
      !bodyToken && hasFreshAccessToken() ? getAccessToken() : null
    let confirmed = false
    // A body token has no cookie to sign out with, and may need a refresh first:
    // its request goes before this browser is cleared.
    if (bodyToken) {
      try {
        const { response } = await api.POST("/api/v1/Auth/logout", {
          body: { logoutAllDevices: false },
          fetch: fetchWithinLimit,
        })
        confirmed = response.ok
      } catch {
        /* no answer: as any answer that is not a yes */
      }
    }
    // This browser first, in the same step as the click, and the server after it:
    // whatever becomes of the request, the page and the next load are signed out.
    clearTokens()
    toTellRef.current = options?.onConfirmed
      ? { confirmed: options.onConfirmed, over: signOutSignal() }
      : null
    const asked = confirmed
      ? Promise.resolve<CookieSignOutOutcome>("ended")
      : endCookieSession(sessionId, accessToken)
    const answered = followSignOut(
      asked.then((outcome) => {
        // The marker stays until the server has settled it.
        if (outcome !== "unknown") clearLogoutPending()
        return outcome
      })
    )
    // The sign-in marker (OI-275) belongs to the session that just ended.
    clearSignInMarker()
    setUser(null)
    setStatus("unauthenticated")
    setActiveTimeZone(null)
    // Stops further persistence; the stored layouts stay put so signing back
    // in restores them. Only the *next* account is prevented from inheriting.
    setDataTableScope(null)
    languageAdoptedRef.current = false
    // Awaited here, unlike the other three call sites: this is the one path
    // with somewhere to await from, and a page's refetch may well be on its way
    // that would otherwise land after the removal.
    await resetUserScopedCache(queryClient)
    if (options?.untilAnswered) await answered
  }, [followSignOut, queryClient])

  const hasPermission = React.useCallback(
    (permission: string | undefined) => {
      if (!permission) return true
      return permissionMatches(permissions, permission)
    },
    [permissions]
  )

  const hasAnyPermission = React.useCallback(
    (required: string[]) => {
      if (required.length === 0) return true
      return required.some((p) => hasPermission(p))
    },
    [hasPermission]
  )

  const value = React.useMemo<AuthContextValue>(
    () => ({
      status,
      accountFailure,
      user,
      roles,
      permissions,
      mfaRequirement,
      hasPermission,
      hasAnyPermission,
      login,
      loginExternal,
      recoverAccount,
      recoverAccountExternal,
      completeTwoFactor,
      signInWithNewPassword,
      completeEmailVerification,
      completeRegistration,
      signInWithEmailCode,
      recoverWithEmailCode,
      loginWithPasskey,
      recoverWithPasskey,
      logout,
      signOutUnfinished,
      refreshUser: loadCurrentUser,
      rereadUser,
    }),
    [
      status,
      accountFailure,
      user,
      roles,
      permissions,
      mfaRequirement,
      hasPermission,
      hasAnyPermission,
      login,
      loginExternal,
      recoverAccount,
      recoverAccountExternal,
      completeTwoFactor,
      signInWithNewPassword,
      completeEmailVerification,
      completeRegistration,
      signInWithEmailCode,
      recoverWithEmailCode,
      loginWithPasskey,
      recoverWithPasskey,
      logout,
      signOutUnfinished,
      loadCurrentUser,
      rereadUser,
    ]
  )

  return <AuthContext.Provider value={value}>{children}</AuthContext.Provider>
}

export function useAuth(): AuthContextValue {
  const context = React.useContext(AuthContext)
  if (!context) {
    throw new Error("useAuth must be used within an AuthProvider")
  }
  return context
}

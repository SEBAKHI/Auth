import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { act, render } from "@testing-library/react"
import * as React from "react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"

const { post, get, publishAccountChanged } = vi.hoisted(() => ({
  post: vi.fn(),
  get: vi.fn(),
  publishAccountChanged: vi.fn(),
}))

vi.mock("@authsystem/api/client", () => ({
  SESSION_EXPIRED_EVENT: "auth:session-expired",
  completePendingLogout: async () => undefined,
  api: {
    POST: (...args: unknown[]) => post(...args),
    GET: (...args: unknown[]) => get(...args),
  },
}))
vi.mock("@authsystem/api/tab-sync", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@authsystem/api/tab-sync")>()),
  publishAccountChanged,
}))

import {
  clearTokens,
  getAccessToken,
  getRefreshToken,
  setTokens,
} from "@authsystem/api/token-store"

import { AuthProvider, useAuth } from "./auth-context"
import type { AuthenticationResponseJSON } from "./passkey/webauthn"
import {
  clearPendingTwoFactorChallenge,
  getPendingReturnTo,
  getPendingTwoFactorChallenge,
  setPendingReturnTo,
  setPendingTwoFactorChallenge,
} from "./pending-challenge"

/**
 * OI-318: a sign-in whose account owes a new password answers with a ticket and
 * no session. The provider passes the ticket on and leaves this browser as it
 * was, whoever is signed in here already; the new password then ends that
 * sign-in as any other. Deliberate break, verified red: `adoptLoginResponse`
 * throwing for an answer without a token.
 */

const USER = {
  id: "11111111-1111-1111-1111-111111111111",
  email: "jane@one.example",
  firstName: "Jane",
  lastName: "Doe",
  preferredLanguage: "en",
  timeZone: "UTC",
  roles: [],
  permissions: [],
}
const SOMEBODY_ELSE = "22222222-2222-2222-2222-222222222222"
const CREDENTIAL = {
  id: "cred-1",
  rawId: "cred-1",
  type: "public-key",
} as unknown as AuthenticationResponseJSON

function token(sub: string) {
  const enc = (v: object) =>
    Buffer.from(JSON.stringify(v)).toString("base64url")
  return `${enc({ alg: "none" })}.${enc({ sub, exp: Math.floor(Date.now() / 1000) + 3600 })}.sig`
}

/** What the server answers for an account that owes a new password. */
const HELD = {
  data: {
    token: null,
    user: null,
    requiresPasswordChange: true,
    passwordChangeTicket: "ticket-1",
  },
}

type Auth = ReturnType<typeof useAuth>

function Capture({ onAuth }: { onAuth: (auth: Auth) => void }) {
  const auth = useAuth()
  React.useEffect(() => onAuth(auth), [auth, onAuth])
  return null
}

/** The provider once its start-up has read the empty storage, signed out. */
async function renderProvider() {
  const seen: { auth: Auth | null } = { auth: null }
  const queries = new QueryClient()
  render(
    <QueryClientProvider client={queries}>
      <AuthProvider>
        <Capture
          onAuth={(auth) => {
            seen.auth = auth
          }}
        />
      </AuthProvider>
    </QueryClientProvider>
  )
  // The start-up runs in a timer: a session stored before it would be resumed.
  await act(() => new Promise((done) => setTimeout(done, 10)))
  return { queries, current: () => seen.auth! }
}

function stored(): string {
  return JSON.stringify([
    { ...window.localStorage },
    { ...window.sessionStorage },
  ])
}

describe("a sign-in whose account owes a new password (OI-318)", () => {
  beforeEach(() => {
    post.mockReset()
    get.mockReset()
    publishAccountChanged.mockReset()
    get.mockResolvedValue({ data: USER })
    window.localStorage.clear()
    window.sessionStorage.clear()
    clearTokens()
    clearPendingTwoFactorChallenge()
  })

  afterEach(() => {
    vi.restoreAllMocks()
  })

  const WAYS: [string, (auth: Auth) => Promise<unknown>][] = [
    ["the password", (auth) => auth.login("jane@one.example", "pw", true)],
    ["a provider", (auth) => auth.loginExternal("google", "id-token")],
    ["a passkey", (auth) => auth.loginWithPasskey(CREDENTIAL)],
    [
      "an emailed code",
      (auth) =>
        auth.signInWithEmailCode({
          pendingId: "p",
          otp: "123456",
          requireFullProof: false,
          staySignedIn: false,
        }),
    ],
    [
      "the code to a new address",
      (auth) => auth.completeEmailVerification("jane@one.example", "123456"),
    ],
    [
      "the second step",
      (auth) => auth.completeTwoFactor("challenge-1", "123456", "totp"),
    ],
  ]

  it.each(WAYS)(
    "%s passes the ticket on and stores nothing",
    async (_way, signIn) => {
      post.mockResolvedValue(HELD)
      const { queries, current } = await renderProvider()
      // Somebody is signed in on this browser: theirs is not the held sign-in's
      // to replace.
      const theirs = token(SOMEBODY_ELSE)
      setTokens(theirs, "R0")
      queries.setQueryData(["rows"], ["theirs"])
      const before = stored()

      const result = await act(() => signIn(current()))

      expect(result).toEqual({
        status: "passwordChangeRequired",
        ticket: "ticket-1",
      })
      expect(getAccessToken()).toBe(theirs)
      expect(getRefreshToken()).toBe("R0")
      expect(stored()).toBe(before)
      expect(queries.getQueryData(["rows"])).toEqual(["theirs"])
      expect(publishAccountChanged).not.toHaveBeenCalled()
      expect(current().status).toBe("unauthenticated")
      expect(current().user).toBeNull()
    }
  )

  it("settles the second step it came from, and the request that step kept", async () => {
    post.mockResolvedValue(HELD)
    const { current } = await renderProvider()
    setPendingTwoFactorChallenge("challenge-1", true, ["totp"], null)
    setPendingReturnTo(
      "https://api.example.com/api/v1/auth/authorize?client_id=app"
    )

    await act(() =>
      current()
        .completeTwoFactor("challenge-1", "123456", "totp")
        .then(() => undefined)
    )

    expect(getPendingTwoFactorChallenge()).toBeNull()
    expect(getPendingReturnTo()).toBeNull()
  })

  it("an answer with a token is a session, whatever it says of the password", async () => {
    // An API older than the page: it signs the person in and says that a change
    // is due. The new page has no ticket to show, and the person is not stopped.
    const accessToken = token(USER.id)
    post.mockResolvedValue({
      data: {
        token: { accessToken, refreshToken: "R1" },
        user: USER,
        requiresPasswordChange: true,
      },
    })
    const { current } = await renderProvider()

    const result = await act(() => current().login("jane@one.example", "pw"))

    expect(result).toEqual({ status: "authenticated" })
    expect(getAccessToken()).toBe(accessToken)
    expect(current().status).toBe("authenticated")
  })

  it("an answer with neither a token nor a ticket is still a failure", async () => {
    post.mockResolvedValue({ data: { requiresPasswordChange: true } })
    const { current } = await renderProvider()

    await act(() =>
      expect(current().login("jane@one.example", "pw")).rejects.toThrow(
        "Login failed"
      )
    )
  })

  it("the new password goes with the ticket, and its answer is the session", async () => {
    const accessToken = token(USER.id)
    post.mockResolvedValue({
      data: { token: { accessToken, refreshToken: "R1" }, user: USER },
    })
    const { queries, current } = await renderProvider()
    setTokens(token(SOMEBODY_ELSE), "R0")
    queries.setQueryData(["rows"], ["theirs"])

    const result = await act(() =>
      current().signInWithNewPassword("ticket-1", "NewPass1!", "NewPass1!")
    )

    expect(post.mock.calls).toEqual([
      [
        "/api/v1/Auth/change-password/sign-in",
        {
          body: {
            ticket: "ticket-1",
            newPassword: "NewPass1!",
            confirmNewPassword: "NewPass1!",
          },
        },
      ],
    ])
    expect(result).toEqual({ status: "authenticated" })
    expect(getAccessToken()).toBe(accessToken)
    expect(current().user?.email).toBe("jane@one.example")
    // Only now is the session that stood here replaced, as by any sign-in.
    expect(queries.getQueryData(["rows"])).toBeUndefined()
    expect(publishAccountChanged).toHaveBeenCalledTimes(1)
  })

  it("the server's refusal reaches the page, and nothing is stored", async () => {
    const refusal = { status: 400, code: "Auth.SessionExpired" }
    post.mockResolvedValue({ error: refusal })
    const { current } = await renderProvider()

    await act(() =>
      expect(
        current().signInWithNewPassword("ticket-1", "NewPass1!", "NewPass1!")
      ).rejects.toBe(refusal)
    )

    expect(getAccessToken()).toBeNull()
  })
})

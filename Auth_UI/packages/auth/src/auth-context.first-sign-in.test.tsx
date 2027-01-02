import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { act, render } from "@testing-library/react"
import * as React from "react"
import { beforeEach, describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"

const { post, get } = vi.hoisted(() => ({ post: vi.fn(), get: vi.fn() }))

vi.mock("@authsystem/api/client", () => ({
  SESSION_EXPIRED_EVENT: "auth:session-expired",
  completePendingLogout: async () => undefined,
  api: {
    POST: (...args: unknown[]) => post(...args),
    GET: (...args: unknown[]) => get(...args),
  },
}))

import { clearTokens } from "@authsystem/api/token-store"

import { AuthProvider, useAuth } from "./auth-context"
import { clearPendingTwoFactorChallenge } from "./pending-challenge"
import type { AuthenticationResponseJSON } from "./passkey/webauthn"

/**
 * OI-357: the server alone says that a sign-in is the account's first, and every way to end a
 * sign-in hands that word on with its outcome. Nothing else is taken as it: an older server, which
 * says nothing, means what it meant before.
 *
 * Deliberate breaks, each verified red: the word not read from the answer; a missing word read as
 * the first.
 */

const USER = {
  id: "11111111-1111-1111-1111-111111111111",
  email: "jane@one.example",
  preferredLanguage: "en",
  timeZone: "UTC",
  roles: [],
  permissions: [],
}
const CREDENTIAL = { id: "cred-1", rawId: "cred-1", type: "public-key" } as unknown as AuthenticationResponseJSON

function signedIn(word: object) {
  const enc = (v: object) => Buffer.from(JSON.stringify(v)).toString("base64url")
  const accessToken = `${enc({ alg: "none" })}.${enc({ exp: Math.floor(Date.now() / 1000) + 3600 })}.sig`
  return {
    data: { token: { accessToken, refreshToken: "R1" }, user: USER, requiresPasswordChange: false, ...word },
    response: new Response(null, { status: 200 }),
  }
}

type Auth = ReturnType<typeof useAuth>

function provider(): Auth {
  let captured: Auth | null = null
  function Capture() {
    const auth = useAuth()
    React.useEffect(() => {
      captured = auth
    }, [auth])
    return null
  }
  render(
    <QueryClientProvider client={new QueryClient()}>
      <AuthProvider>
        <Capture />
      </AuthProvider>
    </QueryClientProvider>
  )
  return captured as unknown as Auth
}

const CODE = { pendingId: "handle-1", otp: "123456", requireFullProof: false, staySignedIn: false }

const DOORS: [string, (auth: Auth) => Promise<unknown>][] = [
  ["the password", (a) => a.login(USER.email, "pw")],
  ["the emailed code", (a) => a.signInWithEmailCode(CODE)],
  ["sign-up by code", (a) => a.completeRegistration({ pendingId: "handle-1", otp: "123456", staySignedIn: false })],
  ["Google or Apple", (a) => a.loginExternal("google", "id-token")],
  ["the second step", (a) => a.completeTwoFactor("challenge-1", "123456", "totp")],
  ["an owed password", (a) => a.signInWithNewPassword("ticket-1", "NewPass1!", "NewPass1!")],
  ["the address confirmed", (a) => a.completeEmailVerification(USER.email, "123456")],
  ["a passkey", (a) => a.loginWithPasskey(CREDENTIAL)],
  ["the account recovered", (a) => a.recoverAccount(USER.email, "pw")],
]

describe("the account's first sign-in, from the server's answer to the outcome (OI-357)", () => {
  beforeEach(() => {
    post.mockReset()
    get.mockReset().mockResolvedValue({ data: USER })
    clearTokens()
    clearPendingTwoFactorChallenge()
    window.localStorage.clear()
    window.sessionStorage.clear()
  })

  it.each(DOORS)("%s carries the server's word", async (_, signIn) => {
    post.mockResolvedValue(signedIn({ firstSignIn: true }))
    const auth = provider()

    await act(async () => {
      expect(await signIn(auth)).toEqual({ status: "authenticated", firstSignIn: true })
    })
  })

  it.each([
    ["an older server, which has no word for it", {}],
    ["null", { firstSignIn: null }],
    ["false", { firstSignIn: false }],
  ])("%s is never the first, and nothing is kept of it", async (_, word) => {
    post.mockResolvedValue(signedIn(word))
    const auth = provider()

    await act(async () => {
      expect(await auth.login(USER.email, "pw")).toEqual({ status: "authenticated" })
    })
  })
})

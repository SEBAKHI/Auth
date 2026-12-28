import type * as React from "react"
import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import {
  act,
  fireEvent,
  render,
  screen,
  waitFor,
  within,
} from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import type { MfaRequirement } from "@authsystem/api/mfa-requirement"

/**
 * The page between a platform administrator and the console (S08): it starts by
 * refreshing (another tab may have stepped up), shows the one step the server
 * names, and ends every step the same way — a refreshed token, the account read
 * again, and the completion every sign-in uses.
 */
const mocks = vi.hoisted(() => ({
  post: vi.fn(),
  get: vi.fn(),
  refreshSessionNow: vi.fn(),
  markRecoveryCodeSignIn: vi.fn(),
  complete: vi.fn(),
  calls: [] as string[],
  loadWebAuthn: vi.fn(),
  startAuthentication: vi.fn(),
  auth: {
    // S20: the passkey step's sign-in, adopted like any other.
    loginWithPasskey: vi.fn(),
    user: { id: "u-1", email: "admin@example.com" },
    mfaRequirement: "step_up" as MfaRequirement,
    // S08 PR B: the page reads the account without ever ending the session.
    rereadUser: vi.fn(),
    logout: vi.fn(),
  },
}))

vi.mock("@authsystem/api/env", () => ({ API_BASE_URL: "https://api.example.com" }))

vi.mock("@authsystem/api/client", () => ({
  api: { POST: mocks.post, GET: mocks.get },
  refreshSessionNow: mocks.refreshSessionNow,
}))

vi.mock("react-i18next", () => ({
  useTranslation: () => ({ t: (key: string) => key }),
  initReactI18next: { type: "3rdParty", init: () => {} },
}))

vi.mock("sonner", () => ({ toast: { error: vi.fn(), success: vi.fn() } }))

// The real layout carries the language and theme toggles, which need their
// providers; the page's own content is what is under test.
vi.mock("@authsystem/ui/auth-layout", () => ({
  AuthLayout: ({
    title,
    subtitle,
    children,
    footer,
  }: {
    title: string
    subtitle?: string
    children: React.ReactNode
    footer?: React.ReactNode
  }) => (
    <div>
      <h1>{title}</h1>
      {subtitle ? <p>{subtitle}</p> : null}
      {children}
      {footer}
    </div>
  ),
}))

vi.mock("../auth-context", () => ({ useAuth: () => mocks.auth }))

vi.mock("../recovery-code-notice", () => ({
  markRecoveryCodeSignIn: mocks.markRecoveryCodeSignIn,
}))

vi.mock("../login-completion", () => ({
  useLoginCompletion: () => ({ complete: mocks.complete }),
}))

// The application's header is flow-branding.test.tsx's; the mode is what is under test.
vi.mock("../flow-branding", () => ({
  useFlowBranding: () => ({ appBranding: null, layout: {} }),
}))

// S20: the passkey step's helper, in hand without the package (T-C1's loader).
vi.mock("../passkey/webauthn", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../passkey/webauthn")>()),
  loadWebAuthn: mocks.loadWebAuthn,
}))

import { FULL_PROOF_KEY, requestPasskeySignIn } from "../sign-in-method"
import { TwoFactorRequiredPage } from "./two-factor-required"

/** Where the page sent the browser, for the application mode's sign-in demand. */
function SignIn() {
  const location = useLocation()
  return <p data-testid="sign-in">{location.pathname + location.search}</p>
}

function renderPage(state?: unknown) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const page = render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[{ pathname: "/two-factor/required", state }]}>
        <Routes>
          <Route path="/two-factor/required" element={<TwoFactorRequiredPage />} />
          <Route path="/login" element={<SignIn />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  )
  return { ...page, client }
}

beforeEach(() => {
  mocks.calls.length = 0
  mocks.post.mockReset()
  mocks.get.mockReset()
  mocks.markRecoveryCodeSignIn.mockReset()
  mocks.complete.mockReset()
  mocks.auth.logout.mockReset()
  mocks.auth.loginWithPasskey.mockReset()
  mocks.loadWebAuthn.mockReset()
  mocks.startAuthentication.mockReset()
  mocks.auth.mfaRequirement = "step_up"
  mocks.refreshSessionNow.mockReset().mockImplementation(async () => {
    mocks.calls.push("refresh")
    return true
  })
  mocks.auth.rereadUser.mockReset().mockImplementation(async () => {
    mocks.calls.push("me")
    return true
  })
})

describe("TwoFactorRequiredPage", () => {
  it("starts with a refresh, then the account, before showing a step", async () => {
    renderPage()

    expect(await screen.findByLabelText("auth.twoFactorCode")).toBeInTheDocument()
    expect(mocks.calls).toEqual(["refresh", "me"])
    expect(mocks.complete).not.toHaveBeenCalled()
  })

  it("completes straight away when another tab already stepped up", async () => {
    mocks.auth.mfaRequirement = "none"
    renderPage()

    await waitFor(() => expect(mocks.complete).toHaveBeenCalledWith({}))
    expect(mocks.calls).toEqual(["refresh", "me"])
  })

  it("steps up with the code, then refreshes and reads the account again", async () => {
    mocks.post.mockResolvedValue({ data: undefined, error: undefined })
    const user = userEvent.setup()
    renderPage()

    await user.type(await screen.findByLabelText("auth.twoFactorCode"), "123456")
    await user.click(screen.getByRole("button", { name: "auth.verify" }))

    await waitFor(() => expect(mocks.calls).toEqual(["refresh", "me", "refresh", "me"]))
    expect(mocks.post).toHaveBeenCalledWith("/api/v1/auth/2fa/step-up", {
      body: { code: "123456", useRecoveryCode: false },
    })
    expect(mocks.markRecoveryCodeSignIn).not.toHaveBeenCalled()
  })

  it("steps up with a recovery code", async () => {
    mocks.post.mockResolvedValue({ data: undefined, error: undefined })
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole("button", { name: "auth.useRecoveryCode" }))
    await user.type(screen.getByLabelText("auth.recoveryCode"), "ABCD-EFGH")
    await user.click(screen.getByRole("button", { name: "auth.verify" }))

    await waitFor(() =>
      expect(mocks.post).toHaveBeenCalledWith("/api/v1/auth/2fa/step-up", {
        body: { code: "ABCD-EFGH", useRecoveryCode: true },
      })
    )
    // The code is spent like one at sign-in: the security page says so once.
    await waitFor(() => expect(mocks.markRecoveryCodeSignIn).toHaveBeenCalledWith("u-1"))
  })

  it("leaves no recovery-code notice when the step-up is refused", async () => {
    mocks.post.mockResolvedValue({
      error: { status: 400, code: "TwoFactor.InvalidRecoveryCode", detail: "x" },
    })
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole("button", { name: "auth.useRecoveryCode" }))
    await user.type(screen.getByLabelText("auth.recoveryCode"), "WRONG-CODE")
    await user.click(screen.getByRole("button", { name: "auth.verify" }))

    await waitFor(() => expect(mocks.post).toHaveBeenCalled())
    expect(mocks.markRecoveryCodeSignIn).not.toHaveBeenCalled()
  })

  it("asks for a proof where the person stands when the session cannot be upgraded", async () => {
    mocks.get.mockResolvedValue({ data: { passkey: false, password: true, emailCode: false, secondStep: "None", canProveInPlace: true } })
    mocks.post.mockResolvedValue({
      error: { status: 403, code: "Auth.ReauthenticationRequired", detail: "x" },
    })
    const user = userEvent.setup()
    renderPage()

    await user.type(await screen.findByLabelText("auth.twoFactorCode"), "123456")
    await user.click(screen.getByRole("button", { name: "auth.verify" }))

    expect(await screen.findByRole("dialog", { name: "auth.reauthenticate.title" })).toBeInTheDocument()
    expect(screen.getByText("auth.mfaRequiredReauthenticateBody")).toBeInTheDocument()
    expect(mocks.calls).toEqual(["refresh", "me"])
    expect(mocks.auth.logout).not.toHaveBeenCalled()
  })

  it("offers enrolment when the account has no factor", async () => {
    mocks.auth.mfaRequirement = "enroll"
    renderPage()

    expect(await screen.findByText("auth.mfaRequiredEnroll")).toBeInTheDocument()
    expect(screen.getByRole("button", { name: "profile.enableTwoFactor" })).toBeInTheDocument()
  })

  it("offers an email-only administrator the app in place of the emailed code, with the proof (OI-220 (6))", async () => {
    // S24: the emailed code satisfies no policy, so the administrator binds the app
    // over it; the enrollment starts in the replacement step, not after a refusal.
    mocks.auth.mfaRequirement = "enroll"
    mocks.get.mockResolvedValue({ data: { id: "u-1", emailCodeEnabled: true }, error: undefined })
    mocks.post.mockImplementation(async (path: string) =>
      path === "/api/v1/auth/2fa/setup"
        ? { data: { secret: "S", qrCodeUri: "otpauth://totp/x?secret=S", manualEntryKey: "S" }, error: undefined }
        : { data: undefined, error: undefined }
    )
    const user = userEvent.setup()
    renderPage()

    expect(await screen.findByText("auth.mfaRequiredEmailCodeDoesNotCount")).toBeInTheDocument()
    await user.click(screen.getByRole("button", { name: "profile.enableTwoFactor" }))

    expect(await screen.findByLabelText("profile.replaceEmailCodeProof")).toBeInTheDocument()
    expect(screen.getByText("profile.replaceEmailCodeTitle")).toBeInTheDocument()
  })

  it("asks for a proof when the session's first factor is unknown, and reads the account again after it", async () => {
    mocks.auth.mfaRequirement = "reauthenticate"
    mocks.get.mockResolvedValue({ data: { passkey: false, password: true, emailCode: false, secondStep: "None", canProveInPlace: true } })
    mocks.post.mockResolvedValue({ data: undefined, error: undefined })
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole("button", { name: "auth.reauthenticate.confirm" }))

    const proof = await screen.findByRole("dialog", { name: "auth.reauthenticate.title" })
    await user.type(await within(proof).findByLabelText("auth.password"), "my password")
    await user.click(within(proof).getByRole("button", { name: "auth.reauthenticate.confirm" }))

    // The window refreshes the token before it hands back (REVIEW-FIXES 152 F23), then the page
    // rereads the account; the page's own refresh after the window's sends no request in the
    // real client, which does not force a token a forced refresh just produced.
    await waitFor(() => expect(mocks.calls).toEqual(["refresh", "me", "refresh", "refresh", "me"]))
    expect(mocks.auth.logout).not.toHaveBeenCalled()
  })

  // S08 PR B (review follow-up): a failed read shows an error with "try again",
  // never a spinner that waits for nothing, and never signs the user out.
  it("shows an error with retry when the account cannot be read", async () => {
    mocks.auth.rereadUser.mockReset().mockImplementation(async () => {
      mocks.calls.push("me")
      return false
    })
    const user = userEvent.setup()
    renderPage()

    expect(await screen.findByText("auth.mfaRequiredCheckFailedTitle")).toBeInTheDocument()
    expect(screen.queryByLabelText("auth.twoFactorCode")).not.toBeInTheDocument()
    expect(mocks.complete).not.toHaveBeenCalled()
    expect(mocks.auth.logout).not.toHaveBeenCalled()

    // The next read succeeds: the step the server names.
    mocks.auth.rereadUser.mockImplementation(async () => {
      mocks.calls.push("me")
      return true
    })
    await user.click(screen.getByRole("button", { name: "common.retry" }))

    expect(await screen.findByLabelText("auth.twoFactorCode")).toBeInTheDocument()
    expect(mocks.calls).toEqual(["refresh", "me", "refresh", "me"])
  })

  it("shows the same error when the refresh itself fails", async () => {
    mocks.refreshSessionNow.mockReset().mockRejectedValue(new TypeError("Failed to fetch"))
    mocks.auth.mfaRequirement = "none"
    renderPage()

    expect(await screen.findByText("auth.mfaRequiredCheckFailedTitle")).toBeInTheDocument()
    expect(mocks.complete).not.toHaveBeenCalled()
  })

  it("always offers a way out", async () => {
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole("button", { name: "common.signOut" }))

    expect(mocks.auth.logout).toHaveBeenCalled()
  })
})

// ── S23: the application mode ────────────────────────────────────────────────

describe("TwoFactorRequiredPage in application mode (S23)", () => {
  const HANDLE = "0123456789abcdef".repeat(4)
  const RESUME = `https://api.example.com/api/v1/auth/authorize/resume?client_id=app&auth_request=${HANDLE}`
  const APPLICATION = { mode: "application", returnTo: RESUME, from: "/" }

  beforeEach(() => {
    window.sessionStorage.clear()
    mocks.get.mockResolvedValue({ data: { id: "u-1", qualifyingMfa: false }, error: undefined })
  })

  it("never completes by itself, though the platform requires nothing", async () => {
    mocks.auth.mfaRequirement = "none"
    renderPage(APPLICATION)

    expect(await screen.findByText("auth.mfaRequiredEnroll")).toBeInTheDocument()
    expect(screen.getByRole("button", { name: "profile.enableTwoFactor" })).toBeInTheDocument()
    expect(screen.getByText("auth.mfaAppRequiredSubtitle")).toBeInTheDocument()
    expect(mocks.complete).not.toHaveBeenCalled()
    // The platform's check is not this mode's: nothing refreshed, nothing re-read.
    expect(mocks.calls).toEqual([])
  })

  it("keeps the set-up step when a later look at the account fails", async () => {
    const { client } = renderPage(APPLICATION)
    expect(
      await screen.findByText("auth.mfaRequiredEnroll")
    ).toBeInTheDocument()

    mocks.get.mockResolvedValue({
      data: undefined,
      error: { status: 503, code: "Http.Unavailable" },
    })
    await act(async () => {
      await client.refetchQueries({ queryKey: ["me"] })
      // The page hears of it a tick later.
      await new Promise((done) => setTimeout(done, 10))
    })

    expect(client.getQueryState(["me"])?.status).toBe("error")
    expect(screen.getByText("auth.mfaRequiredEnroll")).toBeInTheDocument()
    expect(screen.queryByText("auth.mfaRequiredCheckFailedTitle")).toBeNull()
  })

  it("offers Continue to an account that already has an authenticator", async () => {
    mocks.get.mockResolvedValue({
      data: { id: "u-1", qualifyingMfa: true, totpEnabled: true },
      error: undefined,
    })
    const user = userEvent.setup()
    renderPage(APPLICATION)

    expect(await screen.findByText("auth.mfaAppAlreadyEnrolled")).toBeInTheDocument()
    expect(screen.queryByRole("button", { name: "profile.enableTwoFactor" })).toBeNull()
    // Twice, fast: the request resumes once.
    await user.dblClick(screen.getByRole("button", { name: "auth.mfaAppContinue" }))

    expect(mocks.complete).toHaveBeenCalledTimes(1)
    expect(mocks.complete).toHaveBeenCalledWith({}, { endsSignIn: false })
  })

  it("resumes the application once the authenticator is on", async () => {
    mocks.post.mockImplementation(async (path: string) =>
      path === "/api/v1/auth/2fa/setup"
        ? { data: { secret: "S", qrCodeUri: "otpauth://totp/x?secret=S", manualEntryKey: "S" }, error: undefined }
        : { data: { recoveryCodes: [] }, error: undefined }
    )
    const user = userEvent.setup()
    renderPage(APPLICATION)

    await user.click(await screen.findByRole("button", { name: "profile.enableTwoFactor" }))
    await user.type(await screen.findByLabelText("auth.twoFactorCode"), "123456")
    await user.click(screen.getByRole("button", { name: "auth.verify" }))

    await waitFor(() => expect(mocks.complete).toHaveBeenCalledTimes(1))
    expect(mocks.complete).toHaveBeenCalledWith({}, { endsSignIn: false })
    expect(mocks.post).toHaveBeenCalledWith("/api/v1/auth/2fa/enable", expect.anything())
  })

  it("lets the person cancel back to the application", async () => {
    const user = userEvent.setup()
    renderPage(APPLICATION)

    await screen.findByText("auth.mfaRequiredEnroll")
    await user.click(screen.getByRole("button", { name: "common.cancel" }))

    expect(mocks.complete).toHaveBeenCalledTimes(1)
    expect(mocks.complete).toHaveBeenCalledWith({}, { endsSignIn: false })
    expect(screen.queryByRole("button", { name: "common.signOut" })).toBeNull()
  })

  it("answers a demand for a proof in place, and its way out is the sign-in page, never a sign-out", async () => {
    mocks.post.mockResolvedValue({
      error: { status: 403, code: "Auth.ReauthenticationRequired", detail: "x" },
    })
    mocks.get.mockImplementation(async (path: string) =>
      path === "/api/v1/auth/reauthentication"
        ? { data: { passkey: false, password: true, emailCode: false, secondStep: "None", canProveInPlace: true } }
        : { data: { id: "u-1", email: "admin@example.com", qualifyingMfa: false } }
    )
    const user = userEvent.setup()
    renderPage(APPLICATION)

    await user.click(await screen.findByRole("button", { name: "profile.enableTwoFactor" }))

    const proof = await screen.findByRole("dialog", { name: "auth.reauthenticate.title" })
    await user.click(await within(proof).findByRole("button", { name: "auth.reauthenticate.signOutLink" }))
    await user.click(within(proof).getByRole("button", { name: "auth.reauthenticateAction" }))

    expect(await screen.findByTestId("sign-in")).toHaveTextContent(
      `/login?client_id=app&auth_request=${HANDLE}&reason=mfa_enroll`
    )
    expect(mocks.auth.logout).not.toHaveBeenCalled()
    // A sign-in by code from there proves the password too (OI-215).
    expect(window.sessionStorage.getItem("auth.signIn.fullProof")).toBe("1")
  })

  it("is the platform page when the request in state is not a legal one", async () => {
    renderPage({ mode: "application", returnTo: "https://evil.example.com/api/v1/auth/authorize" })

    expect(await screen.findByLabelText("auth.twoFactorCode")).toBeInTheDocument()
    expect(mocks.calls).toEqual(["refresh", "me"])
  })
})

describe("TwoFactorRequiredPage: the passkey step (S20 PR C)", () => {
  const CREDENTIAL = { id: "cred-1", rawId: "cred-1", type: "public-key" }

  function passkeysRun() {
    vi.stubGlobal("PublicKeyCredential", function PublicKeyCredential() {})
    mocks.loadWebAuthn.mockResolvedValue({
      startAuthentication: mocks.startAuthentication,
      browserSupportsWebAuthnAutofill: async () => false,
      WebAuthnAbortService: { cancelCeremony: vi.fn() },
    })
    mocks.startAuthentication.mockResolvedValue(CREDENTIAL)
    mocks.post.mockImplementation(async (path: string) =>
      path === "/api/v1/auth/passkeys/assertion/options"
        ? {
            data: {
              options: { challenge: "c1", rpId: "localhost", allowCredentials: [] },
              expiresAt: new Date(Date.now() + 5 * 60_000).toISOString(),
            },
            error: undefined,
            response: { status: 200, headers: new Headers() },
          }
        : { data: undefined, error: { status: 404 }, response: { status: 404, headers: new Headers() } }
    )
  }

  afterEach(() => {
    vi.unstubAllGlobals()
  })

  it("signs in with the passkey, adopts that session and leaves through the completion, once", async () => {
    passkeysRun()
    mocks.auth.mfaRequirement = "passkey"
    const signedIn = { status: "passwordChangeRequired", ticket: "ticket-1" }
    mocks.auth.loginWithPasskey.mockResolvedValue(signedIn)
    requestPasskeySignIn()
    renderPage()

    expect(await screen.findByText("auth.mfaRequiredPasskey")).toBeInTheDocument()
    const passkey = within(await screen.findByTestId("passkey-sign-in")).getByRole("button", {
      name: "auth.passkey.signInWithYourPasskey",
    })
    fireEvent.click(passkey)
    expect(mocks.startAuthentication).toHaveBeenCalledTimes(1)

    await waitFor(() => expect(mocks.complete).toHaveBeenCalledTimes(1))
    expect(mocks.auth.loginWithPasskey).toHaveBeenCalledWith(CREDENTIAL, false)
    // The sign-in's own result, its password change included; never a refresh,
    // which would only renew the session that lacks the factor (TS10).
    expect(mocks.complete).toHaveBeenCalledWith(signedIn)
    expect(mocks.calls).toEqual(["refresh", "me"])
    expect(window.sessionStorage.getItem(FULL_PROOF_KEY)).toBeNull()
  })

  it("names the way out for a lost passkey, and shows no button while passkeys do not run", async () => {
    passkeysRun()
    mocks.post.mockResolvedValue({ data: undefined, error: { status: 404 }, response: { status: 404, headers: new Headers() } })
    mocks.auth.mfaRequirement = "passkey"
    renderPage()

    expect(await screen.findByTestId("passkey-lost-way-out")).toHaveTextContent(
      "auth.mfaRequiredPasskeyLost"
    )
    await waitFor(() =>
      expect(mocks.post).toHaveBeenCalledWith("/api/v1/auth/passkeys/assertion/options")
    )
    await waitFor(() => expect(screen.queryByTestId("passkey-sign-in")).not.toBeInTheDocument())
    expect(mocks.loadWebAuthn).not.toHaveBeenCalled()
    expect(mocks.complete).not.toHaveBeenCalled()
  })

  it("names the same way out on a browser without WebAuthn, and asks nothing", async () => {
    mocks.auth.mfaRequirement = "passkey"
    renderPage()

    expect(await screen.findByTestId("passkey-lost-way-out")).toHaveTextContent(
      "auth.mfaRequiredPasskeyLost"
    )
    expect(screen.queryByTestId("passkey-sign-in")).not.toBeInTheDocument()
    expect(mocks.post).not.toHaveBeenCalled()
    expect(mocks.complete).not.toHaveBeenCalled()
  })

  it("stays on the step when the passkey sign-in is refused", async () => {
    passkeysRun()
    mocks.auth.mfaRequirement = "passkey"
    mocks.auth.loginWithPasskey.mockRejectedValue({
      status: 400,
      code: "Passkey.VerificationFailed",
      detail: "The passkey could not be verified.",
    })
    renderPage()

    fireEvent.click(
      within(await screen.findByTestId("passkey-sign-in")).getByRole("button", {
        name: "auth.passkey.signInWithYourPasskey",
      })
    )

    expect(await screen.findByTestId("passkey-message")).toHaveTextContent(
      "The passkey could not be verified."
    )
    expect(mocks.complete).not.toHaveBeenCalled()
  })
})

describe("TwoFactorRequiredPage in application mode: a passkey account (S20 PR C, Fact 14)", () => {
  const HANDLE = "0123456789abcdef".repeat(4)
  const RESUME = `https://api.example.com/api/v1/auth/authorize/resume?client_id=app&auth_request=${HANDLE}`
  const APPLICATION = { mode: "application", returnTo: RESUME, from: "/" }

  it("names the passkey, not the app, for an account whose qualifying factor is a passkey", async () => {
    mocks.get.mockResolvedValue({
      data: { id: "u-1", qualifyingMfa: true, totpEnabled: false, passkeyCount: 1 },
      error: undefined,
    })
    renderPage(APPLICATION)

    expect(await screen.findByText("auth.mfaPasskeyAlreadyEnrolled")).toBeInTheDocument()
    expect(screen.queryByText("auth.mfaAppAlreadyEnrolled")).not.toBeInTheDocument()
    expect(screen.getByRole("button", { name: "auth.mfaAppContinue" })).toBeInTheDocument()
  })
})

import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom"
import { beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"

const { post, completion, completeEmailVerification } = vi.hoisted(() => ({
  post: vi.fn(),
  completeEmailVerification: vi.fn(),
  completion: {
    returnTo: null as string | null,
    complete: vi.fn(),
    challenge: vi.fn(),
    interstitial: vi.fn(),
  },
}))

vi.mock("@authsystem/api/env", () => ({
  API_BASE_URL: "https://api.example.com",
}))
vi.mock("@authsystem/api/client", () => ({
  api: { POST: (...args: unknown[]) => post(...args) },
}))
vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({ completeEmailVerification }),
}))
vi.mock("../login-completion", () => ({
  useLoginCompletion: () => completion,
}))
vi.mock("@authsystem/ui/auth-layout", () => ({
  AuthLayout: ({
    title,
    children,
    footer,
  }: {
    title: string
    children: React.ReactNode
    footer?: React.ReactNode
  }) => (
    <div>
      <h1>{title}</h1>
      {children}
      {footer}
    </div>
  ),
}))

// The application header is flow-branding.test.tsx's concern; this page's own
// contract is tested here without the branding providers.
vi.mock("../flow-branding", () => ({
  useFlowBranding: () => ({
    appBranding: null,
    layout: { appName: null, appLogoUrl: null, securedBy: null },
  }),
}))

import { VerifyEmailPage } from "./verify-email-page"

const AUTHORIZE =
  "https://api.example.com/api/v1/auth/authorize?client_id=app&state=xyz"

function Landing() {
  const location = useLocation()
  return (
    <div data-testid="landing" data-state={JSON.stringify(location.state)}>
      {location.pathname}
    </div>
  )
}

function renderWith(state: unknown) {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  })
  return render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[{ pathname: "/verify-email", state }]}>
        <Routes>
          <Route path="/verify-email" element={<VerifyEmailPage />} />
          <Route path="*" element={<Landing />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  )
}

describe("VerifyEmailPage", () => {
  beforeEach(() => {
    post.mockReset()
    post.mockResolvedValue({ data: { maskedEmail: "j***@one.example" } })
    completeEmailVerification.mockReset()
    completion.complete.mockReset()
    completion.returnTo = null
  })

  it("always offers the way back to sign-in, carrying a pending request", () => {
    // The server answers a confirmed address exactly as it answers an unknown
    // one, so no error will ever arrive to route this person anywhere: the
    // link has to be there before anything fails.
    completion.returnTo = AUTHORIZE
    renderWith({
      email: "jane@one.example",
      expiresAt: new Date(Date.now() + 60_000).toISOString(),
    })

    expect(screen.getByRole("link", { name: /back to sign in/i })).toHaveAttribute(
      "href",
      `/login?returnTo=${encodeURIComponent(AUTHORIZE)}`
    )
  })

  it("carries a stored request back to sign-in as client_id and its handle (OI-145)", () => {
    const handle = "0123456789abcdef".repeat(4)
    completion.returnTo = `https://api.example.com/api/v1/auth/authorize/resume?client_id=app&auth_request=${handle}`
    renderWith({
      email: "jane@one.example",
      expiresAt: new Date(Date.now() + 60_000).toISOString(),
    })

    expect(
      screen.getByRole("link", { name: /back to sign in/i })
    ).toHaveAttribute("href", `/login?client_id=app&auth_request=${handle}`)
  })

  it("links plainly to sign-in when no request is pending", () => {
    renderWith({
      email: "jane@one.example",
      expiresAt: new Date(Date.now() + 60_000).toISOString(),
    })

    expect(screen.getByRole("link", { name: /back to sign in/i })).toHaveAttribute(
      "href",
      "/login"
    )
  })

  it("requests a code on mount only when it was not handed a live one", async () => {
    const live = renderWith({
      email: "jane@one.example",
      expiresAt: new Date(Date.now() + 60_000).toISOString(),
    })
    await new Promise((resolve) => setTimeout(resolve, 20))
    expect(post).not.toHaveBeenCalled()
    live.unmount()

    renderWith({ email: "jane@one.example" })
    await waitFor(() =>
      expect(post).toHaveBeenCalledWith(
        "/api/v1/Auth/resend-verification-email",
        { body: { email: "jane@one.example" } }
      )
    )
  })

  // OI-318: the words go with the sign-in, for the completion to say or not.
  it("hands the sign-in to the completion, with its greeting", async () => {
    const signedIn = { status: "authenticated", firstSignIn: true }
    completeEmailVerification.mockResolvedValue(signedIn)
    renderWith({
      email: "jane@one.example",
      expiresAt: new Date(Date.now() + 60_000).toISOString(),
    })

    await userEvent.setup().type(screen.getByRole("textbox"), "123456")

    await waitFor(() =>
      expect(completion.complete.mock.calls).toEqual([
        [signedIn, { welcome: "Welcome back" }],
      ])
    )
  })

  it("falls back to sign-in without an address to verify", () => {
    renderWith(null)

    expect(screen.getByTestId("landing")).toHaveTextContent("/login")
  })

  it.each([
    ["EmailVerification.TooManyAttempts", true],
    ["EmailVerification.WrongCodeLimitReached", false],
  ])(
    // OI-346: a new code gets five new tries; once the account's wrong codes for the
    // day are reached it would be refused too, so the page offers none.
    "after %s, offers a new code and takes one: %s",
    async (code, offered) => {
      completeEmailVerification.mockRejectedValue({
        status: 400,
        code,
        detail: `refused: ${code}`,
      })
      renderWith({
        email: "jane@one.example",
        expiresAt: new Date(Date.now() + 60_000).toISOString(),
      })

      await userEvent.setup().type(screen.getByRole("textbox"), "123456")

      expect(await screen.findByText(`refused: ${code}`)).toBeInTheDocument()
      const resend = screen.getByRole("button", { name: i18n.t("auth.resendCode") })
      if (offered) {
        expect(resend).toBeEnabled()
        expect(screen.getByRole("textbox")).toBeEnabled()
        expect(screen.getByText(/expires in/i)).toBeInTheDocument()
      } else {
        expect(resend).toBeDisabled()
        expect(screen.getByRole("textbox")).toBeDisabled()
        expect(screen.queryByText(/expires in/i)).not.toBeInTheDocument()
      }
      expect(screen.getByRole("link", { name: /back to sign in/i })).toBeInTheDocument()
    }
  )

  // S20 PR C, IN 5: a backstop. The address is confirmed, and the account signs
  // in with its passkey alone: the sentence stays, with the way to the passkey.
  it("keeps the sentence that asks for the passkey, with the way to the sign-in page, asking it for the passkey", async () => {
    completeEmailVerification.mockRejectedValue({
      status: 403,
      code: "Auth.PasskeyRequired",
      detail: "This account signs in with its passkey.",
    })
    renderWith({
      email: "jane@one.example",
      expiresAt: new Date(Date.now() + 60_000).toISOString(),
    })

    await userEvent.setup().type(
      screen.getByLabelText(i18n.t("auth.verifyEmailCodeLabel")),
      "123456"
    )

    const note = await screen.findByTestId("passkey-required-note")
    expect(note).toHaveTextContent("This account signs in with its passkey.")
    expect(
      screen.getByRole("link", { name: i18n.t("auth.passkey.signInWithYourPasskey") })
    ).toHaveAttribute("href", "/login")
    expect(completion.complete).not.toHaveBeenCalled()

    await userEvent.setup().click(
      screen.getByRole("link", { name: i18n.t("auth.passkey.signInWithYourPasskey") })
    )
    expect(screen.getByTestId("landing").dataset.state).toContain('"method":"passkey"')
  })
})

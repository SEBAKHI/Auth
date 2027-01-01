import { fireEvent, render, screen, waitFor } from "@testing-library/react"
import { MemoryRouter } from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"

const { complete, loginExternal, toast, requestExternalNonce } = vi.hoisted(() => ({
  complete: vi.fn(),
  loginExternal: vi.fn(),
  toast: { success: vi.fn(), error: vi.fn() },
  requestExternalNonce: vi.fn(),
}))

vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({ loginExternal }),
}))
vi.mock("sonner", () => ({ toast }))
vi.mock("./use-external-providers", () => ({
  useExternalProviders: () => ({
    appleEnabled: true,
    appleServicesId: "com.example.web",
  }),
}))
vi.mock("./request-nonce", () => ({
  requestExternalNonce: (...args: unknown[]) => requestExternalNonce(...args),
}))
vi.mock("../login-completion", () => ({
  useLoginCompletion: () => ({ complete, challenge: vi.fn() }),
}))

import { AppleSignIn } from "./apple-sign-in"
import { NonceCookieAdvice } from "./nonce-notices"
import { resetNonceRefusals } from "./nonce-refusals"

/**
 * S10 for the Apple button: no nonce from the API means Apple is not opened at all (T-4), and
 * its refusals count with Google's toward the cookie advice (T-5).
 *
 * Deliberate break, verified red: Apple initialised and opened without checking for a nonce.
 */
describe("the Apple button and the server's nonce", () => {
  const init = vi.fn()
  const signIn = vi.fn()

  beforeEach(() => {
    resetNonceRefusals()
    init.mockReset()
    signIn.mockReset().mockResolvedValue({
      authorization: { id_token: "apple-token", code: "apple-code" },
    })
    // The script is "already loaded": no request leaves for Apple's CDN.
    window.AppleID = { auth: { init, signIn } }
    loginExternal.mockReset()
    toast.error.mockReset()
    toast.success.mockReset()
    requestExternalNonce
      .mockReset()
      .mockResolvedValue({ nonce: "server-nonce" })
  })

  afterEach(() => {
    delete window.AppleID
  })

  function renderButton() {
    return render(
      <MemoryRouter>
        <AppleSignIn />
        <NonceCookieAdvice />
      </MemoryRouter>
    )
  }

  it("opens Apple with the server's nonce and signs in with it", async () => {
    const first = { status: "authenticated", firstSignIn: true }
    loginExternal.mockResolvedValue(first)
    renderButton()

    fireEvent.click(screen.getByRole("button", { name: "Continue with Apple" }))

    await waitFor(() =>
      expect(loginExternal).toHaveBeenCalledWith(
        "apple",
        "apple-token",
        "server-nonce",
        expect.anything()
      )
    )
    // The outcome goes on whole: the server's word that it is the account's first (OI-357).
    await waitFor(() =>
      expect(complete).toHaveBeenCalledWith(first, { proof: "external", welcome: "Welcome back" })
    )
    expect(init).toHaveBeenCalledWith(
      expect.objectContaining({ nonce: "server-nonce" })
    )
    // One ask, no retry: Apple's window must open within the click's user gesture.
    expect(requestExternalNonce).toHaveBeenCalledWith({ retry: false })
  })

  it("does not open Apple when the API hands out no nonce, and says so", async () => {
    requestExternalNonce.mockResolvedValueOnce({ unavailable: true })
    renderButton()

    fireEvent.click(screen.getByRole("button", { name: "Continue with Apple" }))

    expect(
      await screen.findByTestId("external-nonce-unavailable")
    ).toHaveTextContent("Sign-in with Apple is unavailable right now")
    expect(init).not.toHaveBeenCalled()
    expect(signIn).not.toHaveBeenCalled()
    expect(loginExternal).not.toHaveBeenCalled()
  })

  it("counts its refusals toward the cookie advice", async () => {
    const refusal = {
      status: 400,
      code: "ExternalAuth.NonceRequired",
      detail: "The sign-in could not be verified. Please try again.",
    }
    loginExternal.mockRejectedValue(refusal)
    renderButton()
    const button = screen.getByRole("button", { name: "Continue with Apple" })

    fireEvent.click(button)
    await waitFor(() =>
      expect(toast.error).toHaveBeenCalledWith(refusal.detail)
    )
    await waitFor(() => expect(button).toBeEnabled())
    fireEvent.click(button)

    expect(
      await screen.findByTestId("external-nonce-cookie-blocked")
    ).toBeInTheDocument()
    expect(toast.error).toHaveBeenCalledTimes(1)
  })

  it("starts the count over on an answer from past the nonce check", async () => {
    const refusal = {
      status: 400,
      code: "ExternalAuth.NonceRequired",
      detail: "The sign-in could not be verified. Please try again.",
    }
    loginExternal
      .mockRejectedValueOnce(refusal)
      .mockRejectedValueOnce({
        status: 400,
        code: "ExternalAuth.EmailNotVerified",
        detail: "Verify your email.",
      })
      .mockRejectedValueOnce(refusal)
    renderButton()
    const button = screen.getByRole("button", { name: "Continue with Apple" })

    for (let i = 1; i <= 3; i++) {
      fireEvent.click(button)
      await waitFor(() => expect(toast.error).toHaveBeenCalledTimes(i))
      await waitFor(() => expect(button).toBeEnabled())
    }

    expect(
      screen.queryByTestId("external-nonce-cookie-blocked")
    ).not.toBeInTheDocument()
  })

  it("does not name the email sign-in when the nonce is unavailable in capture mode (the recovery page)", async () => {
    requestExternalNonce.mockResolvedValueOnce({ unavailable: true })
    render(
      <MemoryRouter>
        <AppleSignIn onCredential={() => {}} />
      </MemoryRouter>
    )

    fireEvent.click(screen.getByRole("button", { name: "Continue with Apple" }))

    const notice = await screen.findByTestId("external-nonce-unavailable")
    expect(notice).toHaveTextContent(
      "Sign-in with Apple is unavailable right now"
    )
    expect(notice).not.toHaveTextContent("use your email address on this page")
  })
})

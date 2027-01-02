import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { beforeEach, describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"

/**
 * D-215-3 on the profile: «Remove password» is offered only where the server
 * would allow it as far as the page can tell, always behind a confirmation;
 * where the emailed code is the second step it says what to do first instead of
 * showing a button that would be refused; and a session too old for it is asked
 * to sign in again.
 */

const mocks = vi.hoisted(() => ({
  post: vi.fn(),
  codeSignInOffered: true,
}))

vi.mock("@authsystem/api/client", () => ({
  api: { POST: (...args: unknown[]) => mocks.post(...args) },
  // The window refreshes this browser's token before it hands back (REVIEW-FIXES 152 F23).
  refreshSessionNow: () => Promise.resolve(true),
}))
vi.mock("@authsystem/ui/branding", () => ({
  useSignInOptions: () => ({
    codeSignInOffered: mocks.codeSignInOffered,
    primaryMethod: "password",
    selfRegistrationOpen: true,
    passwordAtSignUp: true,
    nameAtSignUp: true,
  }),
}))
vi.mock("@authsystem/auth/reauthenticate-dialog", () => ({
  ReauthenticateDialog: ({
    description,
    passwordOnly,
    onProved,
  }: {
    description?: string
    passwordOnly?: boolean
    onProved?: () => void
  }) => (
    <div role="dialog" aria-label="confirm it is you" data-password-only={String(passwordOnly)}>
      {description}
      <button onClick={onProved}>proved</button>
    </div>
  ),
}))

import { setAccessToken } from "@authsystem/api/token-store"
import {
  readRememberedAccounts,
  REMEMBERED_ACCOUNTS_KEY,
} from "@authsystem/auth/remembered-accounts"

import { RemovePasswordCard } from "./remove-password-card"
import { removePasswordOffer } from "./remove-password-offer"

const ME = {
  id: "11111111-1111-1111-1111-111111111111",
  email: "jane@one.example",
  hasPassword: true,
  emailConfirmed: true,
  emailCodeEnabled: false,
} as never as Parameters<typeof RemovePasswordCard>[0]["me"]

function renderCard(me = ME) {
  const client = new QueryClient({ defaultOptions: { mutations: { retry: false } } })
  return render(
    <QueryClientProvider client={client}>
      <RemovePasswordCard me={me} />
    </QueryClientProvider>
  )
}

describe("removePasswordOffer", () => {
  it.each([
    ["an account with a password, email on, a confirmed address", ME, true, "offered"],
    ["no password to remove", { ...ME, hasPassword: false }, true, "none"],
    ["an API that does not say", { ...ME, hasPassword: undefined }, true, "none"],
    ["email sending off", ME, false, "none"],
    ["an unconfirmed address", { ...ME, emailConfirmed: false }, true, "none"],
    ["the emailed code as the second step", { ...ME, emailCodeEnabled: true }, true, "blockedByEmailCode"],
    // D-110-1: platform authority keeps the app as a second proof.
    ["platform authority without the app", { ...ME, permissions: ["users:read"] }, true, "blockedByPlatformAuthority"],
    ["platform authority with the app", { ...ME, permissions: ["users:read"], totpEnabled: true }, true, "offered"],
    // S20 (Fact 19): a passkey does not lift it. The app is the proof D-110-1 keeps.
    [
      "a passkey-only administrator",
      { ...ME, permissions: ["users:read"], qualifyingMfa: true, totpEnabled: false, passkeyCount: 1 },
      true,
      "blockedByPlatformAuthority",
    ],
    ["no platform authority", { ...ME, permissions: [] }, true, "offered"],
  ])("%s", (_label, me, codeSignInOffered, expected) => {
    expect(removePasswordOffer(me as typeof ME, codeSignInOffered)).toBe(expected)
  })
})

describe("RemovePasswordCard", () => {
  beforeEach(() => {
    mocks.post.mockReset()
    mocks.codeSignInOffered = true
  })

  it("removes the password only after the confirmation", async () => {
    mocks.post.mockResolvedValue({ response: new Response(null, { status: 204 }) })
    setAccessToken(`e30.${btoa(JSON.stringify({ sub: ME.id }))}.sig`)
    window.localStorage.setItem(
      REMEMBERED_ACCOUNTS_KEY,
      JSON.stringify([{ id: ME.id, email: ME.email, name: null, ways: ["password"] }])
    )
    renderCard()
    const user = userEvent.setup()

    await user.click(screen.getByRole("button", { name: "Remove password" }))
    expect(mocks.post).not.toHaveBeenCalled()
    const dialog = await screen.findByRole("alertdialog")
    expect(dialog).toHaveTextContent("jane@one.example")
    expect(dialog).toHaveTextContent(/signed out/i)

    await user.click(
      screen.getAllByRole("button", { name: "Remove password" }).at(-1)!
    )

    await waitFor(() =>
      expect(mocks.post).toHaveBeenCalledWith("/api/v1/Auth/remove-password")
    )
    // This browser asks the account for no password from now on (OI-358, T11).
    await waitFor(() => expect(readRememberedAccounts()[0].ways).toEqual(["code"]))
    window.localStorage.clear()
    setAccessToken(null)
  })

  it("explains the emailed second step instead of a button that would be refused", () => {
    renderCard({ ...ME, emailCodeEnabled: true } as typeof ME)

    expect(screen.queryByRole("button", { name: "Remove password" })).toBeNull()
    expect(
      screen.getByText(/Turn off the code by email, or set up the authenticator app, first/)
    ).toBeInTheDocument()
  })

  it("explains the authenticator app a platform administrator needs first", () => {
    renderCard({ ...ME, permissions: ["users:read"] } as typeof ME)

    expect(screen.queryByRole("button", { name: "Remove password" })).toBeNull()
    expect(screen.getByText(/platform administration rights/)).toBeInTheDocument()
    expect(screen.getByText(/set up the authenticator app first/)).toBeInTheDocument()
  })

  it("shows nothing while email sending is off", () => {
    mocks.codeSignInOffered = false
    const { container } = renderCard()

    expect(container).toBeEmptyDOMElement()
  })

  it("asks a session too old for it for the password, and removes it once that is given", async () => {
    mocks.post.mockResolvedValue({
      error: { status: 403, code: "Auth.ReauthenticationRequired", detail: "Sign in again" },
    })
    renderCard()
    const user = userEvent.setup()

    await user.click(screen.getByRole("button", { name: "Remove password" }))
    await user.click(
      (await screen.findAllByRole("button", { name: "Remove password" })).at(-1)!
    )

    const proof = await screen.findByRole("dialog", { name: "confirm it is you" })
    expect(proof).toHaveTextContent(/confirm it's you with your password/)
    expect(proof).toHaveAttribute("data-password-only", "true")

    await user.click(screen.getByRole("button", { name: "proved" }))
    await waitFor(() =>
      expect(mocks.post.mock.calls.filter(([path]) => path === "/api/v1/Auth/remove-password")).toHaveLength(2)
    )
  })
})

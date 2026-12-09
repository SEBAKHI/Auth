import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { fireEvent, render, screen } from "@testing-library/react"
import { MemoryRouter } from "react-router-dom"
import { afterEach, describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"

/**
 * REVIEW 213 F3: the forced change asks for the current password, which a person who signed in
 * with Google, Apple, a passkey or an emailed code may never have had, so the page has two ways
 * out. The browser test (password-generator.spec.ts) follows both to their pages; this pins what
 * each press asks of the session. Deliberate break, verified red: the actions removed.
 */

const mocks = vi.hoisted(() => ({ logout: vi.fn() }))

vi.mock("@authsystem/api/client", () => ({
  api: {
    GET: () =>
      Promise.resolve({
        data: { email: "person@example.test", hasPassword: true },
        response: new Response(null, { status: 200 }),
      }),
    POST: vi.fn(),
  },
}))
vi.mock("@authsystem/api/password-policy", async (importOriginal) => {
  const actual =
    await importOriginal<typeof import("@authsystem/api/password-policy")>()
  return { ...actual, usePasswordPolicy: () => ({ policy: undefined, isPending: false }) }
})
vi.mock("../auth-context", () => ({ useAuth: () => ({ logout: mocks.logout }) }))
vi.mock("../login-completion", () => ({
  useLoginCompletion: () => ({ returnTo: null, complete: vi.fn() }),
}))
vi.mock("../flow-branding", () => ({
  useFlowBranding: () => ({
    appBranding: null,
    layout: { appName: null, appLogoUrl: null, securedBy: null },
  }),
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

const { ForcePasswordChangePage } = await import("./force-password-change")
const { clearSignOutToPasswordReset, pendingSignOutToPasswordReset } = await import(
  "../sign-out-to-reset"
)

function renderPage() {
  return render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={["/force-password-change"]}>
        <ForcePasswordChangePage />
      </MemoryRouter>
    </QueryClientProvider>
  )
}

describe("ForcePasswordChangePage's ways out", () => {
  afterEach(() => {
    mocks.logout.mockReset()
    clearSignOutToPasswordReset()
  })

  it("Forgot your current password? signs out on its way to the reset form, with the address", async () => {
    renderPage()

    fireEvent.click(
      await screen.findByRole("button", { name: "Forgot your current password?" })
    )

    expect(mocks.logout).toHaveBeenCalledTimes(1)
    expect(pendingSignOutToPasswordReset()).toEqual({ email: "person@example.test" })
  })

  it("Sign out signs out, and nothing steers it to the reset form", async () => {
    renderPage()

    fireEvent.click(await screen.findByRole("button", { name: "Sign out" }))

    expect(mocks.logout).toHaveBeenCalledTimes(1)
    expect(pendingSignOutToPasswordReset()).toBeNull()
  })
})

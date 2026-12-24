import type * as React from "react"
import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { cleanup, render, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { RouterProvider, createBrowserRouter } from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"

/**
 * OI-330 on the two pages an emailed link opens, in the browser's own history:
 * the address holds no token once the page has rendered, whichever form the link
 * has, and the token is still what the page sends, after a refresh and after the
 * trip through the sign-in too. The way back is the real completion rule and the
 * real guard. Deliberate break, verified red: `resolveFrom` without the hash.
 */
const TOKEN = "bGluay10b2tlbg-_1"

const mocks = vi.hoisted(() => ({
  post: vi.fn(),
  auth: { status: "unauthenticated", user: null as { email: string } | null },
}))

vi.mock("@authsystem/api/env", () => ({
  API_BASE_URL: "https://api.example.com",
}))
vi.mock("@authsystem/api/client", () => ({
  api: {
    GET: () => Promise.resolve({ data: { minimumLength: 8 } }),
    POST: (...args: unknown[]) => mocks.post(...args),
  },
}))
vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({ ...mocks.auth, login: vi.fn(), logout: vi.fn() }),
}))
vi.mock("sonner", () => ({
  toast: { error: vi.fn(), success: vi.fn(), warning: vi.fn() },
}))
vi.mock("@authsystem/ui/auth-layout", () => ({
  AuthLayout: ({
    title,
    children,
  }: {
    title: string
    children: React.ReactNode
  }) => (
    <div>
      <h1>{title}</h1>
      {children}
    </div>
  ),
}))

const { AcceptInvitationPage } = await import("./accept-invitation")
const { ResetPasswordPage } = await import("./reset-password")
const { RequireAnonymous } = await import("../require-auth")
const { useLoginCompletion } = await import("../login-completion")

/** A sign-in page whose one button ends the sign-in, as every real one does. */
function SignIn() {
  const { complete } = useLoginCompletion()
  return (
    <button onClick={() => complete({ requiresPasswordChange: false })}>
      signed in
    </button>
  )
}

/** The document as a browser loads it: a new router over the address and the entry's state. */
function load() {
  const router = createBrowserRouter([
    { path: "/accept-invitation", element: <AcceptInvitationPage /> },
    { path: "/reset-password", element: <ResetPasswordPage /> },
    {
      element: <RequireAnonymous />,
      children: [{ path: "/login", element: <SignIn /> }],
    },
    { path: "*", element: <p>elsewhere</p> },
  ])
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  })
  const page = (
    <QueryClientProvider client={client}>
      <RouterProvider router={router} />
    </QueryClientProvider>
  )
  return { router, view: render(page) }
}

function refresh(loaded: ReturnType<typeof load>) {
  cleanup()
  loaded.router.dispose()
  return load()
}

/** The bodies sent to one path. */
const sentTo = (path: string) =>
  mocks.post.mock.calls
    .filter(([called]) => called === path)
    .map(([, init]) => (init as { body: { token?: string } }).body.token)

const addressIsClean = () =>
  waitFor(() => expect(window.location.href).not.toContain(TOKEN))

const FORMS = [
  ["after the hash", `#token=${TOKEN}`],
  ["in the query, as the links already in mailboxes", `?token=${TOKEN}`],
]

beforeEach(async () => {
  await i18n.changeLanguage("en")
  mocks.auth.status = "unauthenticated"
  mocks.auth.user = null
  mocks.post.mockReset()
  mocks.post.mockImplementation((path: string) =>
    Promise.resolve({
      data: path.endsWith("/preview")
        ? {
            id: "44444444-4444-4444-4444-444444444444",
            organizationName: "Northwind",
            email: "rep@example.com",
            status: "Pending",
            isExpired: false,
            userExists: true,
          }
        : { success: true, organizationId: "o-1" },
      response: new Response(null, { status: 200 }),
    })
  )
  window.sessionStorage.clear()
  window.history.pushState(null, "", "/")
})
afterEach(cleanup)

describe.each(FORMS)("a link whose token stands %s", (_form, rest) => {
  it("opens the reset page, whose address is clean, and is sent, after a refresh too", async () => {
    window.history.pushState(null, "", `/reset-password${rest}`)
    const loaded = load()
    await addressIsClean()
    expect(window.location.pathname).toBe("/reset-password")

    refresh(loaded)
    const user = userEvent.setup()
    await user.type(await screen.findByLabelText("New password"), "NewPass1!")
    await user.type(screen.getByLabelText("Confirm password"), "NewPass1!")
    await user.click(screen.getByRole("button", { name: "Reset password" }))

    await waitFor(() =>
      expect(sentTo("/api/v1/Auth/reset-password")).toEqual([TOKEN])
    )
  })

  it("opens the invitation, whose address is clean, and is sent, after a refresh too", async () => {
    window.history.pushState(null, "", `/accept-invitation${rest}`)
    const loaded = load()
    await screen.findByText("Northwind")
    await addressIsClean()
    expect(window.location.pathname).toBe("/accept-invitation")

    refresh(loaded)
    await screen.findByText("Northwind")

    expect(sentTo("/api/v1/Invitations/preview")).toEqual([TOKEN, TOKEN])
    expect(window.location.href).not.toContain(TOKEN)
  })
})

describe("the way through the sign-in", () => {
  async function toTheSignIn() {
    window.history.pushState(null, "", `/accept-invitation#token=${TOKEN}`)
    const loaded = load()
    const user = userEvent.setup()
    await user.click(
      await screen.findByRole("button", { name: "Sign in to accept" })
    )
    await screen.findByRole("button", { name: "signed in" })
    expect(window.location.href).not.toContain(TOKEN)
    return { ...loaded, user }
  }

  async function acceptsBackOnTheInvitation() {
    // The note this tab keeps accepts by itself, with the token that came back.
    await waitFor(() =>
      expect(sentTo("/api/v1/Invitations/accept")).toEqual([TOKEN])
    )
    expect(window.location.href).not.toContain(TOKEN)
  }

  it("comes back with its token by the completion rule", async () => {
    const { user } = await toTheSignIn()

    // The sign-in has ended, and the guard has not rendered again yet.
    mocks.auth.user = { email: "rep@example.com" }
    const signedIn = screen.getByRole("button", { name: "signed in" })
    mocks.auth.status = "authenticated"
    await user.click(signedIn)

    await acceptsBackOnTheInvitation()
  })

  it("comes back with its token by the guard, when that one is first", async () => {
    const loaded = await toTheSignIn()

    mocks.auth.user = { email: "rep@example.com" }
    mocks.auth.status = "authenticated"
    // The session alone wakes the guard: nothing on the page completed anything.
    refresh(loaded)

    await acceptsBackOnTheInvitation()
  })
})

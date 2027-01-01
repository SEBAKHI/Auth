import type * as React from "react"
import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { act, cleanup, render, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"

/**
 * OI-192: the accept page sends the person on, and asks for nothing twice.
 *
 * (a) Signed in: Accept lands in the application when the server gives a launch
 *     address that passes the launch check, on the organization otherwise, and
 *     says so when the application role was dropped.
 * (b) Signed out: "Sign in to accept" leaves a note in this tab; back from the
 *     sign-in, the page accepts once, by itself, and never without the note, so
 *     a link alone accepts nothing.
 * (c) New account: register, then the ordinary sign-in with the password just
 *     typed, then the one completion rule, which launches the application.
 *
 * The API is answered at the typed client; the completion rule and the launch
 * check are the real ones, with only `location.assign` stubbed.
 */

const mocks = vi.hoisted(() => ({
  get: vi.fn(),
  /** The preview, a read sent as a POST so that its token stands in the body (OI-330). */
  preview: vi.fn(),
  post: vi.fn(),
  login: vi.fn(),
  logout: vi.fn(),
  refreshUser: vi.fn(),
  warning: vi.fn(),
  /** The deployment's sign-up options (OI-215); null is "not known", as outside a provider. */
  signInOptions: null as null | {
    codeSignInOffered: boolean
    primaryMethod: "password" | "code"
    selfRegistrationOpen: boolean
    passwordAtSignUp: boolean
    nameAtSignUp: boolean
    passkeySignInOffered?: boolean
  },
  auth: {
    status: "unauthenticated" as
      "loading" | "authenticated" | "unauthenticated" | "unavailable",
    user: null as { email: string } | null,
  },
}))

// S13: the bot check is turnstile-widget.test.tsx's own. Here a stand-in records
// what the page asks of it. By default it is the shipped Off (no field, no token);
// a test sets a token, or a hold, to see where the page sends it.
const bot = vi.hoisted(() => ({
  token: undefined as string | undefined,
  hold: false,
  prepared: [] as string[],
  spent: 0,
}))
vi.mock("@authsystem/auth/bot-defense/bot-check", () => ({
  useBotCheck: () => ({
    field: null,
    prepare: async (action: string) => {
      bot.prepared.push(action)
      if (bot.hold) return { proceed: false }
      return bot.token ? { proceed: true, token: bot.token } : { proceed: true }
    },
    spent: () => {
      bot.spent += 1
    },
  }),
}))
beforeEach(() => {
  bot.token = undefined
  bot.hold = false
  bot.prepared = []
  bot.spent = 0
})
vi.mock("@authsystem/api/env", () => ({
  API_BASE_URL: "https://api.example.com",
}))

vi.mock("@authsystem/api/client", () => ({
  api: {
    GET: (...args: unknown[]) => mocks.get(...args),
    POST: (...args: unknown[]) =>
      args[0] === "/api/v1/Invitations/preview"
        ? mocks.preview(args[1])
        : mocks.post(...args),
  },
}))

vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({
    ...mocks.auth,
    login: mocks.login,
    logout: mocks.logout,
    refreshUser: mocks.refreshUser,
  }),
}))

vi.mock("@authsystem/ui/branding", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@authsystem/ui/branding")>()),
  useSignInOptions: () => mocks.signInOptions,
  // The code screens' header reads the platform's branding.
  useBranding: () => ({
    name: "AuthSystem",
    logoUrl: null,
    isPending: false,
    staySignedInOffered: true,
    signInOptions: mocks.signInOptions,
  }),
}))

vi.mock("sonner", () => ({
  toast: { error: vi.fn(), success: vi.fn(), warning: mocks.warning },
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

const { AcceptInvitationPage, ACCEPT_AFTER_SIGN_IN_KEY } =
  await import("./accept-invitation")

const TOKEN = "aW52aXRhdGlvbi10b2tlbi1mb3ItdGhlLXRlc3Q"
const INVITATION_ID = "44444444-4444-4444-4444-444444444444"
const ORGANIZATION_ID = "55555555-5555-5555-5555-555555555555"
const LAUNCH =
  "https://crm.example.com/signin/start?iss=https%3A%2F%2Fid.example.com"
const EMAIL = "rep@example.com"
const PASSWORD = "Passw0rd!x"

const preview = (overrides: Record<string, unknown> = {}) => ({
  id: INVITATION_ID,
  organizationName: "Northwind",
  email: EMAIL,
  roleName: "Member",
  invitedByName: "Ada Admin",
  status: "Pending",
  expiresAt: "2026-12-01T00:00:00Z",
  isExpired: false,
  isAlreadyMember: false,
  userExists: true,
  applicationName: "Customer Desk",
  applicationLogoUrl: null,
  applicationLogoUrlDark: null,
  applicationRoleName: "Sales representative",
  ...overrides,
})

const accepted = (overrides: Record<string, unknown> = {}) => ({
  success: true,
  organizationId: ORGANIZATION_ID,
  organizationName: "Northwind",
  roleName: "Member",
  applicationRoleName: "Sales representative",
  applicationRoleOutcome: "Applied",
  application: {
    code: "CRM",
    name: "Customer Desk",
    logoUrl: null,
    logoUrlDark: null,
  },
  launchUrl: LAUNCH,
  ...overrides,
})

function ok<T>(data: T) {
  return Promise.resolve({
    data,
    response: new Response(null, { status: 200 }),
  })
}

const assign = vi.fn()

/** Where the router ended up, and what it carried there. */
function Landing() {
  const location = useLocation()
  return (
    <div data-testid="landing">
      {location.pathname}
      {"|"}
      {JSON.stringify(location.state ?? null)}
    </div>
  )
}

function renderPage(
  invitation = preview(),
  {
    hash = `#token=${TOKEN}`,
    answer = () => ok(invitation) as Promise<unknown>,
  } = {}
) {
  mocks.preview.mockImplementation(answer)
  mocks.get.mockImplementation(() =>
    ok({
      minimumLength: 8,
      requireUppercase: true,
      requireLowercase: true,
      requireDigit: true,
      requireSpecialCharacter: true,
    })
  )
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  })
  return render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[`/accept-invitation${hash}`]}>
        <Routes>
          <Route path="/accept-invitation" element={<AcceptInvitationPage />} />
          <Route path="*" element={<Landing />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  )
}

function acceptCalls() {
  return mocks.post.mock.calls.filter(
    ([path]) => path === "/api/v1/Invitations/accept"
  )
}

function signedInAs(email: string) {
  mocks.auth.status = "authenticated"
  mocks.auth.user = { email }
}

beforeEach(async () => {
  await i18n.changeLanguage("en")
  assign.mockClear()
  vi.stubGlobal("location", {
    assign,
    href: "https://accounts.example.com/accept-invitation",
  })
  mocks.auth.status = "unauthenticated"
  mocks.auth.user = null
  mocks.signInOptions = null
  mocks.post.mockImplementation(() => ok(accepted()))
  window.sessionStorage.clear()
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.clearAllMocks()
})

describe("the summary", () => {
  it("names the application and its role when the invitation carries one", async () => {
    renderPage()

    expect(await screen.findByText("Customer Desk")).toBeInTheDocument()
    expect(screen.getByText("Application")).toBeInTheDocument()
    expect(screen.getByText("Application role")).toBeInTheDocument()
    expect(screen.getByText("Sales representative")).toBeInTheDocument()
  })

  it("has no application rows for a membership-only invitation", async () => {
    renderPage(preview({ applicationName: null, applicationRoleName: null }))

    await screen.findByText("Northwind")
    expect(screen.queryByText("Application")).toBeNull()
    expect(screen.queryByText("Application role")).toBeNull()
  })
})

describe("an invitation that cannot be shown", () => {
  const LINK_INVALID = "This invitation link is invalid."
  const refused = (status: number, code: string) => () =>
    Promise.resolve({
      error: { status, code },
      response: new Response(null, { status }),
    })
  const noAnswer = () => Promise.reject(new TypeError("Failed to fetch"))

  /** Whatever is wrong, the page keeps its title and the way back to the sign-in. */
  function expectTheFrame() {
    expect(
      screen.getByRole("heading", { name: "You're invited" })
    ).toBeInTheDocument()
    expect(
      screen.getByRole("link", { name: "Back to sign in" })
    ).toHaveAttribute("href", "/login")
  }

  it("without a token in the address, sends the person back to the email's link", async () => {
    renderPage(preview(), { hash: "" })

    expect(
      await screen.findByText(
        "There is no invitation in this address. Open the link in your invitation email again."
      )
    ).toBeInTheDocument()
    expect(mocks.preview).not.toHaveBeenCalled()
    expect(screen.queryByRole("button")).toBeNull()
    expectTheFrame()
  })

  it("says that the link is invalid where the server knows no such invitation", async () => {
    renderPage(preview(), {
      answer: refused(404, "Organization.InvitationNotFoundByToken"),
    })

    expect(await screen.findByText(LINK_INVALID)).toBeInTheDocument()
    expect(screen.queryByRole("button")).toBeNull()
    expectTheFrame()
  })

  it.each([
    ["429", refused(429, "Http.RateLimited"), /Too many requests were sent/],
    ["503", refused(503, "Http.Unavailable"), /couldn’t complete the action/],
    ["no answer", noAnswer, /server couldn’t be reached/],
    // What an API one version behind this page answers, while a deployment is under way.
    ["405", refused(405, "Http.MethodNotAllowed"), /action wasn’t completed/],
  ])(
    "on %s, says what happened, never that the link is invalid, and asks again",
    async (_, answer, sentence) => {
      const user = userEvent.setup()
      renderPage(preview(), { answer })

      expect(await screen.findByRole("alert")).toHaveTextContent(sentence)
      expect(screen.queryByText(LINK_INVALID)).toBeNull()
      expectTheFrame()

      // While it asks there is nothing to press twice.
      let settle: (answer: unknown) => void = () => {}
      mocks.preview.mockImplementation(
        () => new Promise((resolve) => (settle = resolve))
      )
      await user.click(screen.getByRole("button", { name: "Retry" }))
      await waitFor(() => expect(mocks.preview).toHaveBeenCalledTimes(2))
      expect(screen.queryByRole("button", { name: "Retry" })).toBeNull()

      settle(await ok(preview()))
      expect(await screen.findByText("Northwind")).toBeInTheDocument()
      expect(screen.queryByRole("alert")).toBeNull()
      expect(mocks.preview).toHaveBeenLastCalledWith({ body: { token: TOKEN } })
    }
  )

  it.each([
    ["reads the account again too", "unavailable", 1],
    [
      "leaves the account alone where nothing kept it from being read",
      "unauthenticated",
      0,
    ],
  ] as const)("Retry %s", async (_, status, reads) => {
    mocks.auth.status = status
    const user = userEvent.setup()
    renderPage(preview(), { answer: refused(503, "Http.Unavailable") })

    await user.click(await screen.findByRole("button", { name: "Retry" }))

    await waitFor(() => expect(mocks.preview).toHaveBeenCalledTimes(2))
    expect(mocks.refreshUser).toHaveBeenCalledTimes(reads)
  })

  it("keeps the form, and what is typed in it, when a second look fails", async () => {
    const user = userEvent.setup()
    renderPage(preview({ userExists: false }))
    await user.type(await screen.findByLabelText("First name"), "Mia")

    // The network goes and comes back, and the page looks again by itself.
    mocks.preview.mockImplementation(refused(503, "Http.Unavailable"))
    act(() => {
      window.dispatchEvent(new Event("offline"))
      window.dispatchEvent(new Event("online"))
    })
    await waitFor(() => expect(mocks.preview).toHaveBeenCalledTimes(2))
    await act(() => new Promise((resolve) => setTimeout(resolve, 50)))

    expect(screen.queryByRole("alert")).toBeNull()
    expect(screen.getByLabelText("First name")).toHaveValue("Mia")
  })
})

describe("(a) accepting while signed in", () => {
  beforeEach(() => signedInAs(EMAIL))

  it("enters the application at the server's launch address", async () => {
    const user = userEvent.setup()
    renderPage()

    await user.click(
      await screen.findByRole("button", { name: "Accept invitation" })
    )

    await waitFor(() => expect(assign).toHaveBeenCalledWith(LAUNCH))
    expect(screen.queryByTestId("landing")).toBeNull()
    // The token stands in the body of both calls, never in an address (OI-330).
    expect(mocks.preview).toHaveBeenCalledWith({ body: { token: TOKEN } })
    expect(acceptCalls()).toEqual([
      ["/api/v1/Invitations/accept", { body: { token: TOKEN } }],
    ])
  })

  it.each([
    ["no launch address", null],
    ["a javascript: address", "javascript:alert(1)"],
    [
      "an http address off the loopback host",
      "http://crm.example.com/signin/start",
    ],
  ])("lands on the organization with %s", async (_, launchUrl) => {
    mocks.post.mockImplementation(() => ok(accepted({ launchUrl })))
    const user = userEvent.setup()
    renderPage()

    await user.click(
      await screen.findByRole("button", { name: "Accept invitation" })
    )

    expect(await screen.findByTestId("landing")).toHaveTextContent(
      `/organizations/${ORGANIZATION_ID}|`
    )
    expect(assign).not.toHaveBeenCalled()
  })

  it("says the application role was dropped, and leads on to the organization", async () => {
    mocks.post.mockImplementation(() =>
      ok(
        accepted({
          applicationRoleOutcome: "Dropped",
          applicationRoleName: null,
          launchUrl: null,
        })
      )
    )
    const user = userEvent.setup()
    renderPage()

    await user.click(
      await screen.findByRole("button", { name: "Accept invitation" })
    )

    expect(
      await screen.findByTestId("invitation-role-dropped")
    ).toHaveTextContent(
      "You joined Northwind. The Customer Desk role was not given to you, because the person who invited you can no longer give it."
    )
    expect(assign).not.toHaveBeenCalled()

    await user.click(
      screen.getByRole("link", { name: "Go to the organization" })
    )
    expect(await screen.findByTestId("landing")).toHaveTextContent(
      `/organizations/${ORGANIZATION_ID}|`
    )
  })
})

describe("(b) back from the sign-in that 'Sign in to accept' started", () => {
  it("leaves a note in this tab naming the invitation, never its token", async () => {
    const user = userEvent.setup()
    renderPage()

    await user.click(
      await screen.findByRole("button", { name: "Sign in to accept" })
    )

    const note = JSON.parse(
      window.sessionStorage.getItem(ACCEPT_AFTER_SIGN_IN_KEY) ?? "null"
    )
    expect(note.invitationId).toBe(INVITATION_ID)
    expect(note.expiresAt).toBeGreaterThan(Date.now())
    expect(JSON.stringify(note)).not.toContain(TOKEN)
    expect(await screen.findByTestId("landing")).toHaveTextContent("/login|")
  })

  it("accepts once, by itself, removing the note before it sends", async () => {
    window.sessionStorage.setItem(
      ACCEPT_AFTER_SIGN_IN_KEY,
      JSON.stringify({
        invitationId: INVITATION_ID,
        expiresAt: Date.now() + 60_000,
      })
    )
    let noteWhenSent: string | null = "unset"
    mocks.post.mockImplementation(() => {
      noteWhenSent = window.sessionStorage.getItem(ACCEPT_AFTER_SIGN_IN_KEY)
      return ok(accepted())
    })
    signedInAs(EMAIL)

    renderPage()

    await waitFor(() => expect(assign).toHaveBeenCalledWith(LAUNCH))
    expect(acceptCalls()).toHaveLength(1)
    expect(noteWhenSent).toBeNull()
  })

  it("does not accept by itself without the note: a link alone accepts nothing", async () => {
    signedInAs(EMAIL)

    renderPage()

    expect(
      await screen.findByRole("button", { name: "Accept invitation" })
    ).toBeEnabled()
    await new Promise((resolve) => setTimeout(resolve, 50))
    expect(acceptCalls()).toHaveLength(0)
    expect(assign).not.toHaveBeenCalled()
  })

  it.each([
    [
      "an expired note",
      { invitationId: INVITATION_ID, expiresAt: Date.now() - 1 },
    ],
    [
      "a note for another invitation",
      { invitationId: "another", expiresAt: Date.now() + 60_000 },
    ],
  ])("does not accept by itself with %s", async (_, note) => {
    window.sessionStorage.setItem(
      ACCEPT_AFTER_SIGN_IN_KEY,
      JSON.stringify(note)
    )
    signedInAs(EMAIL)

    renderPage()

    await screen.findByRole("button", { name: "Accept invitation" })
    await new Promise((resolve) => setTimeout(resolve, 50))
    expect(acceptCalls()).toHaveLength(0)
  })

  it("does not accept for another account, and spends the note", async () => {
    window.sessionStorage.setItem(
      ACCEPT_AFTER_SIGN_IN_KEY,
      JSON.stringify({
        invitationId: INVITATION_ID,
        expiresAt: Date.now() + 60_000,
      })
    )
    signedInAs("someone-else@example.com")

    renderPage()

    expect(
      await screen.findByRole("button", { name: "Sign out" })
    ).toBeInTheDocument()
    await waitFor(() =>
      expect(window.sessionStorage.getItem(ACCEPT_AFTER_SIGN_IN_KEY)).toBeNull()
    )
    expect(acceptCalls()).toHaveLength(0)
  })
})

describe("(b2) the note belongs to the return from the sign-in (OI-195)", () => {
  const freshNote = () =>
    window.sessionStorage.setItem(
      ACCEPT_AFTER_SIGN_IN_KEY,
      JSON.stringify({
        invitationId: INVITATION_ID,
        expiresAt: Date.now() + 60_000,
      })
    )

  /** The page in one router, re-rendered in place as the session settles. */
  function renderInPlace() {
    mocks.preview.mockImplementation(() => ok(preview()))
    const client = new QueryClient({
      defaultOptions: { queries: { retry: false } },
    })
    const ui = (
      <QueryClientProvider client={client}>
        <MemoryRouter initialEntries={[`/accept-invitation#token=${TOKEN}`]}>
          <Routes>
            <Route
              path="/accept-invitation"
              element={<AcceptInvitationPage />}
            />
            <Route path="*" element={<Landing />} />
          </Routes>
        </MemoryRouter>
      </QueryClientProvider>
    )
    const view = render(ui)
    return { settle: () => view.rerender(ui) }
  }

  it("removes the note when the page loads and the tab has settled as signed out", async () => {
    freshNote()

    renderPage()

    await screen.findByRole("button", { name: "Sign in to accept" })
    expect(window.sessionStorage.getItem(ACCEPT_AFTER_SIGN_IN_KEY)).toBeNull()

    // A later signed-in visit in this tab finds nothing to accept by itself.
    cleanup()
    signedInAs(EMAIL)
    renderPage()
    await screen.findByRole("button", { name: "Accept invitation" })
    await new Promise((resolve) => setTimeout(resolve, 50))
    expect(acceptCalls()).toHaveLength(0)
  })

  it("removes nothing while the session is still loading", async () => {
    freshNote()
    mocks.auth.status = "loading"

    renderPage()

    await screen.findByRole("heading", { name: "You're invited" })
    await new Promise((resolve) => setTimeout(resolve, 50))
    expect(
      window.sessionStorage.getItem(ACCEPT_AFTER_SIGN_IN_KEY)
    ).not.toBeNull()
  })

  it("still accepts once on the round trip: note, sign-in, back loading, then signed in", async () => {
    const user = userEvent.setup()
    renderPage()
    await user.click(
      await screen.findByRole("button", { name: "Sign in to accept" })
    )
    expect(await screen.findByTestId("landing")).toHaveTextContent("/login|")
    cleanup()

    // Back from the sign-in: the session loads before it settles as signed in.
    mocks.auth.status = "loading"
    const page = renderInPlace()
    await screen.findByRole("heading", { name: "You're invited" })
    expect(
      window.sessionStorage.getItem(ACCEPT_AFTER_SIGN_IN_KEY)
    ).not.toBeNull()

    signedInAs(EMAIL)
    page.settle()

    await waitFor(() => expect(assign).toHaveBeenCalledWith(LAUNCH))
    expect(acceptCalls()).toHaveLength(1)
    expect(window.sessionStorage.getItem(ACCEPT_AFTER_SIGN_IN_KEY)).toBeNull()
  })
})

describe("(c) a new account", () => {
  const registered = {
    userId: "66666666-6666-6666-6666-666666666666",
    email: EMAIL,
    organizationName: "Northwind",
    roleName: "Member",
    message: "Account created and invitation accepted. Please sign in.",
    organizationId: ORGANIZATION_ID,
    applicationRoleOutcome: "Applied",
    application: { code: "CRM", name: "Customer Desk" },
    launchUrl: LAUNCH,
  }

  async function register(user: ReturnType<typeof userEvent.setup>) {
    await user.type(await screen.findByLabelText("First name"), "Rae")
    await user.type(screen.getByLabelText("Last name"), "Rep")
    await user.type(screen.getByLabelText("Password"), PASSWORD)
    await user.type(screen.getByLabelText("Confirm password"), PASSWORD)
    await user.click(
      screen.getByRole("button", { name: "Create account & join" })
    )
  }

  beforeEach(() => {
    mocks.post.mockImplementation((path: string) =>
      path === "/api/v1/Invitations/register" ? ok(registered) : ok(accepted())
    )
  })

  it("registers, signs in with the password just typed, then enters the application", async () => {
    const order: string[] = []
    mocks.post.mockImplementation((path: string) => {
      order.push(path)
      return ok(registered)
    })
    mocks.login.mockImplementation(async (...args: unknown[]) => {
      order.push(`login:${args[0]}:${args[1]}`)
      return { status: "authenticated" }
    })
    const user = userEvent.setup()
    renderPage(preview({ userExists: false }))

    await register(user)

    await waitFor(() => expect(assign).toHaveBeenCalledWith(LAUNCH))
    expect(order).toEqual([
      "/api/v1/Invitations/register",
      `login:${EMAIL}:${PASSWORD}`,
    ])
  })

  // OI-357: passkeys run and this browser has WebAuthn, so only the word keeps the offer away.
  it.each([
    ["opens the application at once after the account's first sign-in", true],
    ["offers a passkey first after a sign-in the server did not call the first", undefined],
  ])("%s", async (_, firstSignIn) => {
    vi.stubGlobal("PublicKeyCredential", function PublicKeyCredential() {})
    mocks.signInOptions = {
      codeSignInOffered: false,
      primaryMethod: "password",
      selfRegistrationOpen: true,
      passwordAtSignUp: true,
      nameAtSignUp: true,
      passkeySignInOffered: true,
    }
    mocks.post.mockImplementation(() => ok(registered))
    mocks.login.mockResolvedValue({ status: "authenticated", firstSignIn })
    const user = userEvent.setup()
    renderPage(preview({ userExists: false }))

    await register(user)

    if (firstSignIn) {
      await waitFor(() => expect(assign).toHaveBeenCalledWith(LAUNCH))
    } else {
      expect(await screen.findByTestId("landing")).toHaveTextContent("/passkey/offer|")
      expect(assign).not.toHaveBeenCalled()
    }
  })

  it("lands on the organization when the server gives no launch address", async () => {
    mocks.post.mockImplementation(() => ok({ ...registered, launchUrl: null }))
    mocks.login.mockResolvedValue({
      status: "authenticated",
    })
    const user = userEvent.setup()
    renderPage(preview({ userExists: false }))

    await register(user)

    expect(await screen.findByTestId("landing")).toHaveTextContent(
      `/organizations/${ORGANIZATION_ID}|`
    )
    expect(assign).not.toHaveBeenCalled()
  })

  it("sends the person to sign in, towards the organization, when the sign-in fails", async () => {
    mocks.login.mockRejectedValue({ status: 429 })
    const user = userEvent.setup()
    renderPage(preview({ userExists: false }))

    await register(user)

    const landing = await screen.findByTestId("landing")
    expect(landing).toHaveTextContent("/login|")
    expect(landing).toHaveTextContent(`"email":"${EMAIL}"`)
    expect(landing).toHaveTextContent(
      `"from":"/organizations/${ORGANIZATION_ID}"`
    )
    expect(assign).not.toHaveBeenCalled()
  })

  it("does not sign in when the registration is refused", async () => {
    mocks.post.mockImplementation(() =>
      Promise.resolve({
        error: { status: 409, code: "User.DuplicateEmail" },
        response: new Response(null, { status: 409 }),
      })
    )
    const user = userEvent.setup()
    renderPage(preview({ userExists: false }))

    await register(user)

    await waitFor(() => expect(mocks.post).toHaveBeenCalledTimes(1))
    expect(mocks.login).not.toHaveBeenCalled()
    expect(assign).not.toHaveBeenCalled()
  })

  it("is told when the application role was dropped, then lands on the organization", async () => {
    mocks.post.mockImplementation(() =>
      ok({ ...registered, applicationRoleOutcome: "Dropped", launchUrl: null })
    )
    mocks.login.mockResolvedValue({
      status: "authenticated",
    })
    const user = userEvent.setup()
    renderPage(preview({ userExists: false }))

    await register(user)

    expect(await screen.findByTestId("landing")).toHaveTextContent(
      `/organizations/${ORGANIZATION_ID}|`
    )
    expect(mocks.warning).toHaveBeenCalledWith(
      expect.stringContaining(
        "You joined Northwind. The Customer Desk role was not given to you"
      ),
      expect.anything()
    )
    expect(assign).not.toHaveBeenCalled()
  })

  it("is not warned when the role was applied", async () => {
    mocks.login.mockResolvedValue({
      status: "authenticated",
    })
    const user = userEvent.setup()
    renderPage(preview({ userExists: false }))

    await register(user)

    await waitFor(() => expect(assign).toHaveBeenCalledWith(LAUNCH))
    expect(mocks.warning).not.toHaveBeenCalled()
  })

  it("signs in with the token made for a sign-in (S13)", async () => {
    bot.token = "bot-token"
    mocks.login.mockResolvedValue({ status: "authenticated" })
    const user = userEvent.setup()
    renderPage(preview({ userExists: false }))

    await register(user)

    await waitFor(() => expect(assign).toHaveBeenCalledWith(LAUNCH))
    expect(bot.prepared).toEqual(["login"])
    expect(mocks.login).toHaveBeenCalledWith(EMAIL, PASSWORD, undefined, "bot-token")
    expect(bot.spent).toBe(1)
  })

  it("creates no account while the check holds the sign-in after it (S13)", async () => {
    bot.hold = true
    const user = userEvent.setup()
    renderPage(preview({ userExists: false }))

    await register(user)

    await waitFor(() => expect(bot.prepared).toEqual(["login"]))
    expect(mocks.post).not.toHaveBeenCalled()
    expect(mocks.login).not.toHaveBeenCalled()
  })

  it("has the widget make a fresh token when the registration is refused (S13)", async () => {
    // The sign-in the token was taken for never goes out; the next submit
    // must not wait for a token that is already made and lost.
    bot.token = "bot-token"
    mocks.post.mockImplementation(() =>
      Promise.resolve({
        error: { status: 409, code: "User.DuplicateEmail" },
        response: new Response(null, { status: 409 }),
      })
    )
    const user = userEvent.setup()
    renderPage(preview({ userExists: false }))

    await register(user)

    await waitFor(() => expect(bot.spent).toBe(1))
    expect(mocks.login).not.toHaveBeenCalled()
  })
})

describe("(d) a new account under the sign-up switches (OI-215)", () => {
  const OPTIONS = {
    codeSignInOffered: true,
    primaryMethod: "code" as const,
    selfRegistrationOpen: true,
    passwordAtSignUp: false,
    nameAtSignUp: true,
  }
  const registered = {
    userId: "66666666-6666-6666-6666-666666666666",
    email: EMAIL,
    organizationName: "Northwind",
    roleName: "Member",
    organizationId: ORGANIZATION_ID,
    applicationRoleOutcome: "Applied",
    application: { code: "CRM", name: "Customer Desk" },
    launchUrl: LAUNCH,
  }

  beforeEach(() => {
    mocks.post.mockImplementation((path: string) =>
      path === "/api/v1/Invitations/register"
        ? ok(registered)
        : path === "/api/v1/Auth/email-code/start"
          ? ok({
              pendingId: "handle-1",
              maskedEmail: "r***@example.com",
              expiresAt: "2099-12-01T00:10:00Z",
            })
          : ok(accepted())
    )
  })

  it("asks no password, registers without one, and sends a sign-in code to the invited address", async () => {
    mocks.signInOptions = OPTIONS
    const user = userEvent.setup()
    renderPage(preview({ userExists: false }))

    await user.type(await screen.findByLabelText("First name"), "Rae")
    await user.type(screen.getByLabelText("Last name"), "Rep")
    expect(screen.queryByLabelText("Password")).toBeNull()
    expect(screen.queryByLabelText("Confirm password")).toBeNull()
    await user.click(screen.getByRole("button", { name: "Create account & join" }))

    expect(
      await screen.findByRole("heading", { name: "Check your email" })
    ).toBeInTheDocument()
    const calls = mocks.post.mock.calls.map(([path, init]) => [
      path,
      (init as { body?: unknown } | undefined)?.body,
    ])
    expect(calls).toEqual([
      [
        "/api/v1/Invitations/register",
        { token: TOKEN, password: null, firstName: "Rae", lastName: "Rep" },
      ],
      [
        "/api/v1/Auth/email-code/start",
        { email: EMAIL, preferredLanguage: "en" },
      ],
    ])
    expect(mocks.login).not.toHaveBeenCalled()
  })

  it("asks nothing at all when neither switch asks", async () => {
    mocks.signInOptions = { ...OPTIONS, nameAtSignUp: false }
    const user = userEvent.setup()
    renderPage(preview({ userExists: false }))

    await user.click(
      await screen.findByRole("button", { name: "Create account & join" })
    )

    await waitFor(() =>
      expect(mocks.post).toHaveBeenCalledWith(
        "/api/v1/Invitations/register",
        expect.objectContaining({
          body: {
            token: TOKEN,
            password: null,
            firstName: null,
            lastName: null,
          },
        })
      )
    )
    expect(screen.queryByLabelText("First name")).toBeNull()
  })

  it("asks for everything while the options are not known", async () => {
    renderPage(preview({ userExists: false }))

    expect(await screen.findByLabelText("First name")).toBeInTheDocument()
    expect(screen.getByLabelText("Password")).toBeInTheDocument()
  })

  it("sends the code with the token made for a code start (S13)", async () => {
    bot.token = "bot-token"
    mocks.signInOptions = OPTIONS
    const user = userEvent.setup()
    renderPage(preview({ userExists: false }))

    await user.type(await screen.findByLabelText("First name"), "Rae")
    await user.type(screen.getByLabelText("Last name"), "Rep")
    await user.click(screen.getByRole("button", { name: "Create account & join" }))

    expect(await screen.findByRole("heading", { name: "Check your email" })).toBeInTheDocument()
    expect(bot.prepared).toEqual(["email-code"])
    expect(mocks.post).toHaveBeenCalledWith("/api/v1/Auth/email-code/start", {
      body: { email: EMAIL, preferredLanguage: "en", botToken: "bot-token" },
    })
    expect(bot.spent).toBe(1)
  })
})

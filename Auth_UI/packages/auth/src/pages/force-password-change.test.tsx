import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import {
  MemoryRouter,
  Route,
  Routes,
  useLocation,
  type InitialEntry,
} from "react-router-dom"
import { toast } from "sonner"
import { afterEach, beforeEach, describe, expect, it, onTestFinished, vi } from "vitest"

import "@authsystem/i18n"

/**
 * OI-318: the new password an account owes, between its sign-in and its session.
 * The completion rule is the real one, on the sign-in's side and on this page's,
 * so what is compared is where a person lands and what the browser keeps.
 */

const mocks = vi.hoisted(() => ({ signInWithNewPassword: vi.fn() }))

vi.mock("@authsystem/api/env", () => ({
  API_BASE_URL: "https://api.example.com",
}))
vi.mock("@authsystem/api/client", () => ({
  api: { GET: vi.fn(), POST: vi.fn() },
}))
vi.mock("@authsystem/api/password-policy", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@authsystem/api/password-policy")>()),
  usePasswordPolicy: () => ({ policy: undefined, isPending: false }),
}))
vi.mock("sonner", () => ({ toast: { error: vi.fn(), success: vi.fn() } }))
vi.mock("../auth-context", () => ({ useAuth: () => mocks }))
const deployment = vi.hoisted(() => ({
  options: null as { passkeySignInOffered: boolean } | null,
}))
vi.mock("@authsystem/ui/branding", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@authsystem/ui/branding")>()),
  useSignInOptions: () => deployment.options,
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
    <main>
      <h1>{title}</h1>
      {children}
      <footer>{footer}</footer>
    </main>
  ),
}))

import { setAccessToken } from "@authsystem/api/token-store"

import type { SignInOutcome } from "../auth-context"
import { useLoginCompletion, type CompletionOptions } from "../login-completion"
import {
  readRememberedAccounts,
  type RememberedAccount,
} from "../remembered-accounts"
import { SIGN_IN_MARKER_KEY } from "../sign-in-marker"
import { ForcePasswordChangePage } from "./force-password-change"

const HANDLE = "c".repeat(64)
const RESUME = `https://api.example.com/api/v1/auth/authorize/resume?client_id=app&auth_request=${HANDLE}`
const PENDING = `?client_id=app&auth_request=${HANDLE}`
const HELD: SignInOutcome = {
  status: "passwordChangeRequired",
  ticket: "ticket-1",
}
const SIGNED_IN: SignInOutcome = { status: "authenticated" }

const assign = vi.fn()
const replace = vi.fn()

function accessToken(): string {
  const payload = Buffer.from(
    JSON.stringify({
      sub: "user-1",
      sid: "session-1",
      email: "jane@one.example",
      name: "Jane Doe",
    })
  ).toString("base64url")
  return `header.${payload}.signature`
}

function Landing() {
  const { pathname, search, state } = useLocation()
  return (
    <div data-testid="landing">
      {JSON.stringify({ at: pathname + search, state: state ?? null })}
    </div>
  )
}

function landing(): { at: string; state: unknown } {
  return JSON.parse(screen.getByTestId("landing").textContent ?? "") as {
    at: string
    state: unknown
  }
}

/** A sign-in page whose sign-in ends with `outcome`. */
function SignIn({
  outcome,
  options,
}: {
  outcome: SignInOutcome
  options?: CompletionOptions
}) {
  const { complete } = useLoginCompletion()
  return (
    <button
      onClick={() => {
        if (outcome.status === "authenticated") setAccessToken(accessToken())
        complete(outcome, options)
      }}
    >
      sign in
    </button>
  )
}

function renderFlow(
  entry: InitialEntry,
  outcome: SignInOutcome = HELD,
  options?: CompletionOptions
) {
  return render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={[entry]}>
        <Routes>
          <Route
            path="/login"
            element={
              entry === "/force-password-change" ||
              (typeof entry === "object" &&
                entry.pathname === "/force-password-change") ? (
                <Landing />
              ) : (
                <SignIn outcome={outcome} options={options} />
              )
            }
          />
          <Route
            path="/force-password-change"
            element={<ForcePasswordChangePage />}
          />
          <Route path="*" element={<Landing />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  )
}

/** The page as the completion rule opens it. */
function pageEntry(state: Record<string, unknown> = {}): InitialEntry {
  return {
    pathname: "/force-password-change",
    state: {
      from: "/",
      returnTo: null,
      reason: null,
      heldSignIn: {
        ticket: "ticket-1",
        proof: null,
        signedInWithPasskey: false,
      },
      ...state,
    },
  }
}

async function choose(password = "NewPass1!") {
  const user = userEvent.setup()
  await user.clear(screen.getByLabelText("New password"))
  await user.type(screen.getByLabelText("New password"), password)
  await user.clear(screen.getByLabelText("Confirm password"))
  await user.type(screen.getByLabelText("Confirm password"), password)
  await user.click(screen.getByRole("button", { name: "Change password" }))
}

const refusal = (status: number, code: string) => ({
  status,
  code,
  detail: `refused: ${code}`,
})

beforeEach(() => {
  mocks.signInWithNewPassword.mockReset().mockImplementation(async () => {
    setAccessToken(accessToken())
    return SIGNED_IN
  })
  vi.mocked(toast.error).mockClear()
  vi.mocked(toast.success).mockClear()
  assign.mockReset()
  replace.mockReset()
  window.localStorage.clear()
  window.sessionStorage.clear()
  setAccessToken(null)
  vi.stubGlobal("location", {
    assign,
    replace,
    href: "https://accounts.example.com/login",
    origin: "https://accounts.example.com",
  })
})

afterEach(() => {
  vi.unstubAllGlobals()
})

describe("ForcePasswordChangePage", () => {
  it("asks for the new password and its confirmation, and nothing else", () => {
    renderFlow(pageEntry())

    expect(
      screen.getByRole("heading", { name: "Update your password" })
    ).toBeInTheDocument()
    expect(
      [...document.querySelectorAll("input")].map((input) => input.name)
    ).toEqual(["newPassword", "confirmNewPassword"])
  })

  it("sends the ticket with both, says so and goes on", async () => {
    renderFlow(pageEntry({ from: "/profile" }))

    await choose()

    await waitFor(() => expect(landing().at).toBe("/profile"))
    expect(mocks.signInWithNewPassword.mock.calls).toEqual([
      ["ticket-1", "NewPass1!", "NewPass1!"],
    ])
    expect(toast.success).toHaveBeenCalledTimes(1)
  })

  // OI-357: an account an administrator created ends its first sign-in here. Deliberate break,
  // verified red: the outcome handed on without the server's word.
  it.each([
    ["with no offer of a passkey after the account's first sign-in", true, "/profile"],
    ["to the offer of a passkey after any other", undefined, "/passkey/offer"],
  ] as const)("goes on %s", async (_, firstSignIn, at) => {
    vi.stubGlobal("PublicKeyCredential", function PublicKeyCredential() {})
    deployment.options = { passkeySignInOffered: true }
    onTestFinished(() => void (deployment.options = null))
    mocks.signInWithNewPassword.mockResolvedValue({ ...SIGNED_IN, firstSignIn })
    renderFlow(pageEntry({ from: "/profile" }))

    await choose()

    await waitFor(() => expect(landing().at).toBe(at))
  })

  // Deliberate break, verified red: the page left with `assign`, as the others are.
  it("is not one step back from the application it goes on to: its ticket is spent", async () => {
    renderFlow(pageEntry({ returnTo: RESUME }))

    await choose()

    await waitFor(() => expect(replace.mock.calls).toEqual([[RESUME]]))
    expect(assign).not.toHaveBeenCalled()
  })

  it("keeps a refused password on the page, under its field, and takes another", async () => {
    mocks.signInWithNewPassword.mockRejectedValueOnce(
      refusal(400, "User.PasswordRecentlyUsed")
    )
    renderFlow(pageEntry())

    await choose("OldPass1!")

    const field = screen.getByLabelText("New password")
    await waitFor(() => expect(field).toHaveAttribute("aria-invalid", "true"))
    expect(toast.error).not.toHaveBeenCalled()

    await choose("NewPass1!")

    await waitFor(() => expect(landing().at).toBe("/"))
    // The same ticket: a refused password does not spend it.
    expect(
      mocks.signInWithNewPassword.mock.calls.map(([ticket]) => ticket)
    ).toEqual(["ticket-1", "ticket-1"])
  })

  it("says any other failure in a toast, and stays", async () => {
    mocks.signInWithNewPassword.mockRejectedValue(
      refusal(403, "User.AccountDeactivated")
    )
    renderFlow(pageEntry())

    await choose()

    await waitFor(() => expect(toast.error).toHaveBeenCalledTimes(1))
    expect(screen.getByLabelText("New password")).toBeInTheDocument()
  })

  describe("leads to the sign-in page with the pending request", () => {
    const pending = {
      from: "/profile",
      returnTo: RESUME,
      reason: { reason: "mfa_enroll", method: "code" },
    }
    const signIn = "/login" + PENDING + "&reason=mfa_enroll&method=code"

    it("when its ticket has ended, with the sentence for it", async () => {
      mocks.signInWithNewPassword.mockRejectedValue(
        refusal(400, "Auth.SessionExpired")
      )
      renderFlow(pageEntry(pending))

      await choose()

      await waitFor(() =>
        expect(landing()).toEqual({ at: signIn, state: null })
      )
      expect(vi.mocked(toast.error).mock.calls).toEqual([
        ["refused: Auth.SessionExpired"],
      ])
      expect(toast.success).not.toHaveBeenCalled()
    })

    it.each([
      ["no ticket", { ...pending, heldSignIn: undefined }],
      ["an empty one", { ...pending, heldSignIn: { ticket: "" } }],
      ["one that is no text", { ...pending, heldSignIn: { ticket: {} } }],
    ])("with %s", (_, state) => {
      renderFlow(pageEntry(state))

      expect(landing()).toEqual({ at: signIn, state: null })
    })

    it("from the way out under the form, without the place the held sign-in was going", async () => {
      renderFlow(pageEntry(pending))

      await userEvent.setup().click(
        within(screen.getByRole("contentinfo")).getByRole("link", {
          name: "Back to sign in",
        })
      )

      expect(landing()).toEqual({ at: signIn, state: null })
      expect(mocks.signInWithNewPassword).not.toHaveBeenCalled()
    })
  })

  it("a typed address leads to the sign-in page", () => {
    renderFlow("/force-password-change")

    expect(landing()).toEqual({ at: "/login", state: null })
  })
})

/**
 * The same sign-in twice, once with the page on its way and once without: the
 * person ends in the same place, with the same account list and the same marker
 * for the application.
 */
describe("the sign-in the page held ends as it would have without it", () => {
  interface End {
    accounts: RememberedAccount[]
    marker: unknown
    resumed: unknown[][]
    landed: unknown
  }

  function end(): End {
    const marker = JSON.parse(
      window.sessionStorage.getItem(SIGN_IN_MARKER_KEY) ?? "null"
    ) as Record<string, unknown> | null
    return {
      accounts: readRememberedAccounts(),
      marker: marker && { ...marker, at: "any" },
      resumed: [...assign.mock.calls, ...replace.mock.calls],
      landed: screen.queryByTestId("landing") ? landing() : null,
    }
  }

  async function run(
    entry: InitialEntry,
    outcome: SignInOutcome,
    options?: CompletionOptions
  ): Promise<End> {
    const view = renderFlow(entry, outcome, options)
    await userEvent
      .setup()
      .click(screen.getByRole("button", { name: "sign in" }))
    if (outcome === HELD) {
      expect(readRememberedAccounts()).toEqual([])
      await choose()
      await waitFor(() => expect(toast.success).toHaveBeenCalled())
    }
    const result = structuredClone(end())
    view.unmount()
    window.localStorage.clear()
    window.sessionStorage.clear()
    assign.mockClear()
    replace.mockClear()
    setAccessToken(null)
    return result
  }

  it.each<[string, InitialEntry, CompletionOptions | undefined]>([
    [
      "a password, at an application's request",
      "/login" + PENDING,
      { proof: "password" },
    ],
    [
      "a code, at an application's request",
      "/login" + PENDING,
      { proof: "code" },
    ],
    [
      "a provider, at an application's request",
      "/login" + PENDING,
      { proof: "external" },
    ],
    [
      "a passkey, at an application's request",
      "/login" + PENDING,
      { signedInWithPasskey: true },
    ],
    [
      "a password, at an application that asks for a second factor",
      "/login" + PENDING + "&reason=mfa_enroll&method=code",
      { proof: "password" },
    ],
    [
      "a password, from a page of ours",
      {
        pathname: "/login",
        state: {
          from: { pathname: "/profile", search: "?tab=security", hash: "#x" },
        },
      },
      { proof: "password" },
    ],
    [
      "a password, with a landing page of its own",
      "/login",
      { proof: "password", from: "/organizations/one" },
    ],
    ["a second step that names no proof", "/login" + PENDING, undefined],
  ])("%s", async (_, entry, options) => {
    const without = await run(entry, SIGNED_IN, options)
    const withIt = await run(entry, HELD, options)

    expect(without.resumed.length + (without.landed ? 1 : 0)).toBe(1)
    expect(withIt).toEqual(without)
  })
})

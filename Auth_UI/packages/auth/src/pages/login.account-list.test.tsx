import type * as React from "react"
import { act, render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { MemoryRouter, Route, Routes, useLocation, useNavigate } from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import type { SignInOptions } from "@authsystem/ui/branding"

/**
 * The sign-in page's "Pick an account" list (owner, 2026-11-22, reversing
 * D-215-4; Q1 (a), Q2 (a)). With accounts remembered on this browser, the first
 * step lists them in place of the address field; a row is that address and
 * "Continue": the passkey question while passkeys may run, else the password
 * step with the address chip, or the code. "Use a different account" shows the
 * field as a step of the history, which Back leaves for the list. The address
 * chip goes back to where the address was chosen: the list, for a typed address
 * too (owner, 2026-11-23). A row's "⋯" menu removes it locally.
 */

const mocks = vi.hoisted(() => ({
  post: vi.fn(),
  login: vi.fn(),
  loginWithPasskey: vi.fn(),
  complete: vi.fn(),
  challenge: vi.fn(),
  loadWebAuthn: vi.fn(),
  startAuthentication: vi.fn(),
  flowProps: [] as Array<Record<string, unknown>>,
  signOutUnfinished: false,
  branding: {
    staySignedInOffered: true as boolean | null,
    signInOptions: undefined as SignInOptions | null | undefined,
  },
}))

vi.mock("@authsystem/auth/bot-defense/bot-check", () => ({
  useBotCheck: () => ({ field: null, prepare: async () => ({ proceed: true }), spent: () => {} }),
}))
vi.mock("@authsystem/ui/branding", () => ({
  useBranding: () => ({ name: "AuthSystem", logoUrl: null, isPending: false, ...mocks.branding }),
}))
vi.mock("@authsystem/api/env", () => ({ API_BASE_URL: "https://api.example.com" }))
vi.mock("@authsystem/api/client", () => ({
  api: { POST: (...args: unknown[]) => mocks.post(...args) },
}))
vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({
    login: mocks.login,
    loginWithPasskey: mocks.loginWithPasskey,
    signOutUnfinished: mocks.signOutUnfinished,
  }),
}))
vi.mock("../login-completion", () => ({
  useLoginCompletion: () => ({
    returnTo: null,
    reason: null,
    complete: mocks.complete,
    challenge: mocks.challenge,
    interstitial: vi.fn(),
  }),
}))
vi.mock("../flow-branding", () => ({
  useFlowBranding: () => ({
    appBranding: null,
    layout: { appName: null, appLogoUrl: null, appLogoUrlDark: null, securedBy: null },
  }),
}))
vi.mock("../passkey/webauthn", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../passkey/webauthn")>()),
  loadWebAuthn: mocks.loadWebAuthn,
}))
vi.mock("react-i18next", () => ({
  useTranslation: () => ({
    t: (key: string, values?: { account?: string }) =>
      values?.account ? `${key} ${values.account}` : key,
    i18n: { language: "en" },
  }),
  initReactI18next: { type: "3rdParty", init: () => {} },
}))
vi.mock("sonner", () => ({ toast: { error: vi.fn(), success: vi.fn() } }))
vi.mock("@authsystem/ui/auth-layout", () => ({
  AuthLayout: ({ title, children }: { title: string; children: React.ReactNode }) => (
    <div>
      <h1>{title}</h1>
      {children}
    </div>
  ),
}))
vi.mock("./email-code-flow", () => ({
  EmailCodeFlow: (props: Record<string, unknown>) => {
    mocks.flowProps.push(props)
    return <p>code flow</p>
  },
}))

import { REMEMBERED_ACCOUNTS_KEY } from "../remembered-accounts"
import { LoginPage } from "./login"

const OPTIONS_PATH = "/api/v1/auth/passkeys/assertion/options"
const LOOKUP_PATH = "/api/v1/auth/passkeys/lookup"
const CODE_START_PATH = "/api/v1/Auth/email-code/start"

const ADA = { id: "id-ada", email: "ada@example.com", name: "Ada Lovelace" }
const GRACE = { id: "id-grace", email: "grace@example.com", name: null }

const PASSWORD_ONLY: SignInOptions = {
  codeSignInOffered: false,
  passkeySignInOffered: false,
  primaryMethod: "password",
  selfRegistrationOpen: false,
  passwordAtSignUp: true,
  nameAtSignUp: true,
}
const CODE_FIRST: SignInOptions = { ...PASSWORD_ONLY, codeSignInOffered: true, primaryMethod: "code" }
const PASSKEYS_PASSWORD: SignInOptions = { ...PASSWORD_ONLY, passkeySignInOffered: true }

function response(status: number) {
  return { status, headers: new Headers() } as unknown as Response
}

/** Passkeys run, if the options say so; the lookup answers `passkey` for Ada only. */
function installServer() {
  mocks.post.mockImplementation(async (path: string, init?: { body?: { email?: string } }) => {
    if (path === OPTIONS_PATH) {
      return {
        data: {
          options: { challenge: "c1", rpId: "localhost", allowCredentials: [] },
          expiresAt: new Date(Date.now() + 5 * 60_000).toISOString(),
        },
        response: response(200),
      }
    }
    if (path === LOOKUP_PATH) {
      return { data: { passkey: init?.body?.email === ADA.email }, response: response(200) }
    }
    if (path === CODE_START_PATH) {
      return {
        data: { pendingId: "p-1", maskedEmail: "g***@example.com", expiresAt: "2099-01-01T00:00:00Z" },
        response: new Response(null, { status: 200 }),
      }
    }
    return { data: undefined, error: { status: 404 }, response: response(404) }
  })
}

/** The paths the page posted, without the page-load options. */
function posted(): string[] {
  return mocks.post.mock.calls.map((call) => call[0] as string).filter((path) => path !== OPTIONS_PATH)
}

function remember(...accounts: Array<{ id: string; email: string; name: string | null }>) {
  window.localStorage.setItem(REMEMBERED_ACCOUNTS_KEY, JSON.stringify(accounts))
}

/** The router state of the entry on screen. */
function RouterState() {
  return <pre data-testid="router-state">{JSON.stringify(useLocation().state ?? null)}</pre>
}

/** The browser's own Back: one entry back in the history, outside the page. */
function BrowserBack() {
  const navigate = useNavigate()
  return (
    <button type="button" onClick={() => navigate(-1)}>
      browser back
    </button>
  )
}

function renderPage(state?: { email?: string; from?: string }) {
  return render(
    <MemoryRouter initialEntries={[{ pathname: "/login", state }]}>
      <Routes>
        <Route
          path="/login"
          element={
            <>
              <LoginPage />
              <RouterState />
              <BrowserBack />
            </>
          }
        />
      </Routes>
    </MemoryRouter>
  )
}

function routerState() {
  return JSON.parse(screen.getByTestId("router-state").textContent ?? "null") as unknown
}

function list() {
  return screen.getByRole("list", { name: "auth.accounts.listLabel" })
}

/** The row button of an account, named by what it shows first. */
function row(text: string) {
  return within(list()).getByRole("button", {
    name: new RegExp(`^${text.replace(/[.]/g, "\\.")}`),
  })
}

/** The note stands above everything else of the screen, and its title is never cut. */
function expectSignOutNoteFirst(container: HTMLElement) {
  const note = screen.getByTestId("sign-out-unfinished-note")
  expect(note).toHaveAttribute("role", "alert")
  expect(note).toHaveTextContent(
    "auth.signOutUnfinishedTitleauth.signOutUnfinishedBody"
  )
  expect(note.querySelector('[data-slot="alert-title"]')).not.toHaveClass(
    "line-clamp-1"
  )
  const group = container.querySelector('form [data-slot="field-group"]')
  expect(group?.firstElementChild).toBe(note)
}

beforeEach(() => {
  vi.stubGlobal("PublicKeyCredential", function PublicKeyCredential() {})
  mocks.post.mockReset()
  mocks.login.mockReset().mockResolvedValue({ status: "authenticated" })
  mocks.complete.mockReset()
  mocks.loadWebAuthn.mockReset().mockResolvedValue({
    startAuthentication: mocks.startAuthentication,
    browserSupportsWebAuthnAutofill: async () => false,
    WebAuthnAbortService: { cancelCeremony: vi.fn() },
  })
  mocks.startAuthentication.mockReset().mockRejectedValue(
    Object.assign(new Error("not allowed"), { name: "NotAllowedError" })
  )
  mocks.flowProps.length = 0
  mocks.signOutUnfinished = false
  mocks.branding.signInOptions = PASSWORD_ONLY
  window.localStorage.clear()
  window.sessionStorage.clear()
  installServer()
})

afterEach(() => {
  vi.unstubAllGlobals()
})

describe("the first step with remembered accounts", () => {
  it("lists them, newest first, in place of the address field and its button", async () => {
    remember(ADA, GRACE)
    renderPage()

    expect(screen.getByRole("heading", { name: "auth.accounts.pickTitle" })).toBeInTheDocument()
    const rows = within(list()).getAllByRole("listitem")
    expect(rows.map((item) => item.textContent)).toEqual([
      expect.stringContaining("Ada Lovelaceada@example.com"),
      expect.stringContaining("grace@example.com"),
    ])
    // An account without a name shows its address once.
    expect(rows[1].textContent?.match(/grace@example\.com/g)).toHaveLength(1)
    expect(screen.queryByLabelText("auth.email")).toBeNull()
    // Password mode shows the address and the password on one step: the
    // password waits here for the account pressed.
    expect(screen.queryByLabelText("auth.password")).toBeNull()
    expect(screen.queryByRole("button", { name: "auth.signIn" })).toBeNull()
    // Nothing is picked as the page opens (owner, 2026-12-19): no row takes the focus,
    // so none is outlined and no Enter goes on with an account nobody chose. Coming
    // back to the list from a later step still focuses its first row (below).
    await new Promise((resolve) => setTimeout(resolve, 50))
    expect(row("Ada Lovelace")).not.toHaveFocus()
    expect(document.activeElement).toBe(document.body)
  })

  it("comes after the note of an unfinished sign-out, in the list and in the form (OI-184)", () => {
    mocks.signOutUnfinished = true
    remember(GRACE)
    const shown = renderPage()
    expect(list()).toBeInTheDocument()
    expectSignOutNoteFirst(shown.container)
    shown.unmount()

    window.localStorage.clear()
    const form = renderPage()
    expect(screen.getByLabelText("auth.email")).toBeInTheDocument()
    expectSignOutNoteFirst(form.container)
    form.unmount()

    mocks.signOutUnfinished = false
    renderPage()
    expect(screen.queryByTestId("sign-out-unfinished-note")).toBeNull()
  })

  it("is the address field as before when none is remembered", () => {
    renderPage()

    expect(screen.queryByRole("list", { name: "auth.accounts.listLabel" })).toBeNull()
    expect(screen.getByLabelText("auth.email")).toBeInTheDocument()
    expect(screen.queryByRole("button", { name: "common.back" })).toBeNull()
  })

  it("is the address field when another screen handed the address over", () => {
    remember(ADA)
    renderPage({ email: "someone@example.com" })

    expect(screen.getByLabelText("auth.email")).toHaveValue("someone@example.com")
    expect(screen.queryByRole("list", { name: "auth.accounts.listLabel" })).toBeNull()
  })

  it("opens the empty address field as a step of the history on 'Use a different account', which Back leaves for the list", async () => {
    const user = userEvent.setup()
    remember(ADA)
    renderPage({ from: "/profile" })

    await user.click(screen.getByRole("button", { name: /auth\.useDifferentAccount/ }))

    const field = screen.getByLabelText("auth.email")
    expect(field).toHaveValue("")
    expect(field).toHaveFocus()
    expect(screen.getByRole("heading", { name: "auth.signInTitle" })).toBeInTheDocument()
    // The page's own buttons, as on the address field without a list, plus Back.
    expect(screen.getByRole("button", { name: "auth.signIn" })).toBeInTheDocument()
    // The router state the page arrived with rides along (where to land after).
    expect(JSON.parse(screen.getByTestId("router-state").textContent ?? "null")).toEqual({
      from: "/profile",
      addressField: true,
    })

    // Back goes one step back in the history: to the list, not off the page.
    await user.click(screen.getByRole("button", { name: "common.back" }))

    expect(row("Ada Lovelace")).toBeInTheDocument()
    expect(JSON.parse(screen.getByTestId("router-state").textContent ?? "null")).toEqual({
      from: "/profile",
    })
    expect(posted()).toEqual([])
  })
})

describe("a row pressed is that address and 'Continue'", () => {
  it("asks whether it has a passkey while passkeys may run, and opens the passkey screen on yes", async () => {
    mocks.branding.signInOptions = PASSKEYS_PASSWORD
    remember(ADA)
    renderPage()
    await waitFor(() => expect(mocks.post).toHaveBeenCalledWith(OPTIONS_PATH))

    await userEvent.setup().click(row("Ada Lovelace"))

    await screen.findByRole("heading", { name: "auth.passkey.screenTitle" })
    expect(mocks.post).toHaveBeenCalledWith(LOOKUP_PATH, expect.objectContaining({ body: { email: ADA.email } }))
    expect(screen.getByTestId("address-chip")).toHaveTextContent(ADA.email)
  })

  it("goes to the password step with the address chip on no, and signs in that address", async () => {
    const user = userEvent.setup()
    mocks.branding.signInOptions = PASSKEYS_PASSWORD
    remember(GRACE)
    renderPage()
    await waitFor(() => expect(mocks.post).toHaveBeenCalledWith(OPTIONS_PATH))

    await user.click(row("grace@example.com"))

    const password = await screen.findByLabelText("auth.password")
    expect(posted()).toEqual([LOOKUP_PATH])
    expect(screen.getByTestId("address-chip")).toHaveTextContent(GRACE.email)
    // The password manager's pair: the hidden username beside the chip (PR 171).
    expect(screen.getByTestId("address-chip-username")).toHaveValue(GRACE.email)

    await user.type(password, "pw")
    await user.click(screen.getByRole("button", { name: "auth.signIn" }))

    await waitFor(() =>
      expect(mocks.login).toHaveBeenCalledWith(GRACE.email, "pw", false, undefined)
    )
  })

  it("goes straight to the password step with the chip where passkeys do not run", async () => {
    remember(GRACE)
    renderPage()

    await userEvent.setup().click(row("grace@example.com"))

    expect(await screen.findByLabelText("auth.password")).toHaveFocus()
    expect(screen.getByTestId("address-chip")).toHaveTextContent(GRACE.email)
    expect(posted()).toEqual([])
  })

  it("sends the code to that address in code mode", async () => {
    mocks.branding.signInOptions = CODE_FIRST
    remember(GRACE)
    renderPage()

    await userEvent.setup().click(row("grace@example.com"))

    await screen.findByText("code flow")
    expect(mocks.post).toHaveBeenCalledWith(
      CODE_START_PATH,
      expect.objectContaining({ body: expect.objectContaining({ email: GRACE.email }) })
    )
  })

  it("asks once, and sends one code, for a second press while the first is on its way", async () => {
    const user = userEvent.setup()
    mocks.branding.signInOptions = { ...CODE_FIRST, passkeySignInOffered: true }
    remember(GRACE)
    renderPage()
    await waitFor(() => expect(mocks.post).toHaveBeenCalledWith(OPTIONS_PATH))
    // The question's answer is held until both presses are in.
    let answer: (value: unknown) => void = () => {}
    const answered = new Promise((resolve) => (answer = resolve))
    const server = mocks.post.getMockImplementation()!
    mocks.post.mockImplementation(async (path: string, init?: unknown) => {
      if (path === LOOKUP_PATH) {
        await answered
        return { data: { passkey: false }, response: response(200) }
      }
      return server(path, init)
    })

    await user.click(row("grace@example.com"))
    await user.click(row("grace@example.com"))
    answer(undefined)

    await screen.findByText("code flow")
    expect(posted()).toEqual([LOOKUP_PATH, CODE_START_PATH])
  })

})

describe("the address chip goes back to where the address was chosen (owner, 2026-11-23)", () => {
  /** "Use a different account", an address typed, and "Continue": the password step. */
  async function typeAnotherAddress(user: ReturnType<typeof userEvent.setup>) {
    mocks.branding.signInOptions = PASSKEYS_PASSWORD
    remember(ADA)
    renderPage({ from: "/profile" })
    await waitFor(() => expect(mocks.post).toHaveBeenCalledWith(OPTIONS_PATH))
    await user.click(screen.getByRole("button", { name: /auth\.useDifferentAccount/ }))
    await user.type(screen.getByLabelText("auth.email"), GRACE.email)
    await user.click(screen.getByRole("button", { name: "auth.continue" }))
    await user.type(await screen.findByLabelText("auth.password"), "pw")
  }

  it("shows Google's down chevron after the address, not a back arrow", async () => {
    remember(GRACE)
    renderPage()

    await userEvent.setup().click(row("grace@example.com"))

    const chip = await screen.findByTestId("address-chip")
    expect(chip.querySelector(".lucide-chevron-down")).not.toBeNull()
    expect(chip.querySelector(".lucide-arrow-left")).toBeNull()
    // Last in the chip, after the address: the end in either direction.
    expect(chip.lastElementChild).toHaveAttribute("data-icon", "inline-end")
    // It opens no menu, and says none.
    expect(chip).not.toHaveAttribute("aria-haspopup")
  })

  it("takes a row's address back to the list, whose 'Use a different account' opens the field empty", async () => {
    const user = userEvent.setup()
    remember(ADA, GRACE)
    renderPage()

    await user.click(row("grace@example.com"))
    await user.click(await screen.findByTestId("address-chip"))

    expect(row("Ada Lovelace")).toBeInTheDocument()
    expect(screen.queryByLabelText("auth.password")).toBeNull()

    // A listed account's address is never offered as a different account.
    await user.click(screen.getByRole("button", { name: /auth\.useDifferentAccount/ }))
    expect(screen.getByLabelText("auth.email")).toHaveValue("")
  })

  it("takes an address typed under 'Use a different account' back to the list, whose field then keeps it", async () => {
    const user = userEvent.setup()
    await typeAnotherAddress(user)

    await user.click(screen.getByTestId("address-chip"))

    // The list, on the history entry the page arrived on: the field's step is gone.
    await waitFor(() => expect(row("Ada Lovelace")).toHaveFocus())
    expect(screen.queryByLabelText("auth.password")).toBeNull()
    expect(routerState()).toEqual({ from: "/profile" })

    // The typed address waits in the field, to be corrected rather than typed again.
    await user.click(screen.getByRole("button", { name: /auth\.useDifferentAccount/ }))
    expect(screen.getByLabelText("auth.email")).toHaveValue(GRACE.email)

    // Its password did not wait with it.
    await user.click(screen.getByRole("button", { name: "auth.continue" }))
    expect(await screen.findByLabelText("auth.password")).toHaveValue("")
  })

  it("follows the browser's Back to the list from the step after a typed address", async () => {
    const user = userEvent.setup()
    await typeAnotherAddress(user)

    await user.click(screen.getByRole("button", { name: "browser back" }))

    expect(row("Ada Lovelace")).toBeInTheDocument()
    expect(screen.queryByTestId("address-chip")).toBeNull()
    expect(routerState()).toEqual({ from: "/profile" })
  })

  it("takes the code steps' way back to the list for a typed address too", async () => {
    const user = userEvent.setup()
    mocks.branding.signInOptions = CODE_FIRST
    remember(ADA)
    renderPage()
    await user.click(screen.getByRole("button", { name: /auth\.useDifferentAccount/ }))
    await user.type(screen.getByLabelText("auth.email"), GRACE.email)
    await user.click(screen.getByRole("button", { name: "auth.continueWithEmail" }))
    await screen.findByText("code flow")

    const flow = mocks.flowProps.at(-1) as { onChangeAddress: () => void }
    act(() => flow.onChangeAddress())

    expect(row("Ada Lovelace")).toBeInTheDocument()
    expect(routerState()).toBeNull()
  })

  it("goes back to the field with the address in it where no list was shown", async () => {
    const user = userEvent.setup()
    mocks.branding.signInOptions = PASSKEYS_PASSWORD
    renderPage()
    await waitFor(() => expect(mocks.post).toHaveBeenCalledWith(OPTIONS_PATH))
    await user.type(screen.getByLabelText("auth.email"), GRACE.email)
    await user.click(screen.getByRole("button", { name: "auth.continue" }))

    await user.click(await screen.findByTestId("address-chip"))

    expect(screen.getByLabelText("auth.email")).toHaveValue(GRACE.email)
    expect(screen.queryByRole("list", { name: "auth.accounts.listLabel" })).toBeNull()
  })
})

const PASSKEY_REQUIRED = {
  status: 403,
  code: "Auth.PasskeyRequired",
  detail: "This account signs in with its passkey.",
}

describe("leaving a passkey-only refusal for the list (REVIEW 185 F5)", () => {
  /**
   * "Use a different account", Ada's address (a passkey holder), the passkey
   * screen, "Try another way", the password, and the refusal: the only-way screen.
   */
  async function refusedOnTheOnlyWayScreen(user: ReturnType<typeof userEvent.setup>) {
    mocks.branding.signInOptions = PASSKEYS_PASSWORD
    remember(GRACE)
    renderPage()
    await waitFor(() => expect(mocks.post).toHaveBeenCalledWith(OPTIONS_PATH))
    await user.click(screen.getByRole("button", { name: /auth\.useDifferentAccount/ }))
    await user.type(screen.getByLabelText("auth.email"), ADA.email)
    await user.click(screen.getByRole("button", { name: "auth.continue" }))
    await screen.findByRole("heading", { name: "auth.passkey.screenTitle" })
    await user.click(screen.getByRole("button", { name: "auth.passkey.tryAnotherWay" }))
    await user.click(screen.getByRole("button", { name: "auth.signInWithPasswordInstead" }))
    await user.type(await screen.findByLabelText("auth.password"), "pw")
    mocks.login.mockRejectedValueOnce(PASSKEY_REQUIRED)
    await user.click(screen.getByRole("button", { name: "auth.signIn" }))
    expect(await screen.findByTestId("passkey-required-note")).toBeInTheDocument()
  }

  // Deliberate break, verified red (both): the render-time reset without
  // `setPasskeyNotice(null)` leaves the sentence and a leading passkey button on the list.
  it("the address chip: the list, without the refusal's sentence or a passkey button", async () => {
    const user = userEvent.setup()
    await refusedOnTheOnlyWayScreen(user)

    await user.click(screen.getByTestId("address-chip"))

    expect(row("grace@example.com")).toBeInTheDocument()
    expect(screen.queryByTestId("passkey-required-note")).toBeNull()
    expect(screen.queryByTestId("passkey-sign-in")).toBeNull()
  })

  it("the browser's Back: the same", async () => {
    const user = userEvent.setup()
    await refusedOnTheOnlyWayScreen(user)

    await user.click(screen.getByRole("button", { name: "browser back" }))

    expect(row("grace@example.com")).toBeInTheDocument()
    expect(screen.queryByTestId("passkey-required-note")).toBeNull()
    expect(screen.queryByTestId("passkey-sign-in")).toBeNull()
  })
})

// REVIEW 185 F6 (b), owner 2026-11-25 (P3 (b)). Deliberate break, verified red: the
// row press asking `chosen === "password"` alone sends Grace to her password step.
describe("a password chosen for one account holds for that account only", () => {
  it("a row pressed for another account after it reaches that account's passkey screen", async () => {
    const user = userEvent.setup()
    mocks.branding.signInOptions = PASSKEYS_PASSWORD
    // Both hold a passkey here.
    const answer = mocks.post.getMockImplementation()!
    mocks.post.mockImplementation(async (path: string, init?: { body?: { email?: string } }) =>
      path === LOOKUP_PATH ? { data: { passkey: true }, response: response(200) } : answer(path, init)
    )
    remember(ADA, GRACE)
    renderPage()
    await waitFor(() => expect(mocks.post).toHaveBeenCalledWith(OPTIONS_PATH))

    // The password, chosen for Ada on her passkey screen.
    await user.click(row("Ada Lovelace"))
    await screen.findByRole("heading", { name: "auth.passkey.screenTitle" })
    await user.click(screen.getByRole("button", { name: "auth.passkey.tryAnotherWay" }))
    await user.click(screen.getByRole("button", { name: "auth.signInWithPasswordInstead" }))
    await screen.findByLabelText("auth.password")

    // Back to the list, and Grace pressed.
    await user.click(screen.getByTestId("address-chip"))
    await user.click(row("grace@example.com"))

    await screen.findByRole("heading", { name: "auth.passkey.screenTitle" })
    expect(within(screen.getByTestId("address-chip")).getByText(GRACE.email)).toBeInTheDocument()
    expect(screen.queryByLabelText("auth.password")).toBeNull()
    expect(posted().filter((path) => path === LOOKUP_PATH)).toHaveLength(2)
  })

  // REVIEW-FIXES 185 R2-1. Deliberate break, verified red: the row press honouring a
  // choice made on the empty field (the ANY_ADDRESS condition dropped) sends Ada to
  // her password step with no lookup.
  it("a password chosen on the empty address field does not carry over to a row pressed after Back", async () => {
    const user = userEvent.setup()
    mocks.branding.signInOptions = { ...CODE_FIRST, passkeySignInOffered: true }
    remember(ADA)
    renderPage()
    await waitFor(() => expect(mocks.post).toHaveBeenCalledWith(OPTIONS_PATH))

    // The password, chosen on the field before any address.
    await user.click(screen.getByRole("button", { name: /auth\.useDifferentAccount/ }))
    await user.click(screen.getByRole("button", { name: "auth.signInWithPasswordInstead" }))
    expect(screen.getByLabelText("auth.password")).toBeInTheDocument()

    // Back to the list, and Ada (a passkey holder) pressed.
    await user.click(screen.getByRole("button", { name: "browser back" }))
    await user.click(row("Ada Lovelace"))

    await screen.findByRole("heading", { name: "auth.passkey.screenTitle" })
    expect(within(screen.getByTestId("address-chip")).getByText(ADA.email)).toBeInTheDocument()
    expect(screen.queryByLabelText("auth.password")).toBeNull()
    expect(posted().filter((path) => path === LOOKUP_PATH)).toHaveLength(1)
  })
})

describe("removing an account from the list", () => {
  async function remove(email: string) {
    const user = userEvent.setup()
    await user.click(screen.getByRole("button", { name: `auth.accounts.moreOptions ${email}` }))
    await user.click(await screen.findByRole("menuitem", { name: "auth.accounts.remove" }))
  }

  it("forgets it on this browser, sends nothing, and leaves the others", async () => {
    remember(ADA, GRACE)
    renderPage()

    await remove(ADA.email)

    await waitFor(() => expect(within(list()).getAllByRole("listitem")).toHaveLength(1))
    expect(row("grace@example.com")).toHaveFocus()
    expect(JSON.parse(window.localStorage.getItem(REMEMBERED_ACCOUNTS_KEY) ?? "[]")).toEqual([GRACE])
    expect(posted()).toEqual([])
  })

  it("shows the address field once the last one is gone", async () => {
    remember(GRACE)
    renderPage()

    await remove(GRACE.email)

    expect(await screen.findByLabelText("auth.email")).toHaveFocus()
    expect(window.localStorage.getItem(REMEMBERED_ACCOUNTS_KEY)).toBeNull()
    // Nothing to go back to: no Back, and no step added to the history.
    expect(screen.queryByRole("button", { name: "common.back" })).toBeNull()
    expect(screen.getByTestId("router-state")).toHaveTextContent("null")
  })
})

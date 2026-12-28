import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { cleanup, render, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import i18n, { loadLanguage, SUPPORTED_LANGUAGES } from "@authsystem/i18n"

/**
 * ADR 0010 on the accounts pages, in every language: a phone app's request
 * (`sign_in_only=true` beside it) can create no account and offers no external
 * provider, on any page of it, and an address without an account is told so with
 * nothing created. The same pages without the word are the control: they still
 * offer both. The pages and the completion rule are the real ones; the network
 * and the session are answered here.
 */

const { post, auth, options } = vi.hoisted(() => ({
  post: vi.fn(),
  auth: {
    status: "unauthenticated" as const,
    login: vi.fn(),
    loginWithPasskey: vi.fn(),
    signInWithEmailCode: vi.fn(),
    recoverWithEmailCode: vi.fn(),
    completeRegistration: vi.fn(),
    completeTwoFactor: vi.fn(),
    recoverAccount: vi.fn(),
  },
  options: {
    codeSignInOffered: true,
    passkeySignInOffered: false,
    primaryMethod: "code" as "code" | "password",
    selfRegistrationOpen: true,
    passwordAtSignUp: false,
    nameAtSignUp: true,
  },
}))

vi.mock("@authsystem/api/client", () => ({
  api: {
    GET: vi.fn(() => new Promise(() => {})),
    POST: (...args: unknown[]) => post(...args),
  },
}))
vi.mock("@authsystem/auth/auth-context", () => ({ useAuth: () => auth }))
vi.mock("@authsystem/auth/bot-defense/bot-check", () => ({
  useBotCheck: () => ({ field: null, prepare: async () => ({ proceed: true }), spent: () => {} }),
}))
vi.mock("@authsystem/auth/external/external-providers", () => ({
  ExternalProviders: () => <button type="button">provider</button>,
}))
vi.mock("@authsystem/ui/branding", () => ({
  useBranding: () => ({
    name: "AuthSystem",
    logoUrl: null,
    logoHeightPx: 60,
    isPending: false,
    staySignedInOffered: false,
    signInOptions: options,
  }),
  useSignInOptions: () => options,
  useApplicationTheme: () => {},
}))
vi.mock("@authsystem/ui/login-design/login-design-panel", () => ({ default: () => null }))
vi.mock("@authsystem/ui/common/language-toggle", () => ({ LanguageToggle: () => null }))
vi.mock("@authsystem/ui/common/theme-toggle", () => ({ ThemeToggle: () => null }))

import { ForgotPasswordPage } from "@authsystem/auth/pages/forgot-password"
import { getValidReturnTo } from "@authsystem/auth/return-to"
import { noteSignInOnly } from "@authsystem/auth/sign-in-only"

import { AccountRecoveryPage } from "../account-recovery"
import { AccountsLoginPage } from "./login"
import { RegisterPage } from "./register"
import { RegisterVerifyPage } from "./register-verify"
import { clearRegistrationFlow, savePendingRegistration } from "./registration-flow"
import { AccountsTwoFactorPage } from "./two-factor"

const EMAIL = "nobody@one.example"
const WORD = "&sign_in_only=true"
let request = 0

/** A new pending request, as the authorize endpoint sends the browser here. */
function arrival(withWord: boolean): string {
  request += 1
  return `?client_id=shop&auth_request=${request.toString(16).padStart(64, "0")}${withWord ? WORD : ""}`
}

function Where() {
  const location = useLocation()
  return <output data-testid="where">{location.pathname + location.search}</output>
}
const where = () => screen.getByTestId("where").textContent ?? ""

function open(path: string, search: string, state?: object) {
  // What main.tsx does with the address the tab arrives at.
  noteSignInOnly(getValidReturnTo(search), search)
  return render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={[{ pathname: path, search: state ? "" : search, state }]}>
        <Where />
        <Routes>
          <Route path="/login" element={<AccountsLoginPage />} />
          <Route path="/register" element={<RegisterPage />} />
          <Route path="/register/verify" element={<RegisterVerifyPage />} />
          <Route path="/forgot-password" element={<ForgotPasswordPage />} />
          <Route path="/two-factor" element={<AccountsTwoFactorPage />} />
          <Route path="/account-recovery" element={<AccountRecoveryPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  )
}

const t = (key: string, values?: Record<string, unknown>) => i18n.t(key, values) as string
const signUpLink = () =>
  screen.queryAllByRole("link").find((link) => link.getAttribute("href")?.startsWith("/register"))
const provider = () => screen.queryByRole("button", { name: "provider" })
const title = () => screen.getByRole("heading", { level: 1 }).textContent

/** The code was right, and the address has no account. */
function answerCompleteAccount(fields: { passwordRequired: boolean; nameRequired: boolean }) {
  post.mockImplementation(async (path: string) => {
    const data =
      path === "/api/v1/Auth/email-code/start"
        ? { pendingId: "pending-1", maskedEmail: "n***@one.example", expiresAt: new Date(Date.now() + 300_000).toISOString() }
        : path === "/api/v1/Auth/email-code/verify"
          ? { step: "completeAccount", ...fields }
          : undefined
    return data
      ? { data, response: new Response(null, { status: 200 }) }
      : { error: { status: 404, code: "x" }, response: new Response(null, { status: 404 }) }
  })
}

async function typeTheAddressAndTheCode() {
  const user = userEvent.setup()
  await user.type(screen.getByLabelText(t("auth.email")), EMAIL)
  await user.click(screen.getByRole("button", { name: t("auth.continueWithEmail") }))
  await user.type(await screen.findByLabelText(t("auth.verifyEmailCodeLabel")), "123456")
  return user
}

beforeEach(() => {
  options.primaryMethod = "code"
  window.localStorage.clear()
  window.sessionStorage.clear()
  clearRegistrationFlow()
  vi.clearAllMocks()
})
afterEach(async () => {
  cleanup()
  await i18n.changeLanguage("en")
})

describe.each(SUPPORTED_LANGUAGES.map(({ code }) => code))("a phone app's sign-in (%s)", (language) => {
  beforeEach(async () => {
    await loadLanguage(language)
    await i18n.changeLanguage(language)
  })

  it.each(["code", "password"] as const)("offers no account and no provider, %s first", (method) => {
    options.primaryMethod = method
    open("/login", arrival(true))

    expect(title()).toBe(t("auth.signInTitle"))
    expect(signUpLink()).toBeUndefined()
    expect(screen.queryByText(t("auth.noAccount"))).toBeNull()
    expect(provider()).toBeNull()
  })

  it.each([
    { passwordRequired: false, nameRequired: true },
    { passwordRequired: false, nameRequired: false },
  ])("tells an address without an account so, and creates none (%o)", async (fields) => {
    answerCompleteAccount(fields)
    open("/login", arrival(true))
    const user = await typeTheAddressAndTheCode()

    expect(await screen.findByText(t("auth.noAccountHere", { email: EMAIL }))).toBeVisible()
    expect(title()).toBe(t("auth.noAccountHereTitle"))
    expect(screen.queryByLabelText(t("auth.firstName"))).toBeNull()
    expect(auth.completeRegistration).not.toHaveBeenCalled()

    await user.click(screen.getByRole("button", { name: t("auth.useDifferentEmail") }))
    expect(screen.getByLabelText(t("auth.email"))).toHaveValue(EMAIL)
    expect(signUpLink()).toBeUndefined()
  })

  it("stays so after «forgot password» and back, for an address without an account too", async () => {
    options.primaryMethod = "password"
    answerCompleteAccount({ passwordRequired: false, nameRequired: true })
    const search = arrival(true)
    open("/login", search)
    const user = userEvent.setup()

    await user.click(screen.getByRole("link", { name: t("auth.forgotPassword") }))
    expect(where()).toBe("/forgot-password" + search)
    await user.click(screen.getByRole("link", { name: t("auth.backToSignIn") }))
    expect(where()).toBe("/login" + search)
    expect(title()).toBe(t("auth.signInTitle"))
    expect(signUpLink()).toBeUndefined()
    expect(provider()).toBeNull()

    await user.click(screen.getByRole("button", { name: t("auth.signInWithEmailCode") }))
    await typeTheAddressAndTheCode()
    expect(await screen.findByText(t("auth.noAccountHere", { email: EMAIL }))).toBeVisible()
    expect(auth.completeRegistration).not.toHaveBeenCalled()
  })
})

describe("a phone app's sign-in, on its other pages", () => {
  // The request rides in router state there: the address holds neither it nor the word.
  const RESUME = "/api/v1/auth/authorize/resume"

  it("the second step has no way to an account, and its way back keeps the word", () => {
    const search = arrival(true)
    const returnTo = getValidReturnTo(search)
    expect(returnTo).toContain(RESUME)
    open("/two-factor", search, { challengeToken: "challenge-1", returnTo })

    expect(where()).toBe("/two-factor")
    expect(signUpLink()).toBeUndefined()
    const back = screen.getAllByRole("link").map((link) => link.getAttribute("href"))
    expect(back).toContain("/login" + search)
  })

  it("a typed sign-up address finds the closed door, without a form or a provider", () => {
    const search = arrival(true)
    open("/register", search)

    expect(title()).toBe(t("auth.registerClosedTitle"))
    expect(screen.queryByLabelText(t("auth.email"))).toBeNull()
    expect(provider()).toBeNull()
    expect(screen.getByRole("link", { name: t("auth.signIn") })).toHaveAttribute("href", "/login" + search)
  })

  it("a code left from a sign-up creates nothing under the app's request", async () => {
    answerCompleteAccount({ passwordRequired: false, nameRequired: false })
    savePendingRegistration({
      pendingId: "pending-1",
      email: EMAIL,
      maskedEmail: "n***@one.example",
      expiresAt: new Date(Date.now() + 300_000).toISOString(),
    })
    open("/register/verify", arrival(true))
    await userEvent.setup().type(screen.getByLabelText(t("auth.verifyEmailCodeLabel")), "123456")

    expect(await screen.findByText(t("auth.noAccountHere", { email: EMAIL }))).toBeVisible()
    expect(auth.completeRegistration).not.toHaveBeenCalled()
  })
})

describe("an account waiting for deletion", () => {
  async function signInToIt(search: string) {
    options.primaryMethod = "password"
    auth.login.mockRejectedValue({ status: 403, code: "User.AccountPendingDeletion", detail: "waiting" })
    open("/login", search)
    const user = userEvent.setup()
    await user.type(screen.getByLabelText(t("auth.email")), EMAIL)
    await user.type(screen.getByLabelText(t("auth.password")), "Given-by-hand-7!")
    await user.click(screen.getByRole("button", { name: t("auth.signIn") }))
    await waitFor(() => expect(where()).toBe("/account-recovery"))
    return user
  }

  it("is restored from the app's sign-in without a provider, and the way back is that sign-in", async () => {
    const search = arrival(true)
    const user = await signInToIt(search)

    expect(provider()).toBeNull()
    await user.click(screen.getByRole("link", { name: t("auth.backToSignIn") }))
    expect(where()).toBe("/login" + search)
    expect(signUpLink()).toBeUndefined()
    expect(provider()).toBeNull()
  })

  it("is as before from any other sign-in", async () => {
    await signInToIt(arrival(false))

    expect(provider()).toBeVisible()
    expect(screen.getByRole("link", { name: t("auth.backToSignIn") })).toHaveAttribute("href", "/login")
  })
})

describe("the way out of a lost passkey, which leaves the request", () => {
  const lost = () => screen.queryByTestId("passkey-lost-link")

  it("is not offered in the app's sign-in, and is offered as before in any other", () => {
    open("/login", arrival(true).replace(WORD, `&reason=mfa_passkey&method=password${WORD}`))
    expect(screen.getByTestId("sign-in-reason")).toBeVisible()
    expect(lost()).toBeNull()
    cleanup()

    open("/login", arrival(false) + "&reason=mfa_passkey&method=password")
    expect(lost()).toHaveAttribute("href", "/login")
  })
})

describe("the same pages for any other request, as before", () => {
  it.each([
    ["a request without the word", () => arrival(false)],
    ["no request at all", () => ""],
  ])("%s: the account and the providers are offered", (_name, search) => {
    open("/login", arrival(true)).unmount() // An app's request in this tab before it changes nothing.

    options.primaryMethod = "password"
    const address = search()
    open("/login", address).unmount()
    open("/login", address)
    expect(signUpLink()).toHaveAttribute("href", "/register" + address)
    expect(provider()).toBeVisible()
    cleanup()

    options.primaryMethod = "code"
    open("/login", address)
    expect(title()).toBe(t("auth.signInOrCreateTitle"))
    expect(provider()).toBeVisible()
  })

  it("an address without an account goes on to create one", async () => {
    answerCompleteAccount({ passwordRequired: false, nameRequired: true })
    open("/login", arrival(false))
    await typeTheAddressAndTheCode()

    expect(await screen.findByLabelText(t("auth.firstName"))).toBeVisible()
    expect(title()).toBe(t("auth.completeAccountTitle"))
  })

  it("with nothing to ask, it is created at once", async () => {
    answerCompleteAccount({ passwordRequired: false, nameRequired: false })
    auth.completeRegistration.mockReturnValue(new Promise(() => {}))
    open("/login", arrival(false))
    await typeTheAddressAndTheCode()

    await waitFor(() => expect(auth.completeRegistration).toHaveBeenCalledTimes(1))
  })

  it("the second step and the sign-up page keep their links", () => {
    const search = arrival(false)
    open("/two-factor", search, { challengeToken: "challenge-1", returnTo: getValidReturnTo(search) })
    expect(signUpLink()).toHaveAttribute("href", "/register" + search)
    cleanup()

    open("/register", search)
    expect(title()).toBe(t("auth.registerTitle"))
    expect(screen.getByLabelText(t("auth.email"))).toBeVisible()
  })
})

import type * as React from "react"
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"
import type { SignInOptions } from "@authsystem/ui/branding"

import type { SignInReason } from "../sign-in-reason"

/**
 * S20 PR C on the sign-in page (PK15, IN 3 and IN 5), as OI-280 PR A changed it
 * (D-S20-10, D-S20-11, D-S20-15, D-S20-16): while passkeys may run here there is
 * no passkey button for every visitor; after the address and "Continue" the page
 * asks the server whether it has a passkey, and only the answer `passkey` leads
 * to the passkey screen, with "Try another way", and since OI-358 only for an
 * account this browser last signed in with a passkey, or where the passkey was
 * asked for. Every other answer is the next step as before. While passkeys do not run, the page is as it was.
 *
 * Deliberate breaks, each verified red: the code sent before the lookup answers;
 * an `await` before `startAuthentication` in the passkey screen's click; one item
 * of the list made conditional on the account; the hint defaulted to true.
 */

const mocks = vi.hoisted(() => ({
  post: vi.fn(),
  login: vi.fn(),
  loginWithPasskey: vi.fn(),
  complete: vi.fn(),
  challenge: vi.fn(),
  loadWebAuthn: vi.fn(),
  startAuthentication: vi.fn(),
  toastError: vi.fn(),
  toastSuccess: vi.fn(),
  flowProps: [] as Array<Record<string, unknown>>,
  signOutUnfinished: false,
  completion: { returnTo: null as string | null, reason: null as SignInReason | null },
  branding: {
    staySignedInOffered: true as boolean | null,
    signInOptions: undefined as SignInOptions | null | undefined,
  },
}))

// S13: the bot check is turnstile-widget.test.tsx's own. Here it is the shipped
// default, Off: no field, and every request goes out without a token.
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
    ...mocks.completion,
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
  useTranslation: () => ({ t: (key: string) => key, i18n: { language: "en" } }),
  initReactI18next: { type: "3rdParty", init: () => {} },
}))
vi.mock("sonner", () => ({
  toast: { error: mocks.toastError, success: mocks.toastSuccess },
}))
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

import { usePasskeyRequiredReporter } from "../passkey/passkey-required"
import type { PasskeyCeremony } from "../passkey/use-passkey-sign-in"
import { REMEMBERED_ACCOUNTS_KEY, type SignInWay } from "../remembered-accounts"
import {
  FULL_PROOF_KEY,
  isFullProofRequested,
  LAST_SIGN_IN_METHOD_KEY,
  requestPasskeySignIn,
} from "../sign-in-method"
import { LoginPage } from "./login"

const OPTIONS_PATH = "/api/v1/auth/passkeys/assertion/options"
const LOOKUP_PATH = "/api/v1/auth/passkeys/lookup"
const CODE_START_PATH = "/api/v1/Auth/email-code/start"
const PASSKEY = "auth.passkey.signIn"
const CREDENTIAL = { id: "cred-1", rawId: "cred-1", type: "public-key" }
const SIGNED_IN = { status: "authenticated" }
/** What the page hands the completion with a passkey sign-in, for it to say and to pass on. */
const BY_PASSKEY = { signedInWithPasskey: true, welcome: "auth.welcomeBack" }
const PASSKEY_REQUIRED = {
  status: 403,
  code: "Auth.PasskeyRequired",
  detail: "This account signs in with its passkey.",
}

const CODE_OPTIONS: SignInOptions = {
  codeSignInOffered: true,
  primaryMethod: "password",
  selfRegistrationOpen: false,
} as SignInOptions

/** Passkeys may run here (OI-280): the branding's hint, password first, no code. */
const PASSKEYS_PASSWORD_ONLY: SignInOptions = {
  codeSignInOffered: false,
  passkeySignInOffered: true,
  primaryMethod: "password",
  selfRegistrationOpen: false,
  passwordAtSignUp: true,
  nameAtSignUp: true,
}

const PASSKEYS_CODE_FIRST: SignInOptions = {
  ...PASSKEYS_PASSWORD_ONLY,
  codeSignInOffered: true,
  primaryMethod: "code",
}

const PASSKEYS_CODE_OFFERED_PASSWORD_FIRST: SignInOptions = {
  ...PASSKEYS_CODE_FIRST,
  primaryMethod: "password",
}

const HELPER = {
  startAuthentication: mocks.startAuthentication,
  browserSupportsWebAuthnAutofill: async () => false,
  WebAuthnAbortService: { cancelCeremony: vi.fn() },
}

function response(status: number) {
  return { status, headers: new Headers() } as unknown as Response
}

const OPTIONS_ANSWER = () => ({
  data: {
    options: { challenge: "c1", rpId: "localhost", allowCredentials: [] },
    expiresAt: new Date(Date.now() + 5 * 60_000).toISOString(),
  },
  error: undefined,
  response: response(200),
})

const CODE_STARTED = {
  data: {
    pendingId: "p-1",
    maskedEmail: "a***@example.com",
    expiresAt: "2099-09-10T10:05:00.000Z",
  },
  response: new Response(null, { status: 200 }),
}

function passkeysRun() {
  mocks.post.mockImplementation(async (path: string) =>
    path === OPTIONS_PATH
      ? OPTIONS_ANSWER()
      : { data: undefined, error: { status: 404 }, response: response(404) }
  )
}

function passkeysOff() {
  mocks.post.mockResolvedValue({ data: undefined, error: { status: 404 }, response: response(404) })
}

/**
 * Passkeys run here, and the lookup answers per address: `holders` have one. The
 * code start answers a pending code. Anything else answers 404.
 */
function serverWithLookup(
  answer: (email: string) => unknown = (email) => ({
    data: { passkey: email.startsWith("holder") },
    response: response(200),
  })
) {
  mocks.post.mockImplementation(
    async (path: string, init?: { body?: { email?: string } }) => {
      if (path === OPTIONS_PATH) return OPTIONS_ANSWER()
      if (path === LOOKUP_PATH) return answer(init?.body?.email ?? "")
      if (path === CODE_START_PATH) return CODE_STARTED
      return {
        data: undefined,
        error: { status: 404 },
        response: response(404),
      }
    }
  )
}

/** Passkeys run here and every address has one, but their options cannot be had. */
function optionsFail() {
  mocks.post.mockImplementation(async (path: string) =>
    path === LOOKUP_PATH
      ? { data: { passkey: true }, response: response(200) }
      : { error: { status: 500 }, response: response(500) }
  )
}

/** The paths the page posted, in order, without the page-load options. */
function posted(): string[] {
  return mocks.post.mock.calls
    .map((call) => call[0] as string)
    .filter((path) => path !== OPTIONS_PATH)
}

function Recovery() {
  const location = useLocation()
  const state = location.state as { message?: string } | null
  return <p data-testid="recovery">{state?.message}</p>
}

function renderPage({
  providers,
  recoveryPath,
  state,
}: { providers?: React.ReactNode; recoveryPath?: string; state?: unknown } = {}) {
  return render(
    <MemoryRouter initialEntries={[{ pathname: "/login", state }]}>
      <Routes>
        <Route path="/login" element={<LoginPage providers={providers} recoveryPath={recoveryPath} />} />
        <Route path="/account-recovery" element={<Recovery />} />
      </Routes>
    </MemoryRouter>
  )
}

async function passkeyButton() {
  return within(await screen.findByTestId("passkey-sign-in")).getByRole("button", {
    name: PASSKEY,
  })
}

/** The first screen has asked for the passkey options: the page knows whether passkeys run. */
async function optionsAsked() {
  await waitFor(() => expect(mocks.post).toHaveBeenCalledWith(OPTIONS_PATH))
}

function precedes(first: Element, second: Element) {
  return Boolean(first.compareDocumentPosition(second) & Node.DOCUMENT_POSITION_FOLLOWING)
}

async function signInWithPassword() {
  const user = userEvent.setup()
  await user.type(screen.getByLabelText("auth.email"), "admin@example.com")
  await user.type(screen.getByLabelText("auth.password"), "pw")
  await user.click(screen.getByRole("button", { name: "auth.signIn" }))
}

/** Accounts this browser last signed in with their passkey: it starts them with it (OI-358). */
function passkeyWorkedHereFor(...emails: string[]) {
  window.localStorage.setItem(
    REMEMBERED_ACCOUNTS_KEY,
    JSON.stringify(emails.map((email) => ({ id: email, email, name: null, ways: ["passkey"] })))
  )
}

/**
 * The address, then the first screen's button: "Continue", or "Continue with email" in
 * code mode. An account in the list is pressed there: the other door of the same rule.
 */
async function continueWith(email: string, button?: string) {
  const user = userEvent.setup()
  const listed = document.querySelector(`button[data-account="${email}"]`)
  if (listed) {
    await user.click(listed)
    return
  }
  await user.type(screen.getByLabelText("auth.email"), email)
  const name =
    button ??
    (screen.queryByRole("button", { name: "auth.continue" })
      ? "auth.continue"
      : "auth.continueWithEmail")
  await user.click(screen.getByRole("button", { name }))
}

/** What a browser that grants the window only to a click answers a window opened without one. */
function notAllowed() {
  return Object.assign(new Error("The request is not allowed by the user agent."), {
    name: "NotAllowedError",
  })
}

/**
 * The passkey screen for `email`, its options in hand. The screen opens the
 * browser's window by itself on arrival (OI-280 PR B, T-B14); here that window is
 * refused, as a browser that grants it only to a click refuses it, so the screen
 * is the one a person meets without the window, and the ceremony calls counted
 * afterwards are the button's alone. `autoOpens: false` for a screen that must not
 * open it.
 */
async function onPasskeyScreen(
  email = "holder@example.com",
  { autoOpens = true }: { autoOpens?: boolean } = {}
) {
  if (autoOpens) mocks.startAuthentication.mockRejectedValueOnce(notAllowed())
  await optionsAsked()
  await continueWith(email)
  await screen.findByRole("heading", { name: "auth.passkey.screenTitle" })
  const button = await passkeyButton()
  if (autoOpens) {
    await waitFor(() => expect(mocks.startAuthentication).toHaveBeenCalledTimes(1))
  }
  await waitFor(() => expect(button).toBeEnabled())
  mocks.startAuthentication.mockClear()
  return button
}

/** The other ways, in sight once the window ended without a sign-in (OI-358): their names, in order. */
async function otherWays(): Promise<string[]> {
  const list = await screen.findByTestId("other-ways")
  return [...list.querySelectorAll("button, a")].map(
    (item) => item.textContent ?? ""
  )
}

beforeEach(() => {
  vi.stubGlobal("PublicKeyCredential", function PublicKeyCredential() {})
  mocks.post.mockReset()
  mocks.login.mockReset()
  mocks.loginWithPasskey.mockReset()
  mocks.complete.mockReset()
  mocks.challenge.mockReset()
  mocks.toastError.mockReset()
  mocks.toastSuccess.mockReset()
  mocks.loadWebAuthn.mockReset().mockResolvedValue(HELPER)
  mocks.startAuthentication.mockReset().mockResolvedValue(CREDENTIAL)
  mocks.flowProps.length = 0
  mocks.signOutUnfinished = false
  mocks.completion.returnTo = null
  mocks.completion.reason = null
  mocks.branding.staySignedInOffered = true
  mocks.branding.signInOptions = undefined
  window.localStorage.clear()
  window.sessionStorage.clear()
})

afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllGlobals()
})

describe("the sign-in page while passkeys do not run", () => {
  it("is as before: no passkey control, and the address asks for a username only", async () => {
    passkeysOff()
    renderPage()

    await waitFor(() => expect(mocks.post).toHaveBeenCalledWith(OPTIONS_PATH))
    expect(screen.queryByTestId("passkey-sign-in")).not.toBeInTheDocument()
    expect(screen.getByLabelText("auth.email")).toHaveAttribute("autocomplete", "username")
    expect(screen.getByRole("button", { name: "auth.signIn" })).toHaveAttribute(
      "data-variant",
      "default"
    )
    expect(mocks.loadWebAuthn).not.toHaveBeenCalled()
  })

  // OI-280 (T-A13, V9): off means off, whatever the options answer.
  it("keeps the address and the password on one screen while the hint is false, and asks nothing about the address", async () => {
    passkeysRun()
    mocks.login.mockResolvedValue(SIGNED_IN)
    // The browser offers the address field's suggestion, which waits for the
    // person, as a browser's does.
    mocks.loadWebAuthn.mockResolvedValue({
      ...HELPER,
      browserSupportsWebAuthnAutofill: async () => true,
    })
    mocks.startAuthentication.mockImplementation(() => new Promise(() => {}))
    mocks.branding.signInOptions = {
      ...PASSKEYS_PASSWORD_ONLY,
      passkeySignInOffered: false,
    }
    renderPage()
    await optionsAsked()
    // Ready (REVIEW 159 F6): the options answered and the helper came, so the
    // address field offers the passkeys. A passkey button for every visitor
    // would be on the screen by now (the same render), so the absence checks
    // below can fail. Deliberate break, verified red: that button brought back
    // under a false hint.
    await waitFor(() =>
      expect(screen.getByLabelText("auth.email")).toHaveAttribute(
        "autocomplete",
        "username webauthn"
      )
    )

    expect(screen.getByLabelText("auth.password")).toBeInTheDocument()
    expect(
      screen.queryByRole("button", { name: "auth.continue" })
    ).not.toBeInTheDocument()
    expect(screen.queryByTestId("passkey-sign-in")).not.toBeInTheDocument()

    await signInWithPassword()

    await waitFor(() =>
      expect(mocks.complete).toHaveBeenCalledWith(SIGNED_IN, {
        proof: "password",
        welcome: "auth.welcomeBack",
      })
    )
    expect(posted()).toEqual([])
  })

  it("sends the code with no other request while the hint is false, in code mode", async () => {
    serverWithLookup()
    mocks.branding.signInOptions = {
      ...PASSKEYS_CODE_FIRST,
      passkeySignInOffered: false,
    }
    renderPage()
    await optionsAsked()

    await continueWith("holder@example.com", "auth.continueWithEmail")

    expect(await screen.findByText("code flow")).toBeInTheDocument()
    expect(posted()).toEqual([CODE_START_PATH])
  })

  it("is as before where the hint is true but the options answer 404", async () => {
    passkeysOff()
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    await optionsAsked()

    await waitFor(() =>
      expect(screen.getByLabelText("auth.password")).toBeInTheDocument()
    )
    expect(
      screen.getByRole("button", { name: "auth.signIn" })
    ).toBeInTheDocument()
  })
})

describe("the first screen while passkeys may run (OI-280, D-S20-11)", () => {
  it("has no passkey button for every visitor; password mode asks for the address and Continue", async () => {
    serverWithLookup()
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    await optionsAsked()
    // The options answered 200: passkeys run, and the helper is in hand.
    await waitFor(() => expect(mocks.loadWebAuthn).toHaveBeenCalled())

    expect(screen.queryByTestId("passkey-sign-in")).not.toBeInTheDocument()
    expect(screen.queryByLabelText("auth.password")).not.toBeInTheDocument()
    expect(
      screen.getByRole("button", { name: "auth.continue" })
    ).toHaveAttribute("data-variant", "default")
  })

  // Owner, 2026-11-24: the link changed only its own words and the button's, and
  // "Continue" then opened the passkey screen. Deliberate breaks, verified red: the
  // password field kept off the first screen once chosen; the lookup asked anyway.
  it("the password chosen on the first screen: its field at once, beside the address, and no question about the address", async () => {
    serverWithLookup()
    mocks.login.mockResolvedValue(SIGNED_IN)
    mocks.branding.signInOptions = PASSKEYS_CODE_FIRST
    renderPage()
    await optionsAsked()
    const user = userEvent.setup()

    await user.click(
      screen.getByRole("button", { name: "auth.signInWithPasswordInstead" })
    )

    // A holder of a passkey who chose the password gets the password.
    await user.type(screen.getByLabelText("auth.email"), "holder@example.com")
    await user.type(screen.getByLabelText("auth.password"), "pw")
    await user.click(screen.getByRole("button", { name: "auth.signIn" }))

    await waitFor(() =>
      expect(mocks.login).toHaveBeenCalledWith("holder@example.com", "pw", false, undefined)
    )
    expect(posted()).toEqual([])
    expect(
      screen.queryByRole("heading", { name: "auth.passkey.screenTitle" })
    ).toBeNull()
  })

  // REVIEW 185 F6 (c). Deliberate break, verified red: `|| passwordChosen` dropped
  // from `showPassword` (the address first, and the lookup asked).
  it("a password another screen handed over: its field beside that address, and nothing asked about it", async () => {
    serverWithLookup()
    mocks.login.mockResolvedValue(SIGNED_IN)
    mocks.branding.signInOptions = PASSKEYS_CODE_FIRST
    renderPage({ state: { email: "holder@example.com", method: "password" } })
    await optionsAsked()

    expect(screen.getByLabelText("auth.email")).toHaveValue("holder@example.com")
    await userEvent.setup().type(screen.getByLabelText("auth.password"), "pw")
    await userEvent.setup().click(screen.getByRole("button", { name: "auth.signIn" }))

    await waitFor(() =>
      expect(mocks.login).toHaveBeenCalledWith("holder@example.com", "pw", false, undefined)
    )
    expect(posted()).toEqual([])
  })

  it("asks the lookup for the address typed, and sends nothing else first", async () => {
    serverWithLookup()
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    await optionsAsked()

    await continueWith("someone@example.com")

    await waitFor(() =>
      expect(mocks.post).toHaveBeenCalledWith(
        LOOKUP_PATH,
        expect.objectContaining({ body: { email: "someone@example.com" } })
      )
    )
    expect(posted()[0]).toBe(LOOKUP_PATH)
  })

  it("code mode keeps its button and its words, and sends the code only after the answer `none`", async () => {
    let answer!: (value: unknown) => void
    serverWithLookup(
      () =>
        new Promise((resolve) => {
          answer = resolve
        })
    )
    mocks.branding.signInOptions = PASSKEYS_CODE_FIRST
    renderPage()
    await optionsAsked()

    await continueWith("someone@example.com", "auth.continueWithEmail")
    await waitFor(() => expect(posted()).toEqual([LOOKUP_PATH]))
    // While the answer is on its way, no code has been sent.
    expect(posted()).not.toContain(CODE_START_PATH)

    await act(async () =>
      answer({ data: { passkey: false }, response: response(200) })
    )

    expect(await screen.findByText("code flow")).toBeInTheDocument()
    expect(posted()).toEqual([LOOKUP_PATH, CODE_START_PATH])
  })

  // REVIEW 159 F1. Deliberate break, verified red: "Sending code…" for every
  // press in code mode, as before.
  it("code mode says it is sending a code only once a code is on its way", async () => {
    let answerLookup!: (value: unknown) => void
    let answerCode!: (value: unknown) => void
    mocks.post.mockImplementation(async (path: string) => {
      if (path === OPTIONS_PATH) return OPTIONS_ANSWER()
      if (path === LOOKUP_PATH)
        return new Promise((resolve) => {
          answerLookup = resolve
        })
      if (path === CODE_START_PATH)
        return new Promise((resolve) => {
          answerCode = resolve
        })
      return { data: undefined, error: { status: 404 }, response: response(404) }
    })
    mocks.branding.signInOptions = PASSKEYS_CODE_FIRST
    const { container } = renderPage()
    await optionsAsked()
    const submit = () => container.querySelector('button[type="submit"]')

    await continueWith("someone@example.com", "auth.continueWithEmail")
    await waitFor(() => expect(posted()).toEqual([LOOKUP_PATH]))
    // The question is on its way, not a code: the button keeps its words.
    expect(submit()).toBeDisabled()
    expect(submit()).toHaveTextContent("auth.continueWithEmail")
    expect(submit()).not.toHaveTextContent("auth.sendingCode")

    await act(async () =>
      answerLookup({ data: { passkey: false }, response: response(200) })
    )

    // Now the code is on its way, and the button says so.
    await waitFor(() => expect(posted()).toEqual([LOOKUP_PATH, CODE_START_PATH]))
    expect(submit()).toBeDisabled()
    expect(submit()).toHaveTextContent("auth.sendingCode")

    await act(async () => answerCode(CODE_STARTED))
    expect(await screen.findByText("code flow")).toBeInTheDocument()
  })

  // REVIEW 159 F2. Deliberate break, verified red (both cases): the answer acted
  // on whatever the page has become since the press.
  it("drops an answer that comes after the person took the other method: no code is sent", async () => {
    let answer!: (value: unknown) => void
    serverWithLookup(
      () =>
        new Promise((resolve) => {
          answer = resolve
        })
    )
    mocks.branding.signInOptions = PASSKEYS_CODE_FIRST
    renderPage()
    await optionsAsked()

    await continueWith("someone@example.com", "auth.continueWithEmail")
    await waitFor(() => expect(posted()).toEqual([LOOKUP_PATH]))
    // While the question is on its way, the person takes the password instead.
    await userEvent
      .setup()
      .click(
        screen.getByRole("button", { name: "auth.signInWithPasswordInstead" })
      )

    await act(async () =>
      answer({ data: { passkey: false }, response: response(200) })
    )

    // The answer was for "Continue with email": dropped. The page is the password
    // the person chose, beside the address (owner, 2026-11-24), and no code went out.
    await waitFor(() =>
      expect(
        screen.getByRole("button", { name: "auth.signIn" })
      ).toBeEnabled()
    )
    expect(screen.getByLabelText("auth.password")).toBeInTheDocument()
    expect(screen.queryByText("code flow")).not.toBeInTheDocument()
    expect(posted()).toEqual([LOOKUP_PATH])
  })

  it("drops an answer that comes after the page is gone: no code is sent", async () => {
    let answer!: (value: unknown) => void
    serverWithLookup(
      () =>
        new Promise((resolve) => {
          answer = resolve
        })
    )
    mocks.branding.signInOptions = PASSKEYS_CODE_FIRST
    const { unmount } = renderPage()
    await optionsAsked()

    await continueWith("someone@example.com", "auth.continueWithEmail")
    await waitFor(() => expect(posted()).toEqual([LOOKUP_PATH]))
    // The sign-in ended another way meanwhile (the suggestion, a provider): the
    // page is gone.
    unmount()

    await act(async () => {
      answer({ data: { passkey: false }, response: response(200) })
      await new Promise((resolve) => setTimeout(resolve, 0))
    })

    expect(posted()).toEqual([LOOKUP_PATH])
  })

  it("password mode, `none`: the password step, with the address as the chip back to it and the hidden username field", async () => {
    serverWithLookup()
    mocks.login.mockResolvedValue(SIGNED_IN)
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    await optionsAsked()

    await continueWith("someone@example.com")

    const password = await screen.findByLabelText<HTMLInputElement>("auth.password")
    // The address is no field that looks typeable and is not: a person who
    // wanted another account typed into the read-only field and saw nothing.
    expect(screen.queryByRole("textbox", { name: "auth.email" })).toBeNull()
    // It is the chip that goes back to it, named by the address it shows.
    expect(
      screen.getByRole("button", {
        name: "someone@example.com",
        description: "auth.useDifferentEmail",
      })
    ).toBeInTheDocument()
    // Password managers still pair the two (T-A5): the hidden username field
    // carries the address, read-only, in the password's own form.
    const username = screen.getByTestId<HTMLInputElement>("address-chip-username")
    expect(username).toHaveValue("someone@example.com")
    expect(username).toHaveAttribute("autocomplete", "username")
    expect(username).toHaveAttribute("readonly")
    expect(username.form).not.toBeNull()
    expect(username.form).toBe(password.form)
    expect(password).toHaveFocus()

    await userEvent.setup().type(password, "pw")
    await userEvent
      .setup()
      .click(screen.getByRole("button", { name: "auth.signIn" }))
    await waitFor(() =>
      expect(mocks.complete).toHaveBeenCalledWith(SIGNED_IN, {
        proof: "password",
        welcome: "auth.welcomeBack",
      })
    )
    expect(mocks.login).toHaveBeenCalledWith("someone@example.com", "pw", false, undefined)
  })

  it.each([
    [
      "a 500",
      () => ({
        data: undefined,
        error: { status: 500 },
        response: response(500),
      }),
    ],
    [
      "a 429",
      () => ({
        data: undefined,
        error: { status: 429 },
        response: response(429),
      }),
    ],
    [
      "a network failure",
      () => Promise.reject(new TypeError("Failed to fetch")),
    ],
  ])(
    "`unknown` (%s): the next step as before, and nothing said",
    async (_, answer) => {
      serverWithLookup(answer)
      mocks.branding.signInOptions = PASSKEYS_CODE_FIRST
      renderPage()
      await optionsAsked()

      await continueWith("holder@example.com", "auth.continueWithEmail")

      expect(await screen.findByText("code flow")).toBeInTheDocument()
      expect(mocks.toastError).not.toHaveBeenCalled()
    }
  )

  it("`unknown` after three seconds without an answer: the next step as before", async () => {
    serverWithLookup(
      () =>
        new Promise(() => {
          // Never answers: the page's own timer decides.
        })
    )
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    await optionsAsked()
    await userEvent
      .setup()
      .type(screen.getByLabelText("auth.email"), "holder@example.com")

    vi.useFakeTimers()
    fireEvent.click(screen.getByRole("button", { name: "auth.continue" }))
    await act(async () => {
      await vi.advanceTimersByTimeAsync(2_900)
    })
    expect(screen.queryByLabelText("auth.password")).not.toBeInTheDocument()
    await act(async () => {
      await vi.advanceTimersByTimeAsync(200)
    })
    vi.useRealTimers()

    expect(await screen.findByLabelText("auth.password")).toBeInTheDocument()
    expect(mocks.toastError).not.toHaveBeenCalled()
  })

  it("`off` (404): the next step as before, and the page stops asking for the rest of its life", async () => {
    serverWithLookup(() => ({
      data: undefined,
      error: { status: 404 },
      response: response(404),
    }))
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    await optionsAsked()

    await continueWith("holder@example.com")
    await screen.findByLabelText("auth.password")
    expect(mocks.toastError).not.toHaveBeenCalled()

    // Back at the address: the page as before, one screen, and no second question.
    await userEvent
      .setup()
      .click(screen.getByRole("button", { description: "auth.useDifferentEmail" }))
    expect(await screen.findByLabelText("auth.password")).toBeInTheDocument()
    expect(
      screen.getByRole("button", { name: "auth.signIn" })
    ).toBeInTheDocument()
    expect(posted().filter((path) => path === LOOKUP_PATH)).toHaveLength(1)
  })
})

describe("the passkey screen (OI-280, T-A7)", () => {
  beforeEach(() => passkeyWorkedHereFor("holder@example.com"))

  it("shows the address as the chip back to it, the passkey button focused, and the other ways after the window; nothing is sent before the person chooses", async () => {
    serverWithLookup()
    mocks.branding.signInOptions = PASSKEYS_CODE_OFFERED_PASSWORD_FIRST
    renderPage()

    const button = await onPasskeyScreen()

    expect(screen.queryByRole("textbox", { name: "auth.email" })).toBeNull()
    expect(
      screen.getByRole("button", {
        name: "holder@example.com",
        description: "auth.useDifferentEmail",
      })
    ).toBeInTheDocument()
    expect(button).toHaveAttribute("data-variant", "default")
    await waitFor(() => expect(button).toHaveFocus())
    expect(screen.getByTestId("other-ways")).toBeInTheDocument()
    // No code and no password field. The window the screen opened by itself
    // (T-B14), refused here, sent nothing either; the button calls nothing more.
    expect(posted()).toEqual([LOOKUP_PATH])
    expect(screen.queryByLabelText("auth.password")).not.toBeInTheDocument()
    expect(mocks.startAuthentication).not.toHaveBeenCalled()
  })

  // REVIEW 159 F5. Deliberate break, verified red: the note left on the first
  // screen alone.
  it("says the browser withheld the sign-in cookie, above the address, as the first screen does", async () => {
    // The last session ended at its first refresh without the cookie (token-store).
    window.localStorage.setItem("auth.cookieCheck", "blocked")
    serverWithLookup()
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    expect(screen.getByTestId("cookies-blocked-note")).toBeInTheDocument()

    await onPasskeyScreen(undefined, { autoOpens: false })

    // A passkey sign-in needs the same cookie.
    const note = screen.getByTestId("cookies-blocked-note")
    expect(note).toHaveTextContent("auth.cookiesBlockedNote")
    expect(precedes(note, screen.getByTestId("address-chip"))).toBe(true)
    // T-B14: while the note shows, the window does not open by itself; the person reads first.
    expect(mocks.startAuthentication).not.toHaveBeenCalled()
  })

  it("says that a sign-out is not finished yet, above the address, as the first screen does (OI-184)", async () => {
    mocks.signOutUnfinished = true
    serverWithLookup()
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    expect(screen.getByTestId("sign-out-unfinished-note")).toBeInTheDocument()

    await onPasskeyScreen()

    const note = screen.getByTestId("sign-out-unfinished-note")
    expect(note).toHaveTextContent("auth.signOutUnfinishedBody")
    expect(precedes(note, screen.getByTestId("address-chip"))).toBe(true)
  })

  it("signs in through the completion rule from the button's click, with no proof, no browser-wide word, and saying it was a passkey (T-C2, T-C6, OI-280 PR B)", async () => {
    serverWithLookup()
    mocks.loginWithPasskey.mockResolvedValue(SIGNED_IN)
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    const button = await onPasskeyScreen()

    fireEvent.click(button)
    // Inside the click: nothing is awaited before the ceremony (T-C2).
    expect(mocks.startAuthentication).toHaveBeenCalledTimes(1)
    expect(mocks.startAuthentication).toHaveBeenCalledWith({
      optionsJSON: { challenge: "c1", rpId: "localhost", allowCredentials: [] },
    })

    await waitFor(() => expect(mocks.complete).toHaveBeenCalledTimes(1))
    expect(mocks.loginWithPasskey).toHaveBeenCalledWith(CREDENTIAL, false)
    // No offer to add a passkey follows a passkey sign-in (T-B9 a).
    expect(mocks.complete.mock.calls[0]).toEqual([SIGNED_IN, BY_PASSKEY])
    expect(window.localStorage.getItem(LAST_SIGN_IN_METHOD_KEY)).toBeNull()
    expect(mocks.toastSuccess).not.toHaveBeenCalled()
  })

  it("carries the stay-signed-in box as it stands at the click", async () => {
    serverWithLookup()
    mocks.loginWithPasskey.mockResolvedValue(SIGNED_IN)
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    const button = await onPasskeyScreen()

    await userEvent.setup().click(screen.getByRole("checkbox", { name: "auth.staySignedIn" }))
    fireEvent.click(button)

    await waitFor(() => expect(mocks.loginWithPasskey).toHaveBeenCalledWith(CREDENTIAL, true))
  })

  it("sends an account waiting for deletion to the recovery page, as the password does", async () => {
    serverWithLookup()
    mocks.loginWithPasskey.mockRejectedValue({
      status: 403,
      code: "User.AccountPendingDeletion",
      detail: "Your account is scheduled for deletion.",
    })
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage({ recoveryPath: "/account-recovery" })

    fireEvent.click(await onPasskeyScreen())

    expect(await screen.findByTestId("recovery")).toHaveTextContent(
      "Your account is scheduled for deletion."
    )
    expect(mocks.complete).not.toHaveBeenCalled()
  })

  it("says the API's sentence for a passkey it refused, with the way out for a removed one", async () => {
    serverWithLookup()
    mocks.loginWithPasskey.mockRejectedValue({
      status: 400,
      code: "Passkey.VerificationFailed",
      detail: "The passkey could not be verified.",
    })
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()

    fireEvent.click(await onPasskeyScreen())

    const message = await screen.findByTestId("passkey-message")
    expect(message).toHaveTextContent("The passkey could not be verified.")
    expect(message).toHaveTextContent(i18n.t("auth.passkey.removedPasskeyWayOut"))
    expect(mocks.complete).not.toHaveBeenCalled()
  })

  it("goes back to the address with what was typed", async () => {
    // A typed address reaches this screen where the passkey was asked for (T-C7).
    window.localStorage.clear()
    requestPasskeySignIn()
    serverWithLookup()
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    await onPasskeyScreen()

    await userEvent
      .setup()
      .click(screen.getByRole("button", { description: "auth.useDifferentEmail" }))

    const address = await screen.findByLabelText("auth.email")
    expect(address).not.toHaveAttribute("readonly")
    expect(address).toHaveValue("holder@example.com")
    expect(
      screen.getByRole("button", { name: "auth.continue" })
    ).toBeInTheDocument()
  })

  it("never leaves an empty screen: passkeys switched off since the answer show the list", async () => {
    let optionsRun = true
    mocks.post.mockImplementation(
      async (path: string, init?: { body?: { email?: string } }) => {
        if (path === OPTIONS_PATH) {
          return optionsRun
            ? OPTIONS_ANSWER()
            : {
                data: undefined,
                error: { status: 404 },
                response: response(404),
              }
        }
        if (path === LOOKUP_PATH)
          return {
            data: { passkey: init?.body?.email === "holder@example.com" },
            response: response(200),
          }
        return {
          data: undefined,
          error: { status: 404 },
          response: response(404),
        }
      }
    )
    // Switched off between the answer and the click: the sign-in's 404, then the options'.
    mocks.loginWithPasskey.mockImplementation(() => {
      optionsRun = false
      return Promise.reject({ status: 404, code: "Http.NotFound" })
    })
    mocks.branding.signInOptions = PASSKEYS_CODE_OFFERED_PASSWORD_FIRST
    renderPage()

    fireEvent.click(await onPasskeyScreen())

    await waitFor(() =>
      expect(screen.queryByTestId("passkey-sign-in")).not.toBeInTheDocument()
    )
    const list = await screen.findByTestId("other-ways")
    expect(
      within(list).getByRole("button", {
        name: "auth.signInWithPasswordInstead",
      })
    ).toBeInTheDocument()
    expect(
      within(list).getByRole("button", { name: "auth.signInWithEmailCode" })
    ).toBeInTheDocument()
    expect(
      screen.queryByRole("button", { name: "auth.passkey.tryAnotherWay" })
    ).not.toBeInTheDocument()
  })
})

/**
 * OI-280 PR B (T-B14, owner Q4 (b), reversing D8): each arrival on the passkey
 * screen opens the browser's window by itself, once, when the options are in
 * hand. Tried, never detected: a refusal is a cancel. Deliberate breaks, each
 * verified red: the auto-start removed (the first case); the once-only guard
 * removed, so it runs whenever the page renders again (the cancel case).
 */
describe("the passkey screen opens the browser's window by itself (T-B14)", () => {
  beforeEach(() => passkeyWorkedHereFor("holder@example.com", "holder.two@example.com"))

  /** The first screen fetches options that answer only when released. */
  function serverWithHeldOptions() {
    let release: (answer: unknown) => void = () => {}
    mocks.post.mockImplementation(
      async (path: string, init?: { body?: { email?: string } }) => {
        if (path === OPTIONS_PATH) return new Promise((resolve) => (release = resolve))
        if (path === LOOKUP_PATH) {
          return { data: { passkey: init?.body?.email?.startsWith("holder") }, response: response(200) }
        }
        return { data: undefined, error: { status: 404 }, response: response(404) }
      }
    )
    return (answer: unknown) => act(async () => release(answer))
  }

  it("calls startAuthentication once on arrival, with no click, and its answer signs in", async () => {
    serverWithLookup()
    mocks.loginWithPasskey.mockResolvedValue(SIGNED_IN)
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    await optionsAsked()

    await continueWith("holder@example.com")

    await waitFor(() => expect(mocks.complete).toHaveBeenCalledTimes(1))
    expect(mocks.startAuthentication).toHaveBeenCalledTimes(1)
    expect(mocks.startAuthentication).toHaveBeenCalledWith({
      optionsJSON: { challenge: "c1", rpId: "localhost", allowCredentials: [] },
    })
    expect(mocks.complete).toHaveBeenCalledWith(SIGNED_IN, BY_PASSKEY)
  })

  it("carries the stay-signed-in box as it stood when the window opened, not as it stands at the answer", async () => {
    serverWithLookup()
    mocks.loginWithPasskey.mockResolvedValue(SIGNED_IN)
    let answer: (credential: typeof CREDENTIAL) => void = () => {}
    mocks.startAuthentication.mockImplementationOnce(
      () =>
        new Promise((resolve) => {
          answer = resolve
        })
    )
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    await optionsAsked()
    const user = userEvent.setup()
    await user.click(screen.getByRole("checkbox", { name: "auth.staySignedIn" }))
    await continueWith("holder@example.com")
    await waitFor(() => expect(mocks.startAuthentication).toHaveBeenCalledTimes(1))

    // Unticked while the window is open: the window carries the box as it opened with it.
    await user.click(screen.getByRole("checkbox", { name: "auth.staySignedIn" }))
    expect(screen.getByRole("checkbox", { name: "auth.staySignedIn" })).not.toBeChecked()
    answer(CREDENTIAL)

    await waitFor(() => expect(mocks.loginWithPasskey).toHaveBeenCalledWith(CREDENTIAL, true))
  })

  it("forgets the box it carried once the person leaves the screen: a later window reads it anew (REVIEW 160 F8)", async () => {
    serverWithLookup()
    mocks.loginWithPasskey.mockResolvedValue(SIGNED_IN)
    mocks.loadWebAuthn.mockResolvedValue({ ...HELPER, browserSupportsWebAuthnAutofill: async () => true })
    const ceremonies: Array<{ options: { useBrowserAutofill?: boolean }; answer: (v: unknown) => void; fail: (e: unknown) => void }> = []
    mocks.startAuthentication.mockImplementation(
      (options: { useBrowserAutofill?: boolean }) =>
        new Promise((answer, fail) => {
          ceremonies.push({ options, answer, fail })
        })
    )
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    await optionsAsked()
    const user = userEvent.setup()
    await user.click(screen.getByRole("checkbox", { name: "auth.staySignedIn" }))
    await continueWith("holder@example.com")
    const opened = () => ceremonies.filter((ceremony) => !ceremony.options.useBrowserAutofill)
    await waitFor(() => expect(opened()).toHaveLength(1))

    // The window the screen opened is still up, carrying the ticked box, when the person leaves.
    await user.click(screen.getByRole("button", { description: "auth.useDifferentEmail" }))
    await act(async () => {
      opened()[0].fail(notAllowed())
    })
    await user.click(await screen.findByRole("checkbox", { name: "auth.staySignedIn" }))
    expect(screen.getByRole("checkbox", { name: "auth.staySignedIn" })).not.toBeChecked()

    // The address field's suggestion, from the first screen.
    const suggestions = () => ceremonies.filter((ceremony) => ceremony.options.useBrowserAutofill)
    await waitFor(() => expect(suggestions().length).toBeGreaterThanOrEqual(2))
    suggestions().at(-1)?.answer(CREDENTIAL)

    await waitFor(() => expect(mocks.loginWithPasskey).toHaveBeenCalledWith(CREDENTIAL, false))
  })
  it("a browser's refusal (NotAllowedError) leaves the button focused, the other ways in sight, and nothing said", async () => {
    serverWithLookup()
    mocks.startAuthentication.mockRejectedValueOnce(notAllowed())
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    await optionsAsked()

    await continueWith("holder@example.com")

    await waitFor(() => expect(mocks.startAuthentication).toHaveBeenCalledTimes(1))
    const button = await passkeyButton()
    await waitFor(() => expect(button).toBeEnabled())
    await waitFor(() => expect(button).toHaveFocus())
    expect(screen.queryByTestId("passkey-message")).not.toBeInTheDocument()
    expect(screen.getByTestId("other-ways")).toBeInTheDocument()
    expect(mocks.toastError).not.toHaveBeenCalled()
    expect(mocks.complete).not.toHaveBeenCalled()
  })

  it("opens it once per arrival: never again after a cancel, however the page renders", async () => {
    serverWithLookup()
    mocks.startAuthentication.mockRejectedValueOnce(notAllowed())
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    await optionsAsked()
    await continueWith("holder@example.com")
    const button = await passkeyButton()
    await waitFor(() => expect(mocks.startAuthentication).toHaveBeenCalledTimes(1))
    await waitFor(() => expect(button).toBeEnabled())

    const box = screen.getByRole("checkbox", { name: "auth.staySignedIn" })
    await userEvent.setup().click(box)
    await userEvent.setup().click(box)

    expect(mocks.startAuthentication).toHaveBeenCalledTimes(1)
  })

  it("does not open it once «Try another way» was opened", async () => {
    const releaseOptions = serverWithHeldOptions()
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    await optionsAsked()
    await continueWith("holder@example.com")
    await screen.findByRole("heading", { name: "auth.passkey.screenTitle" })
    await userEvent.setup().click(screen.getByRole("button", { name: "auth.passkey.tryAnotherWay" }))

    await releaseOptions(OPTIONS_ANSWER())

    const button = await passkeyButton()
    await waitFor(() => expect(button).toBeEnabled())
    expect(mocks.startAuthentication).not.toHaveBeenCalled()
  })

  it("does not open it when passkeys are gone: the options answer 404, and the list shows", async () => {
    const releaseOptions = serverWithHeldOptions()
    mocks.branding.signInOptions = PASSKEYS_CODE_OFFERED_PASSWORD_FIRST
    renderPage()
    await optionsAsked()
    await continueWith("holder@example.com")
    await screen.findByRole("heading", { name: "auth.passkey.screenTitle" })

    await releaseOptions({ data: undefined, error: { status: 404 }, response: response(404) })

    await screen.findByTestId("other-ways")
    expect(mocks.startAuthentication).not.toHaveBeenCalled()
  })

  it("opens it again on a new arrival", async () => {
    serverWithLookup()
    mocks.startAuthentication.mockRejectedValueOnce(notAllowed()).mockRejectedValueOnce(notAllowed())
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    await optionsAsked()
    await continueWith("holder@example.com")
    await waitFor(() => expect(mocks.startAuthentication).toHaveBeenCalledTimes(1))

    await userEvent.setup().click(screen.getByRole("button", { description: "auth.useDifferentEmail" }))
    await continueWith("holder.two@example.com")

    await waitFor(() => expect(mocks.startAuthentication).toHaveBeenCalledTimes(2))
  })

  it.each([
    ["the sign-in again of a passkey account (T-C7)", () => requestPasskeySignIn(), async () => {}],
    [
      "an application's requirement only the passkey meets (mfa_passkey)",
      () => {
        mocks.completion.reason = { reason: "mfa_passkey", method: null } as SignInReason
      },
      async () => {},
    ],
  ])("%s keeps its button, and opens nothing by itself (T-A6)", async (_label, given, then) => {
    passkeysRun()
    given()
    renderPage()
    await optionsAsked()
    await then()

    const button = await passkeyButton()
    await waitFor(() => expect(button).toBeEnabled())
    expect(mocks.startAuthentication).not.toHaveBeenCalled()
  })
})

describe("Try another way (OI-280, T-A8, D-S20-16)", () => {
  beforeEach(() =>
    passkeyWorkedHereFor("holder@example.com", "holder.one@example.com", "holder.two@example.org")
  )

  // Owner, 2026-11-24: the link stays until pressed, then goes; the ways show with
  // no line above them. Deliberate breaks, verified red: the link kept after the
  // press; the heading shown again; the focus left where the link was.
  it("opens the ways in place, under the passkey button, which stays; the link goes, and no heading shows", async () => {
    // No window opens by itself under the cookies note (T-B14): the link is there to press.
    window.localStorage.setItem("auth.cookieCheck", "blocked")
    serverWithLookup()
    mocks.branding.signInOptions = PASSKEYS_CODE_OFFERED_PASSWORD_FIRST
    renderPage()
    const button = await onPasskeyScreen(undefined, { autoOpens: false })
    expect(screen.queryByTestId("other-ways")).toBeNull()

    await userEvent
      .setup()
      .click(screen.getByRole("button", { name: "auth.passkey.tryAnotherWay" }))
    const items = await otherWays()

    expect(items).toEqual([
      "auth.signInWithEmailCode",
      "auth.signInWithPasswordInstead",
    ])
    expect(
      screen.queryByRole("button", { name: "auth.passkey.tryAnotherWay" })
    ).toBeNull()
    expect(screen.queryByText("auth.passkey.otherWaysHeading")).toBeNull()
    // Named for assistive technology alone.
    const list = screen.getByRole("group", { name: "auth.passkey.otherWaysHeading" })
    expect(list).toBe(screen.getByTestId("other-ways"))
    expect(precedes(button, list)).toBe(true)
    // The focus the link held moves to the first way.
    await waitFor(() =>
      expect(
        within(list).getByRole("button", { name: "auth.signInWithEmailCode" })
      ).toHaveFocus()
    )
  })

  // REVIEW 185 F12. Deliberate break, verified red: the T-A7 focus effect without
  // its `!otherWaysOpen` gate pulls the focus back to the passkey button.
  it("keeps the focus on the first way when the options arrive after the press", async () => {
    let answer!: (value: unknown) => void
    mocks.post.mockImplementation((path: string) => {
      if (path === OPTIONS_PATH) {
        return new Promise((resolve) => {
          answer = resolve
        })
      }
      if (path === LOOKUP_PATH) return Promise.resolve({ data: { passkey: true }, response: response(200) })
      return Promise.resolve({ data: undefined, error: { status: 404 }, response: response(404) })
    })
    mocks.branding.signInOptions = PASSKEYS_CODE_OFFERED_PASSWORD_FIRST
    renderPage()
    await waitFor(() => expect(mocks.post).toHaveBeenCalledWith(OPTIONS_PATH))
    await continueWith("holder@example.com")
    await screen.findByRole("heading", { name: "auth.passkey.screenTitle" })

    await userEvent
      .setup()
      .click(screen.getByRole("button", { name: "auth.passkey.tryAnotherWay" }))
    const first = within(await screen.findByTestId("other-ways")).getByRole("button", {
      name: "auth.signInWithEmailCode",
    })
    await waitFor(() => expect(first).toHaveFocus())

    await act(async () => answer(OPTIONS_ANSWER()))
    await waitFor(() => expect(within(screen.getByTestId("passkey-sign-in")).getByRole("button")).toBeEnabled())

    expect(first).toHaveFocus()
    // Nor did the window open by itself: the ways were open first.
    expect(mocks.startAuthentication).not.toHaveBeenCalled()
  })

  it.each([
    ["the code offered", PASSKEYS_CODE_OFFERED_PASSWORD_FIRST],
    ["code first", PASSKEYS_CODE_FIRST],
    ["no code", PASSKEYS_PASSWORD_ONLY],
  ])("is the same list for every account, with %s", async (_, options) => {
    function Provider() {
      return <button type="button">provider</button>
    }
    serverWithLookup(() => ({
      data: { passkey: true },
      response: response(200),
    }))
    mocks.branding.signInOptions = options
    const lists: string[][] = []
    for (const email of ["holder.one@example.com", "holder.two@example.org"]) {
      const { unmount } = renderPage({ providers: <Provider /> })
      await onPasskeyScreen(email)
      lists.push(await otherWays())
      unmount()
    }

    expect(lists[0]).toEqual(lists[1])
    // The deployment's options decide it: the code where it is offered, then the
    // password, then the providers.
    expect(lists[0]).toEqual([
      ...(options.codeSignInOffered ? ["auth.signInWithEmailCode"] : []),
      "auth.signInWithPasswordInstead",
      "provider",
    ])
  })

  it("the code: today's code, sent for the address on the screen, then the code step", async () => {
    serverWithLookup()
    mocks.branding.signInOptions = PASSKEYS_CODE_OFFERED_PASSWORD_FIRST
    renderPage()
    await onPasskeyScreen()
    await otherWays()

    await userEvent
      .setup()
      .click(screen.getByRole("button", { name: "auth.signInWithEmailCode" }))

    expect(await screen.findByText("code flow")).toBeInTheDocument()
    expect(mocks.post).toHaveBeenCalledWith(
      CODE_START_PATH,
      expect.objectContaining({
        body: expect.objectContaining({ email: "holder@example.com" }),
      })
    )
  })

  it("the password: the password step for the address on the screen", async () => {
    serverWithLookup()
    mocks.login.mockResolvedValue(SIGNED_IN)
    mocks.branding.signInOptions = PASSKEYS_CODE_OFFERED_PASSWORD_FIRST
    renderPage()
    await onPasskeyScreen()
    await otherWays()

    await userEvent
      .setup()
      .click(
        screen.getByRole("button", { name: "auth.signInWithPasswordInstead" })
      )

    const password = await screen.findByLabelText("auth.password")
    expect(screen.getByTestId("address-chip-username")).toHaveValue(
      "holder@example.com"
    )
    await userEvent.setup().type(password, "pw")
    await userEvent
      .setup()
      .click(screen.getByRole("button", { name: "auth.signIn" }))
    await waitFor(() =>
      expect(mocks.login).toHaveBeenCalledWith(
        "holder@example.com",
        "pw",
        false,
        // The bot check is off here: no token.
        undefined
      )
    )
  })

  it("a provider runs its own flow, and hands a refusal that asks for the passkey to the page", async () => {
    serverWithLookup()
    let handed: boolean | null = null
    function Provider() {
      const report = usePasskeyRequiredReporter()
      return (
        <button
          type="button"
          onClick={() => (handed = report(PASSKEY_REQUIRED))}
        >
          provider
        </button>
      )
    }
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage({ providers: <Provider /> })
    const button = await onPasskeyScreen()
    await otherWays()

    fireEvent.click(screen.getByRole("button", { name: "provider" }))

    expect(handed).toBe(true)
    // The sentence shows on this screen, above the button, which takes the focus
    // back: a refusal never leaves the screen as it was.
    const note = await screen.findByTestId("passkey-required-note")
    expect(note).toHaveTextContent(PASSKEY_REQUIRED.detail)
    expect(precedes(note, button)).toBe(true)
    await waitFor(() => expect(button).toHaveFocus())
  })

  it("under mfa_passkey holds the way out for a lost passkey alone (D-152-2)", async () => {
    serverWithLookup()
    mocks.completion.reason = { reason: "mfa_passkey", method: null }
    mocks.branding.signInOptions = PASSKEYS_CODE_OFFERED_PASSWORD_FIRST
    renderPage({ providers: <button type="button">provider</button> })
    // The reason keeps its own link, and the passkey leads, on the first screen (T-A6, T-A9).
    expect(
      within(await screen.findByTestId("sign-in-reason")).getByTestId(
        "passkey-lost-link"
      )
    ).toBeInTheDocument()

    await onPasskeyScreen()
    const items = await otherWays()

    expect(items).toEqual(["auth.passkey.lostIt"])
    expect(
      within(screen.getByTestId("other-ways")).getByTestId("passkey-lost-link")
    ).toHaveAttribute("href", "/login")
  })

  it("the way out for a lost passkey drops the request in place: the list becomes everyone's, and the focus goes to its first way", async () => {
    serverWithLookup()
    mocks.completion.reason = { reason: "mfa_passkey", method: null }
    mocks.branding.signInOptions = PASSKEYS_CODE_OFFERED_PASSWORD_FIRST
    renderPage()
    await onPasskeyScreen()
    await otherWays()
    const lost = within(screen.getByTestId("other-ways")).getByTestId("passkey-lost-link")

    // The link drops the request: on the page, the reason goes with the address
    // it was read from.
    mocks.completion.reason = null
    await userEvent.setup().click(lost)

    const list = await screen.findByTestId("other-ways")
    await waitFor(() =>
      expect(
        within(list).getByRole("button", { name: "auth.signInWithEmailCode" })
      ).toHaveFocus()
    )
    expect(within(list).queryByTestId("passkey-lost-link")).toBeNull()
    expect(
      screen.getByRole("heading", { name: "auth.passkey.screenTitle" })
    ).toBeInTheDocument()
  })
})

describe("the password step's link to the code (D-215-2)", () => {
  it("sends the code for the step's address, without asking about the address again", async () => {
    serverWithLookup()
    mocks.branding.signInOptions = PASSKEYS_CODE_OFFERED_PASSWORD_FIRST
    renderPage()
    await optionsAsked()
    await continueWith("someone@example.com")
    await screen.findByLabelText("auth.password")

    await userEvent
      .setup()
      .click(screen.getByRole("button", { name: "auth.signInWithEmailCode" }))

    expect(await screen.findByText("code flow")).toBeInTheDocument()
    expect(posted()).toEqual([LOOKUP_PATH, CODE_START_PATH])
    expect(mocks.post).toHaveBeenCalledWith(
      CODE_START_PATH,
      expect.objectContaining({
        body: expect.objectContaining({ email: "someone@example.com" }),
      })
    )
  })
})

/**
 * The passkey screen a refused password or code leads to (owner, 2026-11-24): the
 * API's sentence with what works on another device, the chip for `email`, and none
 * of the ways the server has just refused.
 */
async function expectOnlyWayScreen(email: string) {
  await screen.findByRole("heading", { name: "auth.passkey.screenTitle" })
  const note = await screen.findByTestId("passkey-required-note")
  expect(note).toHaveTextContent(PASSKEY_REQUIRED.detail)
  expect(note).toHaveTextContent("auth.passkey.onlyWayHint")
  expect(
    screen.getByRole("button", { name: email, description: "auth.useDifferentEmail" })
  ).toBeInTheDocument()
  expect(screen.queryByRole("button", { name: "auth.passkey.tryAnotherWay" })).toBeNull()
  expect(screen.queryByTestId("other-ways")).toBeNull()
  expect(screen.queryByLabelText("auth.password")).toBeNull()
  expect(mocks.toastError).not.toHaveBeenCalled()
}

/** Once the window it opened has ended, the screen still offers no other way (T6). */
async function expectNoOtherWayAfterWindow() {
  await waitFor(() => expect(mocks.startAuthentication).toHaveBeenCalledTimes(1))
  await waitFor(() => expect(screen.getByRole("button", { name: PASSKEY })).toBeEnabled())
  expect(screen.queryByTestId("other-ways")).toBeNull()
  expect(screen.queryByTestId("try-another-way")).toBeNull()
}

// Owner, 2026-11-24: on a device without the passkey, the page went back to the
// address and offered the same refused ways again, a loop with no way out.
// Deliberate breaks, verified red: back to the address as before; the other ways
// kept on the screen; the hint left out.
describe("the doors that ask for the passkey (IN 5, D-S20-4 (ii-s))", () => {
  it("the password: the passkey screen for its address, with the sentence and what works elsewhere, and no other way; the window opens by itself", async () => {
    passkeysRun()
    mocks.login.mockRejectedValue(PASSKEY_REQUIRED)
    renderPage()
    await optionsAsked()
    await waitFor(() => expect(mocks.loadWebAuthn).toHaveBeenCalled())
    mocks.startAuthentication.mockRejectedValueOnce(notAllowed())

    await signInWithPassword()

    await expectOnlyWayScreen("admin@example.com")
    await expectNoOtherWayAfterWindow()
    const passkey = await passkeyButton()
    expect(passkey).toHaveAttribute("data-variant", "default")
    await waitFor(() => expect(passkey).toHaveFocus())
  })

  it("the password step: the same, for the address typed; the chip leaves it, and the sentence with it", async () => {
    serverWithLookup()
    mocks.login.mockRejectedValue(PASSKEY_REQUIRED)
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()
    await optionsAsked()
    mocks.startAuthentication.mockRejectedValueOnce(notAllowed())

    await continueWith("someone@example.com")
    await userEvent
      .setup()
      .type(await screen.findByLabelText("auth.password"), "pw")
    await userEvent
      .setup()
      .click(screen.getByRole("button", { name: "auth.signIn" }))

    await expectOnlyWayScreen("someone@example.com")

    await userEvent
      .setup()
      .click(screen.getByRole("button", { description: "auth.useDifferentEmail" }))
    expect(await screen.findByLabelText("auth.email")).toHaveValue("someone@example.com")
    expect(screen.queryByTestId("passkey-required-note")).toBeNull()
  })

  it("the password, after the first options failed: the passkey is asked for at once, and comes", async () => {
    let optionsCalls = 0
    mocks.post.mockImplementation(async (path: string) => {
      if (path !== OPTIONS_PATH) return { data: undefined, error: { status: 404 }, response: response(404) }
      optionsCalls += 1
      return optionsCalls === 1
        ? { data: undefined, error: { status: 503 }, response: response(503) }
        : OPTIONS_ANSWER()
    })
    mocks.login.mockRejectedValue(PASSKEY_REQUIRED)
    mocks.startAuthentication.mockRejectedValueOnce(notAllowed())
    renderPage()
    await waitFor(() => expect(optionsCalls).toBe(1))
    // Nothing said yet that passkeys run here: the page is as it was.
    expect(screen.queryByTestId("passkey-sign-in")).not.toBeInTheDocument()

    await signInWithPassword()

    await expectOnlyWayScreen("admin@example.com")
    const passkey = await passkeyButton()
    await waitFor(() => expect(passkey).toBeEnabled())
    expect(optionsCalls).toBe(2)
    // It takes the focus once it can be pressed.
    await waitFor(() => expect(passkey).toHaveFocus())
  })

  it("the password, while the first options are still on their way: the button takes the focus when they arrive", async () => {
    let answer!: (value: unknown) => void
    mocks.post.mockImplementation((path: string) =>
      path === OPTIONS_PATH
        ? new Promise((resolve) => {
            answer = resolve
          })
        : Promise.resolve({ data: undefined, error: { status: 404 }, response: response(404) })
    )
    mocks.login.mockRejectedValue(PASSKEY_REQUIRED)
    mocks.startAuthentication.mockRejectedValueOnce(notAllowed())
    renderPage()
    await waitFor(() => expect(mocks.post).toHaveBeenCalledWith(OPTIONS_PATH))

    await signInWithPassword()
    await expectOnlyWayScreen("admin@example.com")

    await act(async () => answer(OPTIONS_ANSWER()))
    const passkey = await passkeyButton()
    await waitFor(() => expect(passkey).toHaveFocus())
  })

  it("the password, while passkeys do not run: the sentence is still kept on the page, with no refused way beside it", async () => {
    passkeysOff()
    mocks.login.mockRejectedValue(PASSKEY_REQUIRED)
    renderPage()

    await signInWithPassword()

    const note = await screen.findByTestId("passkey-required-note")
    expect(note).toHaveTextContent(PASSKEY_REQUIRED.detail)
    // No window can open here: the browser's own sentence, not the window's choices.
    expect(note).toHaveTextContent("auth.passkey.onlyWayBrowserCannot")
    expect(note).not.toHaveTextContent("auth.passkey.onlyWayHint")
    expect(screen.queryByTestId("other-ways")).toBeNull()
    expect(mocks.toastError).not.toHaveBeenCalled()
  })

  // REVIEW 185 F4. Deliberate break, verified red: the hint shown whatever the browser.
  it("the password, in a browser that cannot use a passkey: says so, with no window's choices and no button", async () => {
    vi.unstubAllGlobals()
    passkeysRun()
    mocks.login.mockRejectedValue(PASSKEY_REQUIRED)
    renderPage()

    await signInWithPassword()

    const note = await screen.findByTestId("passkey-required-note")
    expect(note).toHaveTextContent("auth.passkey.onlyWayBrowserCannot")
    expect(note).not.toHaveTextContent("auth.passkey.onlyWayHint")
    expect(screen.queryByTestId("passkey-sign-in")).toBeNull()
    expect(screen.queryByTestId("other-ways")).toBeNull()
    expect(mocks.startAuthentication).not.toHaveBeenCalled()
  })

  // REVIEW 185 F6 (a): the owner's own path, through the open list. Deliberate
  // break, verified red (both): `setOtherWaysOpen(false)` removed from the
  // refusal, so the window never opens by itself on that arrival.
  it("the password from the open list: the only-way screen, and the window opens by itself on that arrival", async () => {
    passkeyWorkedHereFor("holder@example.com")
    serverWithLookup()
    mocks.login.mockRejectedValue(PASSKEY_REQUIRED)
    mocks.branding.signInOptions = PASSKEYS_CODE_OFFERED_PASSWORD_FIRST
    renderPage()
    await onPasskeyScreen()
    await otherWays()
    await userEvent
      .setup()
      .click(screen.getByRole("button", { name: "auth.signInWithPasswordInstead" }))
    await userEvent.setup().type(await screen.findByLabelText("auth.password"), "pw")
    mocks.startAuthentication.mockRejectedValueOnce(notAllowed())

    await userEvent.setup().click(screen.getByRole("button", { name: "auth.signIn" }))

    await expectOnlyWayScreen("holder@example.com")
    await expectNoOtherWayAfterWindow()
  })

  it("the code from the open list: the only-way screen, and the window opens by itself on that arrival", async () => {
    passkeyWorkedHereFor("holder@example.com")
    serverWithLookup()
    mocks.branding.signInOptions = PASSKEYS_CODE_OFFERED_PASSWORD_FIRST
    renderPage()
    await onPasskeyScreen()
    await otherWays()
    await userEvent
      .setup()
      .click(screen.getByRole("button", { name: "auth.signInWithEmailCode" }))
    expect(await screen.findByText("code flow")).toBeInTheDocument()
    mocks.startAuthentication.mockRejectedValueOnce(notAllowed())

    const flow = mocks.flowProps.at(-1)!
    act(() => (flow.onPasskeyRequired as (notice: string) => void)(PASSKEY_REQUIRED.detail))

    await expectOnlyWayScreen("holder@example.com")
    await expectNoOtherWayAfterWindow()
  })

  it("a provider under the form hands the refusal to the page, which stays: the provider's account is not the address's", async () => {
    passkeysRun()
    let handed: boolean | null = null
    function Provider() {
      const report = usePasskeyRequiredReporter()
      return (
        <button type="button" onClick={() => (handed = report(PASSKEY_REQUIRED))}>
          provider
        </button>
      )
    }
    renderPage({ providers: <Provider /> })
    await optionsAsked()

    fireEvent.click(screen.getByRole("button", { name: "provider" }))

    expect(handed).toBe(true)
    expect(await screen.findByTestId("passkey-required-note")).toHaveTextContent(
      PASSKEY_REQUIRED.detail
    )
    // The first screen, the passkey first (T-A6), and no window by itself.
    const passkey = await passkeyButton()
    await waitFor(() => expect(passkey).toBeEnabled())
    expect(screen.getByLabelText("auth.email")).toBeInTheDocument()
    expect(mocks.startAuthentication).not.toHaveBeenCalled()
  })

  it("the emailed code: the passkey screen for the code's address, with no other way", async () => {
    passkeysRun()
    mocks.branding.signInOptions = { ...CODE_OPTIONS, primaryMethod: "code" } as SignInOptions
    mocks.post.mockImplementation(async (path: string) =>
      path === OPTIONS_PATH ? OPTIONS_ANSWER() : CODE_STARTED
    )
    renderPage()
    await optionsAsked()

    const user = userEvent.setup()
    await user.type(screen.getByLabelText("auth.email"), "admin@example.com")
    await user.click(screen.getByRole("button", { name: "auth.continueWithEmail" }))
    expect(await screen.findByText("code flow")).toBeInTheDocument()
    mocks.startAuthentication.mockRejectedValueOnce(notAllowed())

    const flow = mocks.flowProps.at(-1)!
    act(() => (flow.onPasskeyRequired as (notice: string) => void)(PASSKEY_REQUIRED.detail))

    await expectOnlyWayScreen("admin@example.com")
  })
})

describe("the three passkey-first entries keep the leading button (T-A6)", () => {
  it("the sign-in again of a passkey account (T-C7): the passkey first, and a code sign-in from here still proves the password", async () => {
    passkeysRun()
    requestPasskeySignIn()
    renderPage()

    const passkey = await passkeyButton()
    expect(precedes(passkey, screen.getByLabelText("auth.email"))).toBe(true)
    expect(passkey).toHaveAttribute("data-variant", "default")
    expect(screen.getByRole("button", { name: "auth.signIn" })).toHaveAttribute(
      "data-variant",
      "secondary"
    )
    expect(isFullProofRequested()).toBe(true)
  })

  it("is answered by the passkey sign-in, so the next visit opens as usual", async () => {
    passkeysRun()
    mocks.loginWithPasskey.mockResolvedValue(SIGNED_IN)
    requestPasskeySignIn()
    renderPage()

    fireEvent.click(await passkeyButton())

    // OI-280 PR B: and says it was a passkey, so no offer to add one follows.
    await waitFor(() =>
      expect(mocks.complete).toHaveBeenCalledWith(SIGNED_IN, BY_PASSKEY)
    )
    expect(window.sessionStorage.getItem(FULL_PROOF_KEY)).toBeNull()
  })

  it("a password sign-in from there clears the hint, so nothing keeps the page on the passkey by itself", async () => {
    // T-C7's third line, as far as a page can hold it: if the change then asks
    // again, the dialog opens again with the same words. That the person does not
    // go round by a password is the dialog's sentence, and only the sentence.
    passkeysRun()
    mocks.login.mockResolvedValue(SIGNED_IN)
    requestPasskeySignIn()
    renderPage()
    await passkeyButton()

    await signInWithPassword()

    await waitFor(() => expect(mocks.complete).toHaveBeenCalledTimes(1))
    expect(mocks.complete).toHaveBeenCalledWith(SIGNED_IN, {
      proof: "password",
      welcome: "auth.welcomeBack",
    })
    expect(window.sessionStorage.getItem(FULL_PROOF_KEY)).toBeNull()
    // The browser-wide word is written no more (OI-358): the way goes with the account.
    expect(window.localStorage.getItem(LAST_SIGN_IN_METHOD_KEY)).toBeNull()
  })

  it("an application's requirement only the passkey meets (mfa_passkey) puts it first too", async () => {
    passkeysRun()
    mocks.completion.reason = { reason: "mfa_passkey", method: null }
    renderPage()

    const passkey = await passkeyButton()
    expect(precedes(passkey, screen.getByLabelText("auth.email"))).toBe(true)
    expect(screen.getByTestId("sign-in-reason")).toHaveTextContent("auth.signInReasonPasskeyTitle")
  })

  it("under mfa_passkey offers the way out for a lost passkey; no other reason does (D-152-2)", async () => {
    passkeysRun()
    mocks.completion.reason = { reason: "mfa_passkey", method: null }
    const { unmount } = renderPage()

    expect(within(await screen.findByTestId("sign-in-reason")).getByTestId("passkey-lost-link")).toHaveAttribute(
      "href",
      "/login"
    )
    unmount()

    mocks.completion.reason = { reason: "mfa_step_up", method: null }
    renderPage()
    expect(await screen.findByTestId("sign-in-reason")).toBeInTheDocument()
    expect(screen.queryByTestId("passkey-lost-link")).not.toBeInTheDocument()
  })

  it("with passkeys on, the leading button stays above the address, and Continue below it still asks", async () => {
    serverWithLookup()
    mocks.completion.reason = { reason: "mfa_passkey", method: null }
    mocks.branding.signInOptions = PASSKEYS_PASSWORD_ONLY
    renderPage()

    const passkey = await passkeyButton()
    expect(precedes(passkey, screen.getByLabelText("auth.email"))).toBe(true)
    expect(
      screen.getByRole("button", { name: "auth.continue" })
    ).toHaveAttribute("data-variant", "secondary")

    await continueWith("someone@example.com")
    await waitFor(() => expect(posted()).toEqual([LOOKUP_PATH]))
  })
})

/**
 * OI-358 (owner, 2027-01-02): the address starts with the way that last worked
 * here for its account, and a window that closed without a sign-in leaves the
 * other ways in sight. Each guarantee and trap below was broken once on purpose
 * and seen red.
 */
describe("the way each account starts with (OI-358)", () => {
  type Opens = "passkey" | "password" | "code"

  function remember(ways: Record<string, SignInWay[] | undefined>) {
    window.localStorage.setItem(
      REMEMBERED_ACCOUNTS_KEY,
      JSON.stringify(
        Object.entries(ways).map(([email, way]) => ({ id: email, email, name: null, ways: way }))
      )
    )
  }

  /** The address typed, from the list's "Use a different account" where there is a list. */
  async function typeAddress(email: string) {
    const another = screen.queryByTestId("use-another-account")
    if (another) await userEvent.setup().click(another)
    await userEvent.setup().clear(await screen.findByLabelText("auth.email"))
    await continueWith(email)
  }

  async function expectStep(step: Opens) {
    if (step === "passkey") {
      await screen.findByRole("heading", { name: "auth.passkey.screenTitle" })
    } else if (step === "code") {
      await screen.findByText("code flow")
    } else {
      await screen.findByLabelText("auth.password")
      await screen.findByTestId("address-chip")
    }
  }

  const PASSWORD = PASSKEYS_CODE_OFFERED_PASSWORD_FIRST
  const CODE = PASSKEYS_CODE_FIRST
  const EMAIL_OFF = PASSKEYS_PASSWORD_ONLY

  // holder@ has a passkey and plain@ has none. `carries`: the passkey stands second (G5).
  it.each<[string, SignInOptions, string, SignInWay[] | null | undefined, Opens, boolean]>([
    ["unknown here, with a passkey, password platform", PASSWORD, "holder@example.com", null, "password", true],
    ["unknown here, with a passkey, code platform", CODE, "holder@example.com", null, "code", true],
    ["unknown here, without a passkey", CODE, "plain@example.com", null, "code", false],
    ["a passkey worked here", CODE, "holder@example.com", ["passkey", "code"], "passkey", false],
    ["a password worked here, and it holds a passkey", CODE, "holder@example.com", ["password", "passkey"], "password", true],
    ["a code worked here, and it holds a passkey", PASSWORD, "holder@example.com", ["code"], "code", true],
    ["a code worked here", PASSWORD, "plain@example.com", ["code"], "code", false],
    ["a passkey worked here, removed since", PASSWORD, "plain@example.com", ["passkey", "code"], "code", false],
    ["a code worked here, and email is off now (T10)", EMAIL_OFF, "holder@example.com", ["code", "passkey"], "passkey", false],
    ["listed before the ways were kept (G8)", CODE, "holder@example.com", undefined, "passkey", false],
  ])("%s: both doors open the same step", async (_, options, email, ways, step, carries) => {
    for (const door of ["field", "row"] as const) {
      if (door === "row" && ways === null) continue
      remember(ways === null ? {} : { [email]: ways })
      serverWithLookup()
      mocks.startAuthentication.mockRejectedValue(notAllowed())
      mocks.branding.signInOptions = options
      mocks.flowProps.length = 0
      const { unmount } = renderPage()
      await optionsAsked()
      if (door === "row") await continueWith(email)
      else await typeAddress(email)

      await expectStep(step)
      if (step === "password") {
        expect(screen.queryByTestId("passkey-sign-in") !== null).toBe(carries)
      } else if (step === "code") {
        expect(mocks.flowProps.at(-1)!.passkey !== undefined).toBe(carries)
      }
      if (step !== "passkey") expect(mocks.startAuthentication).not.toHaveBeenCalled()
      unmount()
    }
  })

  it("two accounts on one browser never change each other's start (G2), and the old word is left as it was", async () => {
    window.localStorage.setItem(LAST_SIGN_IN_METHOD_KEY, "password")
    remember({ "plain.code@example.com": ["code"], "plain.password@example.com": ["password"] })
    serverWithLookup()
    mocks.branding.signInOptions = PASSWORD
    renderPage()
    await optionsAsked()

    await continueWith("plain.code@example.com")
    await expectStep("code")
    act(() => (mocks.flowProps.at(-1)!.onChangeAddress as () => void)())
    await continueWith("plain.password@example.com")
    await expectStep("password")
    expect(window.localStorage.getItem(LAST_SIGN_IN_METHOD_KEY)).toBe("password")
  })

  it("a way chosen for one row does not carry over to another (T12)", async () => {
    remember({ "holder@example.com": ["passkey"], "plain@example.com": ["password"] })
    serverWithLookup()
    mocks.branding.signInOptions = PASSWORD
    renderPage()
    await onPasskeyScreen()
    await userEvent.setup().click(await screen.findByRole("button", { name: "auth.signInWithEmailCode" }))
    await expectStep("code")
    act(() => (mocks.flowProps.at(-1)!.onChangeAddress as () => void)())

    await continueWith("plain@example.com")
    await expectStep("password")

    // And it holds for the address it was made for.
    await userEvent.setup().click(screen.getByTestId("address-chip"))
    await continueWith("holder@example.com")
    await expectStep("code")
  })

  it.each([
    [
      "an application's requirement only the passkey meets",
      () => {
        mocks.completion.reason = { reason: "mfa_passkey", method: "password" } as SignInReason
      },
    ],
    ["the sign-in again of a passkey account", () => requestPasskeySignIn()],
    ["a door on another page that answered so", () => ({ method: "passkey" })],
  ])("%s leads to the passkey whatever worked here (T7)", async (_, given) => {
    const state = given()
    remember({ "holder@example.com": ["password", "code"] })
    serverWithLookup()
    mocks.branding.signInOptions = PASSWORD
    renderPage({ state })
    expect(await passkeyButton()).toHaveAttribute("data-variant", "default")
    await onPasskeyScreen()
  })

  it("a code refused leaves a holder with the passkey screen, and anyone else on the address, the refusal said", async () => {
    serverWithLookup()
    const server = mocks.post.getMockImplementation()!
    mocks.post.mockImplementation(async (path: string, init: unknown) =>
      path === CODE_START_PATH
        ? { error: { status: 429, code: "RateLimit.Exceeded", detail: "Wait." }, response: response(429) }
        : server(path, init)
    )
    mocks.startAuthentication.mockRejectedValue(notAllowed())
    mocks.branding.signInOptions = CODE
    renderPage()
    await optionsAsked()

    await continueWith("plain@example.com")
    await waitFor(() => expect(mocks.toastError).toHaveBeenCalledTimes(1))
    expect(screen.getByLabelText("auth.email")).toHaveValue("plain@example.com")
    expect(mocks.startAuthentication).not.toHaveBeenCalled()

    await typeAddress("holder@example.com")
    await expectStep("passkey")
    expect(screen.getByTestId("address-chip")).toHaveTextContent("holder@example.com")
    expect(mocks.toastError).toHaveBeenCalledTimes(2)
    await waitFor(() => expect(mocks.startAuthentication).toHaveBeenCalledTimes(1))
  })

  it("the sentence of a passkey refused goes with its step and its address; that of the options stays", async () => {
    remember({ "holder@example.com": ["passkey"], "holder.two@example.com": ["password"] })
    serverWithLookup()
    mocks.branding.signInOptions = PASSWORD
    renderPage()
    const button = await onPasskeyScreen()
    mocks.startAuthentication.mockResolvedValue(CREDENTIAL)
    mocks.loginWithPasskey.mockRejectedValue({ status: 400, code: "Passkey.VerificationFailed" })
    await userEvent.setup().click(button)
    expect(await screen.findByTestId("passkey-message")).toBeInTheDocument()

    // The next step of the same address, then another account of the list.
    const nextAccount = async () => {
      await userEvent.setup().click(screen.getByTestId("address-chip"))
      await continueWith("holder.two@example.com")
    }
    const password = screen.getByRole("button", { name: "auth.signInWithPasswordInstead" })
    for (const move of [() => userEvent.setup().click(password), nextAccount]) {
      await move()
      await expectStep("password")
      expect(await passkeyButton()).toBeEnabled()
      expect(screen.queryByTestId("passkey-message")).toBeNull()
    }

    // Refused here, it is said here; then the options fail, which every step says.
    optionsFail()
    await userEvent.setup().click(await passkeyButton())
    expect(await screen.findByTestId("passkey-message")).toBeInTheDocument()
    await screen.findByRole("button", { name: "common.retry" })
    await nextAccount()
    await expectStep("password")
    expect(screen.getByTestId("passkey-message")).toBeInTheDocument()
    expect(screen.getByRole("button", { name: "common.retry" })).toBeEnabled()
  })

  it.each<[string, SignInOptions, SignInWay[], Opens]>([
    ["a code worked here", CODE_OPTIONS, ["code"], "code"],
    ["a password worked here", { ...CODE_OPTIONS, primaryMethod: "code" }, ["password"], "password"],
    ["a passkey worked here, then a code", CODE_OPTIONS, ["passkey", "code"], "code"],
  ])("with passkeys off, %s: both doors start with it", async (_, options, ways, step) => {
    for (const door of ["field", "row"] as const) {
      remember({ "holder@example.com": ways })
      serverWithLookup()
      mocks.branding.signInOptions = options
      const { unmount } = renderPage()
      await optionsAsked()
      if (door === "row") {
        await continueWith("holder@example.com")
        await expectStep(step)
      } else {
        await userEvent.setup().click(await screen.findByTestId("use-another-account"))
        await userEvent.setup().type(await screen.findByLabelText("auth.email"), "holder@example.com")
        // The password joins the address on this screen; the code is one press away.
        expect(screen.queryByLabelText("auth.password") !== null).toBe(step === "password")
        if (step === "code") {
          await userEvent.setup().click(screen.getByRole("button", { name: "auth.continueWithEmail" }))
          await expectStep("code")
        }
      }
      expect(posted()).not.toContain(LOOKUP_PATH)
      expect(mocks.startAuthentication).not.toHaveBeenCalled()
      unmount()
    }
  })

  it("keeps what was typed on the password step when the window closes, and signs in once (G5, T9)", async () => {
    serverWithLookup()
    mocks.branding.signInOptions = PASSWORD
    let close!: (error: Error) => void
    mocks.startAuthentication.mockReturnValue(new Promise((_, reject) => (close = reject)))
    let answer!: (result: unknown) => void
    mocks.login.mockReturnValue(new Promise((resolve) => (answer = resolve)))
    renderPage()
    await optionsAsked()
    await continueWith("holder@example.com")
    const field = await screen.findByLabelText("auth.password")
    await userEvent.setup().type(field, "typed")
    const passkey = await passkeyButton()
    const submit = screen.getByRole("button", { name: "auth.signIn" })
    expect(precedes(submit, passkey)).toBe(true)
    expect(passkey).toHaveAttribute("data-variant", "secondary")

    // One press, over this step; while the window is open the password goes nowhere.
    await userEvent.setup().click(passkey)
    expect(mocks.startAuthentication).toHaveBeenCalledTimes(1)
    expect(submit).toBeDisabled()
    await userEvent.setup().type(field, "{Enter}")
    expect(mocks.login).not.toHaveBeenCalled()

    await act(async () => close(notAllowed()))
    expect(screen.getByLabelText("auth.password")).toHaveValue("typed")
    // The person moved there meanwhile, so the button does not take the focus back.
    expect(field).toHaveFocus()
    expect(screen.queryByTestId("other-ways")).toBeNull()
    expect(posted()).toEqual([LOOKUP_PATH])

    // While the password is checked, no window.
    await userEvent.setup().click(submit)
    await waitFor(() => expect(mocks.login).toHaveBeenCalledTimes(1))
    expect(await passkeyButton()).toBeDisabled()
    await act(async () => answer(SIGNED_IN))
  })

  it("hands the code screen its own ceremony: closed, the code sent still stands (G5, T8)", async () => {
    serverWithLookup()
    mocks.branding.signInOptions = CODE
    mocks.startAuthentication.mockRejectedValue(notAllowed())
    renderPage()
    await optionsAsked()
    await continueWith("holder@example.com")
    await expectStep("code")
    const pending = mocks.flowProps.at(-1)!.pending

    await act(async () => (mocks.flowProps.at(-1)!.passkey as PasskeyCeremony).start())

    expect(mocks.startAuthentication).toHaveBeenCalledTimes(1)
    expect(screen.getByText("code flow")).toBeInTheDocument()
    expect(mocks.flowProps.at(-1)!.pending).toBe(pending)
    expect(posted()).toEqual([LOOKUP_PATH, CODE_START_PATH])
  })

  it("has no passkey on the password step that finishes a sign-in by code", async () => {
    serverWithLookup()
    mocks.branding.signInOptions = CODE
    renderPage()
    await optionsAsked()
    await continueWith("holder@example.com")
    await expectStep("code")
    act(() =>
      (mocks.flowProps.at(-1)!.onPasswordRequired as (email: string) => void)("holder@example.com")
    )

    expect(await screen.findByRole("heading", { name: "auth.passwordToFinishTitle" })).toBeInTheDocument()
    expect(screen.queryByTestId("passkey-sign-in")).toBeNull()
  })
})

describe("the passkey screen after a window that came to nothing (OI-358, G6)", () => {
  beforeEach(() => {
    passkeyWorkedHereFor("holder@example.com", "holder.two@example.com")
    serverWithLookup()
    mocks.branding.signInOptions = PASSKEYS_CODE_OFFERED_PASSWORD_FIRST
  })

  it.each<[string, () => void]>([
    ["the person closes it", () => mocks.startAuthentication.mockRejectedValue(notAllowed())],
    [
      "the device refuses",
      () =>
        mocks.startAuthentication.mockRejectedValue(
          Object.assign(new Error("broken"), { name: "NotReadableError" })
        ),
    ],
    [
      "the browser refuses a window without a press, before it was ever shown",
      () =>
        mocks.startAuthentication.mockImplementation(() => {
          const refused = Promise.reject(notAllowed())
          refused.catch(() => {})
          return refused
        }),
    ],
    [
      "the server refuses the passkey",
      () => mocks.loginWithPasskey.mockRejectedValue({ status: 401, code: "Auth.PasskeyInvalid" }),
    ],
    [
      "the options cannot be had",
      () =>
        // Refused once the person is on the screen, not before: that is what is counted.
        mocks.post.mockImplementation(async (path: string) => {
          if (path === LOOKUP_PATH) return { data: { passkey: true }, response: response(200) }
          await new Promise((resolve) => setTimeout(resolve, 200))
          return { data: undefined, error: { status: 500 }, response: response(500) }
        }),
    ],
  ])("%s: the other ways stand in place of the link, under the button", async (_, given) => {
    given()
    renderPage()
    await optionsAsked()
    await continueWith("holder@example.com")

    const list = await screen.findByTestId("other-ways")
    expect(screen.queryByTestId("try-another-way")).toBeNull()
    expect(
      within(list).getAllByRole("button").map((item) => item.textContent)
    ).toEqual(["auth.signInWithEmailCode", "auth.signInWithPasswordInstead"])
    expect(precedes(screen.getByTestId("passkey-sign-in"), list)).toBe(true)
    expect(list).not.toContainElement(document.activeElement as HTMLElement)
  })

  it("gives the passkey button the focus back (T5), and keeps the ways while the person tries again", async () => {
    renderPage()
    const button = await onPasskeyScreen()
    await waitFor(() => expect(button).toHaveFocus())
    mocks.startAuthentication.mockReturnValue(new Promise(() => {}))

    await userEvent.setup().click(button)

    expect(button).toBeDisabled()
    expect(screen.getByTestId("other-ways")).toBeInTheDocument()
  })

  it("starts the next address with the link, until its own window ends (T4)", async () => {
    const closes: Array<(error: Error) => void> = []
    mocks.startAuthentication.mockImplementation(
      () => new Promise((_, reject) => closes.push(reject))
    )
    renderPage()
    await optionsAsked()
    await continueWith("holder@example.com")
    await waitFor(() => expect(closes).toHaveLength(1))
    // Left with the first window still open; it ends on the second address's screen.
    await userEvent.setup().click(screen.getByTestId("address-chip"))
    await continueWith("holder.two@example.com")
    expect(await screen.findByTestId("try-another-way")).toBeInTheDocument()

    await act(async () => closes[0](notAllowed()))
    await waitFor(() => expect(closes).toHaveLength(2))
    expect(screen.getByTestId("try-another-way")).toBeInTheDocument()
    expect(screen.queryByTestId("other-ways")).toBeNull()

    await act(async () => closes[1](notAllowed()))
    expect(await screen.findByTestId("other-ways")).toBeInTheDocument()
  })

  it("shows the other ways at once where the options had failed before the arrival", async () => {
    optionsFail()
    // The passkey was asked for, so the first failure is said before any address.
    requestPasskeySignIn()
    renderPage()
    await screen.findByRole("button", { name: "common.retry" })
    const asked = mocks.post.mock.calls.length

    await continueWith("holder@example.com")

    expect(await screen.findByTestId("other-ways")).toBeInTheDocument()
    expect(screen.queryByTestId("try-another-way")).toBeNull()
    // Nothing failed again on this screen: what failed before is what is counted.
    expect(mocks.post.mock.calls.slice(asked).map(([path]) => path)).toEqual([LOOKUP_PATH])
  })

  it("starts a new arrival with the link after a window that had closed before it", async () => {
    renderPage()
    await onPasskeyScreen()
    await screen.findByTestId("other-ways")
    mocks.startAuthentication.mockReturnValue(new Promise(() => {}))

    await userEvent.setup().click(screen.getByTestId("address-chip"))
    await continueWith("holder.two@example.com")

    expect(await screen.findByTestId("try-another-way")).toBeInTheDocument()
    expect(screen.queryByTestId("other-ways")).toBeNull()
  })
})

import { fireEvent, render, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import type * as React from "react"
import { MemoryRouter } from "react-router-dom"
import { beforeEach, describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"

/**
 * OI-215: everything after a code was sent. Before the code matched, the screen
 * is the same for every address and asks the server nothing; after it, the
 * server's next step decides the screen. Every exit goes through the one
 * completion rule, and the method is remembered as one word.
 */

const mocks = vi.hoisted(() => ({
  post: vi.fn(),
  signInWithEmailCode: vi.fn(),
  completeRegistration: vi.fn(),
  recoverWithEmailCode: vi.fn(),
  complete: vi.fn(),
  challenge: vi.fn(),
  startPasskey: vi.fn(),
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
vi.mock("@authsystem/api/client", () => ({
  api: { POST: (...args: unknown[]) => mocks.post(...args) },
}))
vi.mock("../auth-context", () => ({
  useAuth: () => ({
    signInWithEmailCode: mocks.signInWithEmailCode,
    completeRegistration: mocks.completeRegistration,
    recoverWithEmailCode: mocks.recoverWithEmailCode,
  }),
}))
vi.mock("../login-completion", () => ({
  useLoginCompletion: () => ({
    returnTo: null,
    complete: mocks.complete,
    challenge: mocks.challenge,
  }),
}))
vi.mock("@authsystem/api/password-policy", () => ({
  usePasswordPolicy: () => ({ policy: undefined }),
}))
vi.mock("../flow-branding", () => ({
  useFlowBranding: () => ({
    appBranding: null,
    layout: { appName: null, appLogoUrl: null, securedBy: null },
  }),
}))
vi.mock("sonner", () => ({
  toast: { error: vi.fn(), success: vi.fn(), info: vi.fn() },
}))
vi.mock("@authsystem/ui/auth-layout", () => ({
  AuthLayout: ({
    title,
    subtitle,
    children,
  }: {
    title: string
    subtitle?: string
    children: React.ReactNode
  }) => (
    <div>
      <h1>{title}</h1>
      {subtitle ? <p>{subtitle}</p> : null}
      {children}
    </div>
  ),
}))
vi.mock("@authsystem/ui/common/otp-input", async (importOriginal) => {
  const actual =
    await importOriginal<typeof import("@authsystem/ui/common/otp-input")>()
  return {
    ...actual,
    OtpInput: ({
      value,
      onChange,
      onComplete,
      disabled,
      label,
    }: {
      value: string
      onChange: (value: string) => void
      onComplete?: (value: string) => void
      disabled?: boolean
      label: string
    }) => (
      <input
        aria-label={label}
        disabled={disabled}
        value={value}
        onChange={(event) => {
          onChange(event.target.value)
          if (event.target.value.length === actual.OTP_CODE_LENGTH) {
            onComplete?.(event.target.value)
          }
        }}
      />
    ),
  }
})

import type { PasskeyCeremony } from "../passkey/use-passkey-sign-in"
import { LAST_SIGN_IN_METHOD_KEY, challengeEnded, methodForChallenge } from "../sign-in-method"
import { EmailCodeFlow } from "./email-code-flow"

const PENDING = {
  pendingId: "handle-1",
  email: "jane@one.example",
  maskedEmail: "j***@one.example",
  expiresAt: "2099-09-10T10:05:00.000Z",
}

const ok = (data: object) => ({
  data,
  response: new Response(null, { status: 200 }),
})
const problem = (status: number, code: string) => ({
  error: { status, code, detail: `refused: ${code}` },
})

function answerVerify(body: object | (() => object)) {
  mocks.post.mockImplementation(async (path: string) => {
    if (path !== "/api/v1/Auth/email-code/verify") return problem(500, "x")
    return typeof body === "function" ? body() : ok(body)
  })
}

function renderFlow(
  props: Partial<React.ComponentProps<typeof EmailCodeFlow>> = {}
) {
  const handlers = {
    onChangeAddress: vi.fn(),
    onPasswordRequired: vi.fn(),
  }
  const view = render(
    <MemoryRouter>
      <EmailCodeFlow
        pending={PENDING}
        staySignedIn={false}
        requireFullProof={false}
        {...handlers}
        {...props}
      />
    </MemoryRouter>
  )
  return { ...view, ...handlers }
}

async function typeCode(code = "123456") {
  await userEvent.setup().type(screen.getByLabelText(/verification code/i), code)
}

/** Every value in a storage area, whatever its key. */
function storedValues(storage: Storage): string[] {
  const values: string[] = []
  for (let index = 0; index < storage.length; index += 1) {
    const key = storage.key(index)
    if (key !== null) values.push(storage.getItem(key) ?? "")
  }
  return values
}

describe("EmailCodeFlow", () => {
  beforeEach(() => {
    window.localStorage.clear()
    window.sessionStorage.clear()
    for (const mock of Object.values(mocks)) mock.mockReset()
  })

  it("shows the same screen whatever the server chose, and asks the server nothing on arrival", () => {
    // The clock is frozen so the countdown reads the same in both renders.
    vi.useFakeTimers({ toFake: ["Date"] })
    vi.setSystemTime(new Date("2099-09-10T10:00:00.000Z"))
    try {
      // The start answers the same shape for every address, but its values are
      // the server's: a handle and a masked address that could differ by what
      // the address is. Nothing of them reaches the screen — only what the
      // visitor typed, and the expiry.
      const first = renderFlow({
        pending: { ...PENDING, pendingId: "handle-for-an-account", maskedEmail: "j***e@one.example" },
      })
      const forOne = first.container.innerHTML
      first.unmount()
      const second = renderFlow({
        pending: { ...PENDING, pendingId: "handle-for-no-account", maskedEmail: "x***@one.example" },
      })

      expect(second.container.innerHTML).toBe(forOne)
      expect(forOne).not.toContain("handle-for")
      expect(forOne).not.toContain("***")
      expect(
        screen.getByText(
          "We sent a message to jane@one.example. Enter the six-digit code in it."
        )
      ).toBeInTheDocument()
      expect(mocks.post).not.toHaveBeenCalled()
    } finally {
      vi.useRealTimers()
    }
  })

  it("signs in once the code matched, says the code proved it, and keeps nothing itself", async () => {
    answerVerify({ step: "signIn" })
    // The outcome whole: the server's word that it is the account's first sign-in (OI-357).
    const first = { status: "authenticated", firstSignIn: true }
    mocks.signInWithEmailCode.mockResolvedValue(first)
    renderFlow({ staySignedIn: true })

    await typeCode()

    await waitFor(() => expect(mocks.complete).toHaveBeenCalled())
    // The code proved the first step (OI-275: kept with the resume marker).
    expect(mocks.complete).toHaveBeenCalledWith(first, { proof: "code", welcome: "Welcome back" })
    expect(mocks.signInWithEmailCode).toHaveBeenCalledWith({
      pendingId: "handle-1",
      otp: "123456",
      requireFullProof: false,
      staySignedIn: true,
    })
    // The completion rule keeps the account and its way (OI-358). Nothing lands in
    // the browser from here: never the address, never the code.
    expect(storedValues(window.localStorage)).toEqual([])
    expect(storedValues(window.sessionStorage)).toEqual([])
  })

  describe("the page's passkey under the code (OI-358, G5)", () => {
    const passkey = (phase: PasskeyCeremony["phase"]): PasskeyCeremony => ({
      phase,
      message: null,
      cameToNothing: 0,
      retryable: false,
      suggestionSupported: false,
      start: mocks.startPasskey,
      retry: vi.fn(),
      confirm: vi.fn(),
    })
    const flow = (ceremony?: PasskeyCeremony) => (
      <MemoryRouter>
        <EmailCodeFlow
          pending={PENDING}
          staySignedIn={false}
          requireFullProof={false}
          onChangeAddress={vi.fn()}
          onPasswordRequired={vi.fn()}
          passkey={ceremony}
        />
      </MemoryRouter>
    )
    const button = () => screen.queryByRole("button", { name: "Sign in with a passkey" })

    it("is there only when the page passes one", () => {
      const view = render(flow())
      expect(button()).toBeNull()
      view.rerender(flow(passkey("ready")))
      expect(button()).toBeEnabled()
      expect(button()).toHaveAttribute("data-variant", "secondary")
    })

    it("no code goes while its window is open; closed, the digits stand and the code signs in (T8, T9)", async () => {
      answerVerify({ step: "signIn" })
      mocks.signInWithEmailCode.mockResolvedValue({ status: "authenticated" })
      const view = render(flow(passkey("ready")))
      await typeCode("12345")
      await userEvent.setup().click(button()!)
      expect(mocks.startPasskey).toHaveBeenCalledTimes(1)

      view.rerender(flow(passkey("busy")))
      const code = screen.getByLabelText(/verification code/i)
      expect(code).toBeDisabled()
      // A password manager's or the phone's fill reaches a disabled box too.
      fireEvent.change(code, { target: { value: "123456" } })
      expect(mocks.post).not.toHaveBeenCalled()
      expect(screen.getByRole("button", { name: "Verify" })).toBeDisabled()

      view.rerender(flow(passkey("ready")))
      expect(code).toHaveValue("123456")
      await userEvent.setup().click(screen.getByRole("button", { name: "Verify" }))
      await waitFor(() => expect(mocks.complete).toHaveBeenCalledTimes(1))
    })

    it("no window opens while a code is checked (T9)", async () => {
      mocks.post.mockReturnValue(new Promise(() => {}))
      render(flow(passkey("ready")))
      await typeCode()

      await waitFor(() => expect(mocks.post).toHaveBeenCalledTimes(1))
      expect(button()).toBeDisabled()
    })
  })

  it("sends the full-proof reason with the code", async () => {
    answerVerify({ step: "signIn" })
    mocks.signInWithEmailCode.mockResolvedValue({
      status: "nextStep",
      nextStep: { step: "passwordRequired", passwordRequired: true, nameRequired: true },
    })
    const { onPasswordRequired } = renderFlow({ requireFullProof: true })

    await typeCode()

    await waitFor(() =>
      expect(onPasswordRequired).toHaveBeenCalledWith("jane@one.example")
    )
    expect(mocks.signInWithEmailCode.mock.calls[0][0].requireFullProof).toBe(true)
    // No session yet: nothing is remembered.
    expect(window.localStorage.getItem(LAST_SIGN_IN_METHOD_KEY)).toBeNull()
    expect(mocks.complete).not.toHaveBeenCalled()
  })

  it("hands a second step to the completion rule, with the code as its first step", async () => {
    answerVerify({ step: "signIn" })
    mocks.signInWithEmailCode.mockResolvedValue({
      status: "twoFactorRequired",
      challengeToken: "challenge-1",
      methods: ["totp", "recovery"],
    })
    renderFlow()

    await typeCode()

    await waitFor(() =>
      expect(mocks.challenge).toHaveBeenCalledWith("challenge-1", [
        "totp",
        "recovery",
      ])
    )
    expect(methodForChallenge("challenge-1")).toBe("code")
    challengeEnded("challenge-1")
    expect(window.localStorage.getItem(LAST_SIGN_IN_METHOD_KEY)).toBeNull()
  })

  it.each([
    [true, true, ["first name", "last name", "password"]],
    [true, false, ["password"]],
    [false, true, ["first name", "last name"]],
  ])(
    "asks a new account for what the server names (password %s, name %s)",
    async (passwordRequired, nameRequired, shown) => {
      answerVerify({ step: "completeAccount", passwordRequired, nameRequired })
      renderFlow()

      await typeCode()

      expect(
        await screen.findByRole("heading", { name: "Complete your account" })
      ).toBeInTheDocument()
      const fields = ["first name", "last name", "password"].filter((label) =>
        screen.queryByLabelText(new RegExp(`^${label}$`, "i"))
      )
      expect(fields).toEqual(shown)
      expect(mocks.completeRegistration).not.toHaveBeenCalled()
    }
  )

  it("hands a sign-in whose account owes a new password to the completion (OI-318)", async () => {
    answerVerify({ step: "signIn" })
    const held = { status: "passwordChangeRequired", ticket: "ticket-1" }
    mocks.signInWithEmailCode.mockResolvedValue(held)
    const onEnded = vi.fn()
    renderFlow({ onEnded })

    await typeCode()

    // The words go with it, for the completion to say or not.
    await waitFor(() =>
      expect(mocks.complete).toHaveBeenCalledWith(held, {
        proof: "code",
        welcome: "Welcome back",
      })
    )
    expect(onEnded).toHaveBeenCalledTimes(1)
  })

  // Deliberate break, verified red: the outcome handed on without the server's word (OI-357).
  it("creates the account at once when nothing is asked, and hands on that it is its first sign-in", async () => {
    answerVerify({ step: "completeAccount", passwordRequired: false, nameRequired: false })
    const signedIn = { status: "authenticated", firstSignIn: true }
    mocks.completeRegistration.mockResolvedValue(signedIn)
    renderFlow()

    await typeCode()

    await waitFor(() => expect(mocks.complete).toHaveBeenCalled())
    expect(mocks.complete.mock.calls[0][0]).toEqual(signedIn)
    const input = mocks.completeRegistration.mock.calls[0][0]
    expect(input).toMatchObject({ pendingId: "handle-1", otp: "123456" })
    expect(input).not.toHaveProperty("password")
    expect(input).not.toHaveProperty("firstName")
    expect(screen.queryByRole("heading", { name: "Complete your account" })).toBeNull()
  })

  // OI-359. Deliberate break, verified red: each of the two calls without the box's answer.
  it.each([
    ["with nothing to ask", true, false],
    ["with nothing to ask", false, false],
    ["with fields", true, true],
    ["with fields", false, true],
  ])("creates a new account %s, with the box's answer (%s)", async (_, staySignedIn, nameRequired) => {
    answerVerify({ step: "completeAccount", passwordRequired: false, nameRequired })
    mocks.completeRegistration.mockResolvedValue({ status: "authenticated" })
    renderFlow({ staySignedIn })
    await typeCode()
    if (nameRequired) {
      const user = userEvent.setup()
      await user.type(await screen.findByLabelText(/^first name$/i), "Jane")
      await user.type(screen.getByLabelText(/^last name$/i), "Doe")
      await user.click(screen.getByRole("button", { name: /create account/i }))
    }

    await waitFor(() => expect(mocks.complete).toHaveBeenCalled())
    expect(mocks.completeRegistration).toHaveBeenCalledTimes(1)
    expect(mocks.completeRegistration.mock.calls[0][0].staySignedIn).toBe(staySignedIn)
  })

  it("sends only the names when only the names are asked", async () => {
    answerVerify({ step: "completeAccount", passwordRequired: false, nameRequired: true })
    mocks.completeRegistration.mockResolvedValue({
      status: "authenticated",
    })
    renderFlow()
    await typeCode()
    const user = userEvent.setup()

    await user.type(await screen.findByLabelText(/^first name$/i), "Jane")
    await user.type(screen.getByLabelText(/^last name$/i), "Doe")
    await user.click(screen.getByRole("button", { name: /create account/i }))

    await waitFor(() => expect(mocks.complete).toHaveBeenCalled())
    expect(mocks.completeRegistration.mock.calls[0][0]).toMatchObject({
      firstName: "Jane",
      lastName: "Doe",
      password: undefined,
    })
  })

  it("brings back an account waiting for deletion, with its authenticator app when it has one", async () => {
    answerVerify({ step: "recover" })
    mocks.recoverWithEmailCode
      .mockRejectedValueOnce({
        status: 403,
        code: "User.TwoFactorRequired",
        detail: "Enter your code",
      })
      .mockResolvedValueOnce({ status: "authenticated" })
    renderFlow({ requireFullProof: true })
    await typeCode()
    const user = userEvent.setup()

    const restore = await screen.findByRole("button", { name: /restore my account/i })
    await user.click(restore)
    await user.type(await screen.findByLabelText(/^two-factor code$/i), "654321")
    await user.click(restore)

    await waitFor(() => expect(mocks.complete).toHaveBeenCalled())
    expect(mocks.recoverWithEmailCode).toHaveBeenLastCalledWith({
      pendingId: "handle-1",
      otp: "123456",
      twoFactorCode: "654321",
      requireFullProof: true,
    })
  })

  it.each([
    "User.DeletionCancelledAccountInactive",
    "User.DeletionCancelledAccountPending",
    "User.DeletionCancelledAccountLocked",
  ])(
    // REVIEW 151 F1, D-151-1 (b): the recovery was accepted and the deletion cancelled, but
    // the account's state refuses it a session. A second press would only be refused.
    "ends the recovery on %s: the sentence is the outcome, and the recovery is offered no more",
    async (code) => {
      answerVerify({ step: "recover" })
      mocks.recoverWithEmailCode.mockRejectedValueOnce({
        status: 403,
        code,
        detail: `cancelled: ${code}`,
      })
      renderFlow()
      await typeCode()
      const user = userEvent.setup()

      await user.click(
        await screen.findByRole("button", { name: /restore my account/i })
      )

      const outcome = await screen.findByText(`cancelled: ${code}`)
      expect(
        outcome.closest('[data-slot="alert"]'),
        "information, not an error"
      ).toHaveAttribute("data-variant", "default")
      expect(
        screen.queryByRole("button", { name: /restore my account/i })
      ).not.toBeInTheDocument()
      expect(
        screen.queryByText(/scheduled for deletion/i),
        "the deletion is cancelled: the notice no longer holds"
      ).not.toBeInTheDocument()
      expect(
        screen.getByRole("button", { name: /use a different email/i })
      ).toBeInTheDocument()
      expect(mocks.recoverWithEmailCode).toHaveBeenCalledTimes(1)
      expect(mocks.complete).not.toHaveBeenCalled()
    }
  )

  it.each([
    "EmailVerification.TooManyAttempts",
    "EmailVerification.WrongCodeLimitReached",
  ])(
    // D-110-2: the address's wrong codes for the day close the code as its own five tries do.
    "closes the code for good after %s",
    async (code) => {
      answerVerify(() => problem(400, code))
      renderFlow()

      await typeCode()

      expect(await screen.findByText(`refused: ${code}`)).toBeInTheDocument()
      await userEvent.setup().type(screen.getByLabelText(/verification code/i), "654321")
      expect(screen.getByRole("button", { name: /^verify$/i })).toBeDisabled()
      expect(
        mocks.post.mock.calls.filter(([route]) => route === "/api/v1/Auth/email-code/verify"),
        "a spent code is not sent again, even by the sixth digit"
      ).toHaveLength(1)
      expect(mocks.signInWithEmailCode).not.toHaveBeenCalled()
    }
  )

  it.each([
    ["EmailVerification.TooManyAttempts", true],
    ["EmailVerification.WrongCodeLimitReached", false],
  ])(
    // A new code gets five new tries; at the address's limit for the day it would
    // be refused too, so the screen offers none (REVIEW 110 F2).
    "after %s, offers a new code: %s",
    async (code, offered) => {
      answerVerify(() => problem(400, code))
      // Already expired, so the resend cooldown is over from the start.
      renderFlow({ pending: { ...PENDING, expiresAt: new Date(Date.now() - 1000).toISOString() } })

      await typeCode()

      expect(await screen.findByText(`refused: ${code}`)).toBeInTheDocument()
      const resend = screen.getByRole("button", { name: "Send a new code" })
      if (offered) expect(resend).toBeEnabled()
      else expect(resend).toBeDisabled()
      expect(screen.getByRole("button", { name: /different email/i })).toBeEnabled()
    }
  )
})

// S20 PR C, IN 5: the code matched, and the account signs in with its passkey
// alone. The sign-in page takes the sentence back to its address, beside its
// passkey button; nothing is signed in, and nothing is remembered.
describe("EmailCodeFlow: the account signs in with its passkey (S20)", () => {
  beforeEach(() => {
    window.localStorage.clear()
    window.sessionStorage.clear()
    for (const mock of Object.values(mocks)) mock.mockReset()
  })

  it("hands the sentence to the sign-in page", async () => {
    answerVerify({ step: "signIn" })
    mocks.signInWithEmailCode.mockRejectedValue({
      status: 403,
      code: "Auth.PasskeyRequired",
      detail: "This account signs in with its passkey.",
    })
    const onPasskeyRequired = vi.fn()
    renderFlow({ onPasskeyRequired })

    await typeCode()

    await waitFor(() =>
      expect(onPasskeyRequired).toHaveBeenCalledWith("This account signs in with its passkey.")
    )
    expect(mocks.complete).not.toHaveBeenCalled()
    expect(window.localStorage.getItem(LAST_SIGN_IN_METHOD_KEY)).toBeNull()
  })

  it("hands the sentence over from the recovery's step too (the account waits for deletion)", async () => {
    answerVerify({ step: "recover" })
    mocks.recoverWithEmailCode.mockRejectedValue({
      status: 403,
      code: "Auth.PasskeyRequired",
      detail: "This account signs in with its passkey.",
    })
    const onPasskeyRequired = vi.fn()
    renderFlow({ onPasskeyRequired })
    await typeCode()

    await userEvent.setup().click(await screen.findByRole("button", { name: /restore my account/i }))

    await waitFor(() =>
      expect(onPasskeyRequired).toHaveBeenCalledWith("This account signs in with its passkey.")
    )
    expect(mocks.complete).not.toHaveBeenCalled()
  })

  it("shows the sentence on the code screen where no page offers the passkey", async () => {
    answerVerify({ step: "signIn" })
    mocks.signInWithEmailCode.mockRejectedValue({
      status: 403,
      code: "Auth.PasskeyRequired",
      detail: "This account signs in with its passkey.",
    })
    renderFlow()

    await typeCode()

    expect(await screen.findByText("This account signs in with its passkey.")).toBeInTheDocument()
    expect(mocks.complete).not.toHaveBeenCalled()
  })
})

describe("EmailCodeFlow: the bot check on a new code (S13)", () => {
  beforeEach(() => {
    for (const mock of Object.values(mocks)) mock.mockReset()
  })

  it("sends the token made for a code start with the new code's request", async () => {
    bot.token = "bot-token"
    const startCode = vi.fn().mockResolvedValue({ ...PENDING, pendingId: "handle-2" })
    // Already expired, so the resend cooldown is over from the start.
    renderFlow({ startCode, pending: { ...PENDING, expiresAt: new Date(Date.now() - 1000).toISOString() } })

    await userEvent.setup().click(screen.getByRole("button", { name: "Send a new code" }))

    await waitFor(() => expect(startCode).toHaveBeenCalledWith(PENDING.email, "en", "bot-token"))
    expect(bot.prepared).toEqual(["email-code"])
    await waitFor(() => expect(bot.spent).toBe(1))
  })

  it("asks for no new code while the check holds the request", async () => {
    bot.hold = true
    const startCode = vi.fn()
    renderFlow({ startCode, pending: { ...PENDING, expiresAt: new Date(Date.now() - 1000).toISOString() } })

    await userEvent.setup().click(screen.getByRole("button", { name: "Send a new code" }))

    await waitFor(() => expect(bot.prepared).toEqual(["email-code"]))
    expect(startCode).not.toHaveBeenCalled()
    // Held, not refused: the button is ready again for the next try.
    expect(screen.getByRole("button", { name: "Send a new code" })).toBeEnabled()
  })
})

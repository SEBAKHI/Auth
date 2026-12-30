import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import * as React from "react"
import { beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"

const { post } = vi.hoisted(() => ({ post: vi.fn() }))

vi.mock("@authsystem/api/client", () => ({ api: { POST: post } }))

import { VerifyEmailDialog } from "./verify-email-dialog"

const RESEND = "/api/v1/Auth/resend-verification-email"

function Host() {
  const [open, setOpen] = React.useState(true)
  return (
    <>
      <button type="button" onClick={() => setOpen(true)}>
        open again
      </button>
      <VerifyEmailDialog open={open} onOpenChange={setOpen} email="jane@one.example" userId="user-1" />
    </>
  )
}

function renderDialog() {
  const client = new QueryClient({ defaultOptions: { mutations: { retry: false } } })
  return render(
    <QueryClientProvider client={client}>
      <Host />
    </QueryClientProvider>
  )
}

function answerVerify(code: string) {
  post.mockImplementation((route: string) =>
    Promise.resolve(
      route === RESEND
        ? { data: { maskedEmail: "j***@one.example", expiresAt: new Date(Date.now() + 60_000).toISOString() } }
        : { error: { status: 400, code, detail: `refused: ${code}` } }
    )
  )
}

const newCode = () => screen.getByRole("button", { name: i18n.t("auth.resendCode") })

/** Six digits are typed once the code's time is on the screen, and the server refuses them. */
async function enterACode(code: string) {
  await screen.findByText(/expires in/i)
  await userEvent.setup().type(screen.getByLabelText(i18n.t("auth.verifyEmailCodeLabel")), "123456")
  await screen.findByText(`refused: ${code}`)
}

describe("VerifyEmailDialog", () => {
  beforeEach(() => {
    post.mockReset()
  })

  it.each([
    ["EmailVerification.TooManyAttempts", true],
    ["EmailVerification.WrongCodeLimitReached", false],
  ])(
    // OI-346: once the account's wrong codes for the day are reached, a new code would be refused too.
    "after %s, offers a new code and takes one: %s",
    async (code, offered) => {
      answerVerify(code)
      renderDialog()

      await enterACode(code)

      const field = screen.getByLabelText(i18n.t("auth.verifyEmailCodeLabel"))
      const verify = screen.getByRole("button", { name: i18n.t("auth.verify") })
      if (offered) {
        expect(newCode()).toBeEnabled()
        expect(field).toBeEnabled()
        expect(verify).toBeEnabled()
        expect(screen.getByText(/expires in/i)).toBeInTheDocument()
      } else {
        expect(newCode()).toBeDisabled()
        expect(field).toBeDisabled()
        expect(verify).toBeDisabled()
        expect(screen.queryByText(/expires in/i)).not.toBeInTheDocument()
      }
    }
  )

  it("offers a new code again when it is opened again, where the sentence is not on the screen", async () => {
    const code = "EmailVerification.WrongCodeLimitReached"
    answerVerify(code)
    renderDialog()
    await enterACode(code)

    const user = userEvent.setup()
    await user.keyboard("{Escape}")
    await user.click(screen.getByRole("button", { name: "open again" }))

    expect(await screen.findByLabelText(i18n.t("auth.verifyEmailCodeLabel"))).toBeInTheDocument()
    expect(screen.queryByText(`refused: ${code}`)).not.toBeInTheDocument()
    expect(newCode()).toBeEnabled()
  })
})

import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { MemoryRouter } from "react-router-dom"
import { beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"

const { post } = vi.hoisted(() => ({ post: vi.fn() }))

vi.mock("@authsystem/api/client", () => ({ api: { POST: post } }))
vi.mock("@authsystem/ui/auth-layout", () => ({
  AuthLayout: ({ children }: { children: React.ReactNode }) => <main>{children}</main>,
}))

import { DeleteAccountPage } from "./delete-account"

describe("DeleteAccountPage", () => {
  beforeEach(() => {
    post.mockReset()
    post.mockResolvedValue({})
  })

  // OI-346: the server answers every address alike, so the page says the same to everybody.
  it("names the other ways at the code step, and only there", async () => {
    render(
      <QueryClientProvider client={new QueryClient()}>
        <MemoryRouter>
          <DeleteAccountPage />
        </MemoryRouter>
      </QueryClientProvider>
    )
    const help = i18n.t("accountDeletion.publicCodeHelp")
    expect(help).toMatch(/sign in and delete your account from your profile/)
    expect(screen.queryByText(help)).not.toBeInTheDocument()

    const user = userEvent.setup()
    await user.type(screen.getByLabelText(i18n.t("auth.email")), "jane@one.example")
    await user.click(screen.getByRole("button", { name: i18n.t("accountDeletion.requestCode") }))

    expect(await screen.findByText(help)).toBeInTheDocument()
    expect(screen.getByLabelText(i18n.t("accountDeletion.verificationCode"))).toBeInTheDocument()
  })
})

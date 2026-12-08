import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { beforeEach, describe, expect, it, vi } from "vitest"

import { en } from "@authsystem/i18n/locales/en"

import { UserFormDialog } from "./user-form-dialog"

const { post } = vi.hoisted(() => ({ post: vi.fn() }))

vi.mock("@authsystem/api/client", () => ({
  api: {
    POST: (...args: unknown[]) => post(...args),
    PUT: vi.fn(),
  },
}))

function renderDialog() {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  })
  const onOpenChange = vi.fn()
  render(
    <QueryClientProvider client={queryClient}>
      <UserFormDialog open onOpenChange={onOpenChange} />
    </QueryClientProvider>
  )
  return { onOpenChange }
}

async function fillTheRest() {
  const user = userEvent.setup()
  await user.type(screen.getByLabelText(en.common.email), "new@example.test")
  await user.type(screen.getByLabelText(en.users.firstName), "New")
  await user.type(screen.getByLabelText(en.users.lastName), "Operator")
  return user
}

function sentBody() {
  const [, options] = post.mock.calls[0] as [
    string,
    { body: { password: string; requirePasswordChange: boolean } },
  ]
  return options.body
}

describe("UserFormDialog with a generated password", () => {
  beforeEach(() => {
    post.mockReset()
    post.mockResolvedValue({ data: {}, error: undefined })
  })

  it("opens with a random password on screen and the first-sign-in change asked for", () => {
    renderDialog()

    const password = screen.getByLabelText(
      en.users.password
    ) as HTMLInputElement
    expect(password.value).toHaveLength(20)
    expect(password).toHaveAttribute("type", "text")
    expect(
      screen.getByRole("checkbox", { name: en.users.requirePasswordChange })
    ).toBeChecked()
  })

  it("sends that password with the change asked for, then shows it once to hand over", async () => {
    const { onOpenChange } = renderDialog()
    const generated = (
      screen.getByLabelText(en.users.password) as HTMLInputElement
    ).value

    const user = await fillTheRest()
    await user.click(screen.getByRole("button", { name: en.common.create }))

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
    expect(sentBody()).toMatchObject({
      password: generated,
      requirePasswordChange: true,
    })
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false))

    const reveal = await screen.findByRole("dialog", { name: en.users.created })
    expect(within(reveal).getByDisplayValue(generated)).toBeInTheDocument()
    expect(reveal).toHaveTextContent("new@example.test")

    // The footer button and the corner button are both "Close"; either one
    // drops the password.
    const [close] = within(reveal).getAllByRole("button", {
      name: en.common.close,
    })
    await user.click(close)
    await waitFor(() =>
      expect(
        screen.queryByRole("dialog", { name: en.users.created })
      ).not.toBeInTheDocument()
    )
  })

  it("sends no change request when the administrator unticks it", async () => {
    renderDialog()
    const user = await fillTheRest()

    await user.click(
      screen.getByRole("checkbox", { name: en.users.requirePasswordChange })
    )
    await user.click(screen.getByRole("button", { name: en.common.create }))

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
    expect(sentBody().requirePasswordChange).toBe(false)
  })
})

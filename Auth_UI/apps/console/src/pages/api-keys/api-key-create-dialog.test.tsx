import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { act, render, screen } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { beforeEach, describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"

const get = vi.fn()

vi.mock("@authsystem/api/client", () => ({
  api: { GET: (...args: unknown[]) => get(...args), POST: vi.fn() },
}))

import { ApiKeyCreateDialog } from "./api-key-create-dialog"

const APPLICATION = "11111111-1111-1111-1111-111111111111"

const permission = {
  id: "22222222-2222-2222-2222-222222222222",
  applicationId: APPLICATION,
  code: "orders:read",
  name: "Read orders",
  isActive: true,
  canGrant: true,
}

const failed = { error: { status: 503, code: "Http.Unavailable" } }

function renderDialog() {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  })
  render(
    <QueryClientProvider client={client}>
      <ApiKeyCreateDialog
        open
        onOpenChange={vi.fn()}
        applicationId={APPLICATION}
        onCreated={vi.fn()}
      />
    </QueryClientProvider>
  )
  return client
}

describe("ApiKeyCreateDialog: the scopes", () => {
  beforeEach(() => {
    get.mockReset()
  })

  it("keeps the scopes chosen, and what is typed, when a later read of the list fails", async () => {
    get.mockResolvedValueOnce({ data: [permission] })
    const user = userEvent.setup()
    const client = renderDialog()
    await user.click(await screen.findByRole("checkbox"))
    await user.type(screen.getByLabelText("Name"), "Billing")

    get.mockResolvedValue(failed)
    await act(async () => {
      await client.refetchQueries()
      // The page hears of it a tick later.
      await new Promise((done) => setTimeout(done, 10))
    })

    expect(get).toHaveBeenCalledTimes(2)
    expect(screen.getByRole("checkbox")).toBeChecked()
    expect(screen.getByLabelText("Name")).toHaveValue("Billing")
  })

  it("says why there is nothing to choose when the first read fails", async () => {
    get.mockResolvedValue(failed)
    renderDialog()

    expect(await screen.findByRole("alert")).toBeInTheDocument()
    expect(screen.queryByRole("checkbox")).toBeNull()
  })
})

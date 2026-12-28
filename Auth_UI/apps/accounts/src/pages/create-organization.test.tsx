import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { act, render, screen } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import type * as React from "react"
import { MemoryRouter } from "react-router-dom"
import { beforeEach, describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"

const get = vi.fn()

vi.mock("@authsystem/api/client", () => ({
  api: { GET: (...args: unknown[]) => get(...args), POST: vi.fn() },
}))
// The header has its own tests (flow-branding.test.tsx).
vi.mock("@authsystem/auth/flow-branding", () => ({
  useFlowBranding: () => ({ appBranding: { name: "SHOP" }, layout: {} }),
}))
vi.mock("@authsystem/ui/auth-layout", () => ({
  AuthLayout: ({ children }: { children: React.ReactNode }) => (
    <main>{children}</main>
  ),
}))

import { API_BASE_URL } from "@authsystem/api/env"

import { CreateOrganizationPage } from "./create-organization"

const RETURN_TO = `${API_BASE_URL}/api/v1/auth/authorize?client_id=SHOP`
const failed = { error: { status: 503, code: "Http.Unavailable" } }

function renderPage() {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  })
  const query = new URLSearchParams({ returnTo: RETURN_TO })
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[`/create-organization?${query}`]}>
        <CreateOrganizationPage />
      </MemoryRouter>
    </QueryClientProvider>
  )
  return client
}

describe("CreateOrganizationPage: a read that fails", () => {
  beforeEach(() => {
    get.mockReset()
  })

  it("later, keeps the form and the name being typed", async () => {
    get.mockResolvedValueOnce({
      data: {
        canCreate: true,
        limit: 1,
        ownedOrganizations: [],
        email: "jane@one.example",
        emailConfirmed: true,
      },
    })
    const user = userEvent.setup()
    const client = renderPage()
    await user.type(await screen.findByRole("textbox"), "North")

    get.mockResolvedValue(failed)
    await act(async () => {
      await client.refetchQueries()
      // The page hears of it a tick later.
      await new Promise((done) => setTimeout(done, 10))
    })

    expect(get).toHaveBeenCalledTimes(2)
    expect(screen.getByRole("textbox")).toHaveValue("North")
    expect(screen.queryByRole("alert")).toBeNull()
  })

  it("the first time, says so", async () => {
    get.mockResolvedValue(failed)
    renderPage()

    expect(await screen.findByRole("alert")).toBeInTheDocument()
    expect(screen.queryByRole("textbox")).toBeNull()
  })
})

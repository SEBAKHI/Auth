import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { cleanup, render, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"

/**
 * The application dialogs carry the back-channel logout address (OI-155 PR B2),
 * where the server posts the application's logout tokens: the edit dialog shows
 * the stored value and saves an edit, the create dialog sends it, and an
 * emptied field goes out as "" because the API reads null as "leave it as it
 * is" (an older client must not strip it). The API is answered at the typed
 * client.
 */

const get = vi.fn()
const post = vi.fn()
const put = vi.fn()

vi.mock("@authsystem/api/client", () => ({
  api: {
    GET: (...args: unknown[]) => get(...args),
    POST: (...args: unknown[]) => post(...args),
    PUT: (...args: unknown[]) => put(...args),
    DELETE: vi.fn(),
  },
}))

import {
  ApplicationCreateDialog,
  ApplicationEditDialog,
} from "./application-dialogs"

const APP_ID = "22222222-2222-2222-2222-222222222222"
const RECEIVER = "https://crm.example.com/bff/backchannel-logout"
const LABEL = "Back-channel logout URI"

const detail = {
  id: APP_ID,
  code: "CRM",
  name: "Customer Desk",
  baseUrl: "https://crm.example.com",
  initiateLoginUri: null,
  backchannelLogoutUri: RECEIVER,
  isActive: true,
  accessMode: "Everyone",
  allowSelfRegistration: false,
  requireTwoFactor: false,
  requireEmailVerification: false,
  sessionTimeoutMinutes: 60,
  maxConcurrentSessions: 5,
  reauthenticationMaxAgeMinutes: null,
  redirectUris: [],
  postLogoutRedirectUris: [],
  allowedScopes: [],
  allowOrganizationCreation: false,
  organizationCreatorRoleId: null,
}

function ok<T>(data: T) {
  return Promise.resolve({
    data,
    response: new Response(null, { status: 200 }),
  })
}

function renderWithClient(ui: React.ReactElement) {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  })
  return render(<QueryClientProvider client={client}>{ui}</QueryClientProvider>)
}

function renderEdit() {
  return renderWithClient(
    <ApplicationEditDialog
      open
      onOpenChange={() => {}}
      application={{ id: APP_ID, name: "Customer Desk" }}
    />
  )
}

beforeEach(async () => {
  await i18n.changeLanguage("en")
  get.mockImplementation((path: string) =>
    path === "/api/v1/Applications/{id}/roles" ? ok([]) : ok(detail)
  )
  put.mockImplementation(() => ok(detail))
  post.mockImplementation(() => ok(detail))
})

afterEach(() => {
  cleanup()
  vi.clearAllMocks()
})

describe("the back-channel logout address in the application dialogs", () => {
  it("the edit dialog shows the stored address with its hint", async () => {
    renderEdit()

    expect(await screen.findByLabelText(LABEL)).toHaveValue(RECEIVER)
    expect(
      screen.getByText(/Back-channel logout \(OpenID Connect Back-Channel Logout\) means/)
    ).toBeInTheDocument()
  })

  it("the edit dialog saves an edited address, trimmed", async () => {
    const user = userEvent.setup()
    renderEdit()

    const field = await screen.findByLabelText(LABEL)
    await user.clear(field)
    await user.type(field, "  https://crm.example.com/logout  ")
    await user.click(screen.getByRole("button", { name: "Save" }))

    await waitFor(() => expect(put).toHaveBeenCalledTimes(1))
    expect(put.mock.calls[0]?.[1]?.body.backchannelLogoutUri).toBe(
      "https://crm.example.com/logout"
    )
  })

  it("the edit dialog sends the stored address back when it was not touched", async () => {
    const user = userEvent.setup()
    renderEdit()

    await screen.findByLabelText(LABEL)
    await user.click(screen.getByRole("button", { name: "Save" }))

    await waitFor(() => expect(put).toHaveBeenCalledTimes(1))
    expect(put.mock.calls[0]?.[1]?.body.backchannelLogoutUri).toBe(RECEIVER)
  })

  it("the edit dialog removes it with an empty string, never null", async () => {
    const user = userEvent.setup()
    renderEdit()

    await user.clear(await screen.findByLabelText(LABEL))
    await user.click(screen.getByRole("button", { name: "Save" }))

    await waitFor(() => expect(put).toHaveBeenCalledTimes(1))
    expect(put.mock.calls[0]?.[1]?.body.backchannelLogoutUri).toBe("")
  })

  it("the create dialog sends the address", async () => {
    const user = userEvent.setup()
    renderWithClient(<ApplicationCreateDialog open onOpenChange={() => {}} />)

    await user.type(await screen.findByLabelText("Code"), "CRM")
    await user.type(screen.getByLabelText("Name"), "Customer Desk")
    await user.type(screen.getByLabelText(LABEL), RECEIVER)
    await user.click(screen.getByRole("button", { name: "Create" }))

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
    expect(post.mock.calls[0]?.[1]?.body.backchannelLogoutUri).toBe(RECEIVER)
  })

  it("the create dialog sends null when the field is left empty", async () => {
    const user = userEvent.setup()
    renderWithClient(<ApplicationCreateDialog open onOpenChange={() => {}} />)

    await user.type(await screen.findByLabelText("Code"), "CRM")
    await user.type(screen.getByLabelText("Name"), "Customer Desk")
    await user.click(screen.getByRole("button", { name: "Create" }))

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
    expect(post.mock.calls[0]?.[1]?.body.backchannelLogoutUri).toBeNull()
  })
})

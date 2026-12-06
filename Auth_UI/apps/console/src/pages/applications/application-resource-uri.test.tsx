import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { cleanup, render, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { toast } from "sonner"
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"
import { loadPublishedErrorCodes } from "@authsystem/api/published-codes"

/**
 * The application dialogs carry the resource address (OI-293 P1, RFC 8707):
 * sign-in for the application is then accepted only when it names exactly this
 * address. The edit dialog shows the stored value and saves an edit, the create
 * dialog sends it, and an emptied field goes out as "" because the API reads
 * null as "leave it as it is". The address's format and uniqueness are checked
 * on the server only, so the server's refusal is shown on the field. The API is
 * answered at the typed client.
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

const APP_ID = "33333333-3333-3333-3333-333333333333"
const RESOURCE = "https://mcp.example.com/mcp"
const LABEL = "Resource URI (MCP server address)"

const detail = {
  id: APP_ID,
  code: "MCP",
  name: "Assistant Gateway",
  baseUrl: "https://mcp.example.com",
  initiateLoginUri: null,
  // A different address in the neighbouring field, so a wrong binding cannot pass.
  backchannelLogoutUri: "https://mcp.example.com/backchannel-logout",
  resourceUri: RESOURCE,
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

/** A refusal as the client's middleware hands it on: the problem body with its status. */
function refused(status: number, code: string, detailText: string) {
  return Promise.resolve({
    error: { status, code, detail: detailText },
    response: new Response(null, { status }),
  })
}

function renderWithClient(ui: React.ReactElement) {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  })
  return render(<QueryClientProvider client={client}>{ui}</QueryClientProvider>)
}

function renderEdit() {
  return renderWithClient(
    <ApplicationEditDialog
      open
      onOpenChange={() => {}}
      application={{ id: APP_ID, name: "Assistant Gateway" }}
    />
  )
}

beforeAll(async () => {
  // The published code map, as readProblem awaits it before any code is judged.
  await loadPublishedErrorCodes()
})

beforeEach(async () => {
  await i18n.changeLanguage("en")
  get.mockImplementation((path: string) =>
    path === "/api/v1/Applications/{id}/roles" ? ok([]) : ok(detail)
  )
  put.mockImplementation(() => ok(detail))
  post.mockImplementation(() => ok(detail))
})

let toastError: ReturnType<typeof vi.spyOn>

beforeEach(() => {
  toastError = vi.spyOn(toast, "error")
})

afterEach(() => {
  cleanup()
  vi.restoreAllMocks()
  vi.clearAllMocks()
})

describe("the resource address in the application dialogs", () => {
  it("the edit dialog shows the stored address with its hint", async () => {
    renderEdit()

    expect(await screen.findByLabelText(LABEL)).toHaveValue(RESOURCE)
    expect(
      screen.getByText(/The resource URI \(RFC 8707 resource indicator\) is the address/)
    ).toBeInTheDocument()
  })

  it("the edit dialog saves an edited address, trimmed, once the person confirms", async () => {
    const user = userEvent.setup()
    renderEdit()

    const field = await screen.findByLabelText(LABEL)
    await user.clear(field)
    await user.type(field, "  https://mcp.example.com/v2/mcp  ")
    await user.click(screen.getByRole("button", { name: "Save" }))

    // OI-293 P5 (C12): a changed address ends every session of the application, so it is asked first.
    const confirm = await screen.findByRole("alertdialog")
    expect(confirm).toHaveTextContent("Save a new resource URI for Assistant Gateway?")
    expect(confirm).toHaveTextContent(
      "Saving it ends every session of this application: everyone signed in to it must sign in again, and every sign-in must then name exactly this address."
    )
    expect(put).not.toHaveBeenCalled()
    await user.click(screen.getByRole("button", { name: "Save and end sessions" }))

    await waitFor(() => expect(put).toHaveBeenCalledTimes(1))
    expect(put.mock.calls[0]?.[1]?.body.resourceUri).toBe(
      "https://mcp.example.com/v2/mcp"
    )
  })

  it("the edit dialog sends nothing when the person cancels the new address", async () => {
    const user = userEvent.setup()
    renderEdit()

    const field = await screen.findByLabelText(LABEL)
    await user.clear(field)
    await user.type(field, "https://mcp.example.com/v2/mcp")
    await user.click(screen.getByRole("button", { name: "Save" }))
    await screen.findByRole("alertdialog")
    await user.click(screen.getByRole("button", { name: "Cancel" }))

    await waitFor(() => expect(screen.queryByRole("alertdialog")).toBeNull())
    expect(put).not.toHaveBeenCalled()
  })

  it("the edit dialog asks before setting an address on an application that had none", async () => {
    get.mockImplementation((path: string) =>
      path === "/api/v1/Applications/{id}/roles" ? ok([]) : ok({ ...detail, resourceUri: null })
    )
    const user = userEvent.setup()
    renderEdit()

    const field = await screen.findByLabelText(LABEL)
    await waitFor(() => expect(field).toHaveValue(""))
    await user.type(field, RESOURCE)
    await user.click(screen.getByRole("button", { name: "Save" }))

    expect(await screen.findByRole("alertdialog")).toBeInTheDocument()
    expect(put).not.toHaveBeenCalled()
  })

  it("the edit dialog sends the stored address back when it was not touched", async () => {
    const user = userEvent.setup()
    renderEdit()

    await screen.findByLabelText(LABEL)
    await user.click(screen.getByRole("button", { name: "Save" }))

    await waitFor(() => expect(put).toHaveBeenCalledTimes(1))
    expect(put.mock.calls[0]?.[1]?.body.resourceUri).toBe(RESOURCE)
    // Unchanged: no session ends, so nothing is asked.
    expect(screen.queryByRole("alertdialog")).toBeNull()
  })

  it("the edit dialog removes it with an empty string, never null", async () => {
    const user = userEvent.setup()
    renderEdit()

    await user.clear(await screen.findByLabelText(LABEL))
    await user.click(screen.getByRole("button", { name: "Save" }))

    await waitFor(() => expect(put).toHaveBeenCalledTimes(1))
    expect(put.mock.calls[0]?.[1]?.body.resourceUri).toBe("")
    // Cleared: no session ends, so nothing is asked.
    expect(screen.queryByRole("alertdialog")).toBeNull()
  })

  it("the create dialog sends the address", async () => {
    const user = userEvent.setup()
    renderWithClient(<ApplicationCreateDialog open onOpenChange={() => {}} />)

    await user.type(await screen.findByLabelText("Code"), "MCP")
    await user.type(screen.getByLabelText("Name"), "Assistant Gateway")
    await user.type(screen.getByLabelText(LABEL), RESOURCE)
    await user.click(screen.getByRole("button", { name: "Create" }))

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
    expect(post.mock.calls[0]?.[1]?.body.resourceUri).toBe(RESOURCE)
  })

  it("the create dialog sends null when the field is left empty", async () => {
    const user = userEvent.setup()
    renderWithClient(<ApplicationCreateDialog open onOpenChange={() => {}} />)

    await user.type(await screen.findByLabelText("Code"), "MCP")
    await user.type(screen.getByLabelText("Name"), "Assistant Gateway")
    await user.click(screen.getByRole("button", { name: "Create" }))

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
    expect(post.mock.calls[0]?.[1]?.body.resourceUri).toBeNull()
  })

  it("the edit dialog shows the server's refusal of the address on the field", async () => {
    const sentence = "The resource URI must be an absolute https URL."
    put.mockImplementation(() =>
      refused(400, "Application.ResourceUriInvalid", sentence)
    )
    const user = userEvent.setup()
    renderEdit()

    const field = await screen.findByLabelText(LABEL)
    expect(field).not.toHaveAttribute("aria-invalid", "true")
    await user.click(screen.getByRole("button", { name: "Save" }))

    await waitFor(() => expect(field).toHaveAttribute("aria-invalid", "true"))
    expect(field).toHaveAccessibleDescription(expect.stringContaining(sentence))
    expect(toastError).toHaveBeenCalledWith(sentence)
  })

  it("the create dialog shows an address another application has on the field", async () => {
    const sentence = "Another application already has this resource URI."
    post.mockImplementation(() =>
      refused(409, "Application.ResourceUriInUse", sentence)
    )
    const user = userEvent.setup()
    renderWithClient(<ApplicationCreateDialog open onOpenChange={() => {}} />)

    await user.type(await screen.findByLabelText("Code"), "MCP")
    await user.type(screen.getByLabelText("Name"), "Assistant Gateway")
    const field = screen.getByLabelText(LABEL)
    await user.type(field, RESOURCE)
    await user.click(screen.getByRole("button", { name: "Create" }))

    await waitFor(() => expect(field).toHaveAttribute("aria-invalid", "true"))
    expect(field).toHaveAccessibleDescription(expect.stringContaining(sentence))
    expect(toastError).toHaveBeenCalledWith(sentence)
  })

  it("a refusal of another field leaves the address field alone", async () => {
    put.mockImplementation(() =>
      refused(400, "Application.BackchannelLogoutUriInvalid", "Not this field.")
    )
    const user = userEvent.setup()
    renderEdit()

    const field = await screen.findByLabelText(LABEL)
    await user.click(screen.getByRole("button", { name: "Save" }))

    // The failure was handled (its toast is up), and the address field was left alone.
    await waitFor(() => expect(toastError).toHaveBeenCalledWith("Not this field."))
    expect(field).not.toHaveAttribute("aria-invalid", "true")
  })
})

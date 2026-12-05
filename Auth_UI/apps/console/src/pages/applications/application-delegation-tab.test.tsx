import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"

const get = vi.fn()
const put = vi.fn()
const del = vi.fn()
const hasPermission = vi.fn<(permission: string) => boolean>(() => true)

vi.mock("@authsystem/api/client", () => ({
  api: {
    GET: (...args: unknown[]) => get(...args),
    POST: vi.fn(),
    PUT: (...args: unknown[]) => put(...args),
    DELETE: (...args: unknown[]) => del(...args),
  },
}))

vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({ hasPermission }),
}))

const toastError = vi.fn()
vi.mock("sonner", () => ({
  toast: { success: vi.fn(), error: (...args: unknown[]) => toastError(...args) },
}))

import { ApplicationDelegationTab } from "./application-delegation-tab"

const APP_ID = "11111111-1111-1111-1111-111111111111"
const ASSISTANT = "22222222-2222-2222-2222-222222222222"
const HELPER = "33333333-3333-3333-3333-333333333333"
const FORMER = "44444444-4444-4444-4444-444444444444"
const PATH = "/api/v1/applications/{applicationId}/delegation-actors/{actorId}"

const actors = [
  { applicationId: ASSISTANT, code: "ASSISTANT", name: "Assistant", isOpen: false, isActor: true },
  { applicationId: HELPER, code: "HELPER", name: "Helper", isOpen: true, isActor: true },
  { applicationId: FORMER, code: "OLD", name: "Old server", isOpen: true, isActor: false },
]

function renderTab(reauthenticationWindowSet = false) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(
    <QueryClientProvider client={client}>
      <ApplicationDelegationTab appId={APP_ID} reauthenticationWindowSet={reauthenticationWindowSet} />
    </QueryClientProvider>
  )
}

const switchFor = (name: string) =>
  screen.findByRole("switch", {
    name: `Let ${name} act for signed-in users here (OAuth token exchange)`,
  })

describe("application delegated access", () => {
  beforeEach(async () => {
    get.mockReset()
    put.mockReset()
    del.mockReset()
    hasPermission.mockReset()
    hasPermission.mockReturnValue(true)
    toastError.mockReset()
    get.mockResolvedValue({ data: actors })
    put.mockResolvedValue({ data: undefined, error: undefined })
    del.mockResolvedValue({ data: undefined, error: undefined })
    await i18n.changeLanguage("en")
  })

  afterEach(() => cleanup())

  it("reads the list of this application, and shows one switch per actor in its state", async () => {
    renderTab()

    expect(await switchFor("Assistant")).not.toBeChecked()
    expect(await switchFor("Helper")).toBeChecked()
    expect(await switchFor("Old server")).toBeChecked()
    expect(screen.getAllByRole("switch")).toHaveLength(3)
    expect(get).toHaveBeenCalledWith("/api/v1/applications/{applicationId}/delegation-actors", {
      params: { path: { applicationId: APP_ID } },
    })
  })

  it("opens with PUT and closes with DELETE, each on the actor's own address", async () => {
    const user = userEvent.setup()
    renderTab()

    await user.click(await switchFor("Assistant"))
    await waitFor(() => expect(put).toHaveBeenCalledTimes(1))
    expect(put).toHaveBeenCalledWith(PATH, { params: { path: { applicationId: APP_ID, actorId: ASSISTANT } } })
    expect(del).not.toHaveBeenCalled()

    await waitFor(async () => expect(await switchFor("Helper")).toBeEnabled())
    await user.click(await switchFor("Helper"))
    await waitFor(() => expect(del).toHaveBeenCalledTimes(1))
    expect(del).toHaveBeenCalledWith(PATH, { params: { path: { applicationId: APP_ID, actorId: HELPER } } })
    expect(put).toHaveBeenCalledTimes(1)
  })

  it("sends one request when a switch is flipped twice before the first answer", async () => {
    let answer: (value: { data: undefined; error: undefined }) => void = () => {}
    put.mockReturnValue(new Promise((resolve) => (answer = resolve)))
    renderTab()

    const assistant = await switchFor("Assistant")
    fireEvent.click(assistant)
    fireEvent.click(assistant)
    answer({ data: undefined, error: undefined })

    await waitFor(() => expect(get).toHaveBeenCalledTimes(2))
    expect(put).toHaveBeenCalledTimes(1)
    expect(del).not.toHaveBeenCalled()
  })

  it("keeps the switches disabled until the list is read again", async () => {
    const user = userEvent.setup()
    let reread: (value: { data: typeof actors }) => void = () => {}
    renderTab()

    const assistant = await switchFor("Assistant")
    get.mockReturnValue(new Promise((resolve) => (reread = resolve)))
    await user.click(assistant)
    await waitFor(() => expect(get).toHaveBeenCalledTimes(2))
    expect(await switchFor("Helper")).toBeDisabled()

    reread({ data: actors })
    await waitFor(async () => expect(await switchFor("Helper")).toBeEnabled())
  })

  it("reads the stored state again after a change", async () => {
    const user = userEvent.setup()
    renderTab()

    await user.click(await switchFor("Assistant"))
    await waitFor(() => expect(get).toHaveBeenCalledTimes(2))
  })

  it("lets a row that can no longer act be closed, says why, and never offers to open it", async () => {
    const user = userEvent.setup()
    get.mockResolvedValue({ data: [{ ...actors[2] }] })
    renderTab()

    const former = await switchFor("Old server")
    expect(former).toBeEnabled()
    expect(screen.getByText(/It can no longer act/)).toBeInTheDocument()
    await user.click(former)
    await waitFor(() => expect(del).toHaveBeenCalledTimes(1))

    cleanup()
    get.mockResolvedValue({ data: [{ ...actors[2], isOpen: false }] })
    renderTab()
    expect(await switchFor("Old server")).toBeDisabled()
  })

  it("is read-only without applications:update, and says so", async () => {
    hasPermission.mockImplementation((permission) => permission !== "applications:update")
    renderTab()

    for (const name of ["Assistant", "Helper", "Old server"]) {
      expect(await switchFor(name)).toBeDisabled()
    }
    expect(screen.getByText("Only someone who may edit applications can change these switches.")).toBeInTheDocument()
  })

  it("while the application demands a recent sign-in, explains why it cannot be opened and still lets open switches close", async () => {
    const user = userEvent.setup()
    renderTab(true)

    expect(await screen.findByText(/demands a recent sign-in/)).toBeInTheDocument()
    expect(await switchFor("Assistant")).toBeDisabled()
    const helper = await switchFor("Helper")
    expect(helper).toBeEnabled()
    await user.click(helper)
    await waitFor(() => expect(del).toHaveBeenCalledTimes(1))
    expect(put).not.toHaveBeenCalled()
  })

  it("shows no window notice when the application has no window", async () => {
    renderTab(false)

    await switchFor("Assistant")
    expect(screen.queryByText(/demands a recent sign-in/)).not.toBeInTheDocument()
  })

  it("says where actors come from when there is none", async () => {
    get.mockResolvedValue({ data: [] })
    renderTab()

    expect(await screen.findByText("No application can act for users yet")).toBeInTheDocument()
    expect(screen.getByText(/once it holds a delegation key/)).toBeInTheDocument()
    expect(screen.queryAllByRole("switch")).toHaveLength(0)
  })

  it("shows the server's refusal and keeps the stored state", async () => {
    const user = userEvent.setup()
    put.mockResolvedValue({
      data: undefined,
      error: { status: 409, code: "Application.DelegationBlockedByReauthenticationWindow" },
    })
    renderTab()

    await user.click(await switchFor("Assistant"))
    await waitFor(() => expect(put).toHaveBeenCalledTimes(1))
    await waitFor(() => expect(get).toHaveBeenCalledTimes(2))
    expect(await switchFor("Assistant")).not.toBeChecked()
    await waitFor(() => expect(toastError).toHaveBeenCalledTimes(1))
    // The 409's own feedback, not an empty toast.
    expect(String(toastError.mock.calls[0]?.[0] ?? "").trim()).not.toBe("")
  })
})

import { existsSync, readFileSync } from "node:fs"
import { dirname, join } from "node:path"

import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react"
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

import {
  ApplicationDelegationTab,
  REQUESTS_PER_MINUTE_DEFAULT,
  REQUESTS_PER_MINUTE_MAX,
  REQUESTS_PER_MINUTE_MIN,
} from "./application-delegation-tab"

const APP_ID = "11111111-1111-1111-1111-111111111111"
const ASSISTANT = "22222222-2222-2222-2222-222222222222"
const HELPER = "33333333-3333-3333-3333-333333333333"
const FORMER = "44444444-4444-4444-4444-444444444444"
const PATH = "/api/v1/applications/{applicationId}/delegation-actors/{actorId}"

const actors = [
  { applicationId: ASSISTANT, code: "ASSISTANT", name: "Assistant", isOpen: false, isActor: true },
  { applicationId: HELPER, code: "HELPER", name: "Helper", isOpen: true, isActor: true, requestsPerMinutePerPerson: 60 },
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

// ===== OI-309: the rate limit of an open row =====

const LIMIT_PATH = "/api/v1/applications/{applicationId}/delegation-actors/{actorId}/request-limit"

/** The request-limit PUTs, apart from the switch's own PUTs. */
const limitPuts = () => put.mock.calls.filter(([path]) => path === LIMIT_PATH)

describe("application delegated access, rate limit", () => {
  beforeEach(async () => {
    get.mockReset()
    put.mockReset()
    del.mockReset()
    hasPermission.mockReset()
    hasPermission.mockReturnValue(true)
    toastError.mockReset()
    get.mockResolvedValue({ data: actors })
    put.mockResolvedValue({ data: undefined, error: undefined })
    await i18n.changeLanguage("en")
  })

  afterEach(() => cleanup())

  it("shows an open row's limit, says when an open row has none, and shows nothing on a closed row", async () => {
    renderTab()

    expect(await screen.findByText("Rate limit: 60 requests per minute per person")).toBeInTheDocument()
    // Old server is open without a limit: the API leaves the member out.
    expect(screen.getByText("No rate limit")).toBeInTheDocument()
    // Assistant is closed: two open rows, two limit lines, two buttons.
    expect(screen.getAllByText(/^Rate limit: |^No rate limit$/)).toHaveLength(2)
    expect(screen.getAllByRole("button", { name: /^Change the rate limit of / })).toHaveLength(2)
    expect(screen.queryByRole("button", { name: "Change the rate limit of Assistant" })).not.toBeInTheDocument()
  })

  it("says in every language that opening starts at the default limit, and shows the limit line", async () => {
    for (const language of ["en", "ar", "tr", "fr", "zh", "ur", "fa"]) {
      await i18n.changeLanguage(language)
      const { container, unmount } = renderTab()
      await screen.findAllByRole("switch")

      const text = container.textContent ?? ""
      expect(text, language).not.toMatch(/applications\.delegation\./)
      // The switch hint of each actor row names the starting limit, and the open
      // row with a limit names its own: three hints and one line carry 60.
      expect(text.split(String(REQUESTS_PER_MINUTE_DEFAULT)).length - 1, language).toBeGreaterThanOrEqual(3)
      expect(text, language).toContain(i18n.t("applications.delegation.rateLimit", { limit: "60" }))
      expect(text, language).toContain(i18n.t("applications.delegation.noRateLimit"))
      unmount()
    }
  })

  it("is shown without a button to someone who may not edit applications", async () => {
    hasPermission.mockImplementation((permission) => permission !== "applications:update")
    renderTab()

    expect(await screen.findByText("Rate limit: 60 requests per minute per person")).toBeInTheDocument()
    expect(screen.queryAllByRole("button", { name: /rate limit/i })).toHaveLength(0)
  })

  it("changes it in a dialog with a title, sends the new limit, and reads the list again", async () => {
    const user = userEvent.setup()
    renderTab()

    await user.click(await screen.findByRole("button", { name: "Change the rate limit of Helper" }))
    const dialog = await screen.findByRole("dialog", { name: "Rate limit for Helper" })
    const input = within(dialog).getByRole("textbox", { name: "Rate limit" })
    expect(input).toHaveValue("60")
    expect(within(dialog).getByText("requests per minute, per person")).toBeInTheDocument()
    expect(within(dialog).getByText(/within 5 minutes/)).toBeInTheDocument()
    expect(within(dialog).getByText(/Closing the switch forgets the number/)).toBeInTheDocument()

    await user.clear(input)
    await user.type(input, "7")
    await user.click(within(dialog).getByRole("button", { name: "Save" }))

    await waitFor(() => expect(limitPuts()).toHaveLength(1))
    expect(limitPuts()[0]).toEqual([
      LIMIT_PATH,
      { params: { path: { applicationId: APP_ID, actorId: HELPER } }, body: { requestsPerMinutePerPerson: 7 } },
    ])
    await waitFor(() => expect(get).toHaveBeenCalledTimes(2))
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument())
  })

  it("sends null when the field is left empty: no limit", async () => {
    const user = userEvent.setup()
    renderTab()

    await user.click(await screen.findByRole("button", { name: "Change the rate limit of Helper" }))
    const dialog = await screen.findByRole("dialog", { name: "Rate limit for Helper" })
    await user.clear(within(dialog).getByRole("textbox", { name: "Rate limit" }))
    await user.click(within(dialog).getByRole("button", { name: "Save" }))

    await waitFor(() => expect(limitPuts()).toHaveLength(1))
    expect(limitPuts()[0]?.[1]).toMatchObject({ body: { requestsPerMinutePerPerson: null } })
  })

  it.each(["0", "100001", "-1", "2.5", "abc"])("refuses %s before sending anything", async (value) => {
    const user = userEvent.setup()
    renderTab()

    await user.click(await screen.findByRole("button", { name: "Change the rate limit of Helper" }))
    const dialog = await screen.findByRole("dialog", { name: "Rate limit for Helper" })
    const input = within(dialog).getByRole("textbox", { name: "Rate limit" })
    await user.clear(input)
    await user.type(input, value)
    await user.click(within(dialog).getByRole("button", { name: "Save" }))

    expect(
      await within(dialog).findByText("Enter a whole number from 1 to 100,000, or leave it empty for no limit.")
    ).toBeInTheDocument()
    expect(input).toHaveAttribute("aria-invalid", "true")
    expect(limitPuts()).toHaveLength(0)
  })

  it("accepts the bounds themselves", async () => {
    const user = userEvent.setup()
    renderTab()

    for (const value of ["1", "100000"]) {
      await user.click(await screen.findByRole("button", { name: "Change the rate limit of Helper" }))
      const dialog = await screen.findByRole("dialog", { name: "Rate limit for Helper" })
      const input = within(dialog).getByRole("textbox", { name: "Rate limit" })
      await user.clear(input)
      await user.type(input, value)
      await user.click(within(dialog).getByRole("button", { name: "Save" }))
      await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument())
    }

    expect(limitPuts().map(([, options]) => (options as { body: unknown }).body)).toEqual([
      { requestsPerMinutePerPerson: 1 },
      { requestsPerMinutePerPerson: 100000 },
    ])
  })

  it("shows the server's refusal when the pair was closed meanwhile, and reads the list again", async () => {
    const user = userEvent.setup()
    put.mockResolvedValue({ data: undefined, error: { status: 409, code: "Application.DelegationNotOpen" } })
    renderTab()

    await user.click(await screen.findByRole("button", { name: "Change the rate limit of Helper" }))
    const dialog = await screen.findByRole("dialog", { name: "Rate limit for Helper" })
    await user.click(within(dialog).getByRole("button", { name: "Save" }))

    await waitFor(() => expect(toastError).toHaveBeenCalledTimes(1))
    expect(String(toastError.mock.calls[0]?.[0] ?? "").trim()).not.toBe("")
    await waitFor(() => expect(get).toHaveBeenCalledTimes(2))
    // The dialog could only fail again: it closes, and the list shows the row as it is now.
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument())
  })

  it("keeps the dialog open on any other refusal, so the value can be corrected", async () => {
    const user = userEvent.setup()
    put.mockResolvedValue({ data: undefined, error: { status: 400, code: "Application.DelegationRequestLimitInvalid" } })
    renderTab()

    await user.click(await screen.findByRole("button", { name: "Change the rate limit of Helper" }))
    const dialog = await screen.findByRole("dialog", { name: "Rate limit for Helper" })
    await user.click(within(dialog).getByRole("button", { name: "Save" }))

    await waitFor(() => expect(toastError).toHaveBeenCalledTimes(1))
    await waitFor(() => expect(get).toHaveBeenCalledTimes(2))
    expect(screen.getByRole("dialog", { name: "Rate limit for Helper" })).toBeInTheDocument()
  })

  it.each([
    ["tr", "100.000", 100000],
    ["fr", "100\u202f000", 100000],
    ["fr", "100 000", 100000],
    ["en", "1,000", 1000],
    ["en", "6,000", 6000],
    ["fa", "\u06f6\u06f0", 60],
    ["ar", "\u0667", 7],
    ["ar", "\u0666\u0660", 60],
  ])("in %s, reads %s the way the hint writes numbers", async (language, typed, sent) => {
    const user = userEvent.setup()
    await i18n.changeLanguage(language)
    renderTab()

    const change = i18n.t("applications.delegation.changeRateLimitFor", { name: "Helper" })
    await user.click(await screen.findByRole("button", { name: change }))
    const dialog = await screen.findByRole("dialog")
    const input = within(dialog).getByRole("textbox")
    await user.clear(input)
    await user.type(input, typed)
    await user.click(within(dialog).getByRole("button", { name: i18n.t("common.save") }))

    await waitFor(() => expect(limitPuts()).toHaveLength(1))
    expect(limitPuts()[0]?.[1]).toMatchObject({ body: { requestsPerMinutePerPerson: sent } })
  })

  it.each([
    ["en", "1,5"],
    ["en", "6,0"],
    ["en", "6 0"],
    ["tr", "2.5"],
    ["tr", "6.0"],
  ])("in %s, refuses %s before sending: a mistyped decimal is never read ten times higher", async (language, typed) => {
    const user = userEvent.setup()
    await i18n.changeLanguage(language)
    renderTab()

    const change = i18n.t("applications.delegation.changeRateLimitFor", { name: "Helper" })
    await user.click(await screen.findByRole("button", { name: change }))
    const dialog = await screen.findByRole("dialog")
    const input = within(dialog).getByRole("textbox")
    await user.clear(input)
    await user.type(input, typed)
    await user.click(within(dialog).getByRole("button", { name: i18n.t("common.save") }))

    await waitFor(() => expect(input).toHaveAttribute("aria-invalid", "true"))
    expect(limitPuts()).toHaveLength(0)
  })

  it("closes only after the list was read again, so reopening shows the stored value", async () => {
    const user = userEvent.setup()
    renderTab()
    await user.click(await screen.findByRole("button", { name: "Change the rate limit of Helper" }))
    const dialog = await screen.findByRole("dialog", { name: "Rate limit for Helper" })
    const input = within(dialog).getByRole("textbox", { name: "Rate limit" })

    // The list's second read is held, as a slow network would hold it.
    let reread: (value: { data: typeof actors }) => void = () => {}
    get.mockReturnValueOnce(new Promise((resolve) => (reread = resolve)))
    await user.clear(input)
    await user.type(input, "7")
    await user.click(within(dialog).getByRole("button", { name: "Save" }))
    await waitFor(() => expect(get).toHaveBeenCalledTimes(2))

    expect(screen.getByRole("dialog", { name: "Rate limit for Helper" })).toBeInTheDocument()
    // Pending: the Save button carries its spinner and stays disabled.
    expect(within(dialog).getByRole("button", { name: /Save/ })).toBeDisabled()

    reread({ data: actors.map((row) => (row.applicationId === HELPER ? { ...row, requestsPerMinutePerPerson: 7 } : row)) })
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument())

    await user.click(await screen.findByRole("button", { name: "Change the rate limit of Helper" }))
    const reopened = await screen.findByRole("dialog", { name: "Rate limit for Helper" })
    expect(within(reopened).getByRole("textbox", { name: "Rate limit" })).toHaveValue("7")
  })

  it("a save that lands after its dialog was dismissed never closes the next dialog", async () => {
    const user = userEvent.setup()
    let answer: (value: { data: undefined; error: undefined }) => void = () => {}
    put.mockReturnValueOnce(new Promise((resolve) => (answer = resolve)))
    renderTab()

    await user.click(await screen.findByRole("button", { name: "Change the rate limit of Helper" }))
    const first = await screen.findByRole("dialog", { name: "Rate limit for Helper" })
    const input = within(first).getByRole("textbox", { name: "Rate limit" })
    await user.clear(input)
    await user.type(input, "7")
    await user.click(within(first).getByRole("button", { name: "Save" }))
    await waitFor(() => expect(limitPuts()).toHaveLength(1))

    // Dismissed while the save is pending: the form is changed, so the discard prompt asks first.
    await user.keyboard("{Escape}")
    await user.click(await screen.findByRole("button", { name: "Discard" }))
    await waitFor(() => expect(screen.queryByRole("dialog", { name: "Rate limit for Helper" })).not.toBeInTheDocument())

    await user.click(await screen.findByRole("button", { name: "Change the rate limit of Old server" }))
    const second = await screen.findByRole("dialog", { name: "Rate limit for Old server" })
    await user.type(within(second).getByRole("textbox", { name: "Rate limit" }), "5")

    answer({ data: undefined, error: undefined })
    await waitFor(() => expect(get).toHaveBeenCalledTimes(2))

    const still = screen.getByRole("dialog", { name: "Rate limit for Old server" })
    expect(within(still).getByRole("textbox", { name: "Rate limit" })).toHaveValue("5")
  })
})

/**
 * The console words the hints and spares a round trip with the pair's rule; the
 * rule itself is `ApplicationDelegationGrant.cs`'s. This reads that file and
 * holds the two sides equal, so a bound changed server-side fails here instead
 * of shipping a dialog that refuses what the API accepts.
 */
function grantSource(): string {
  let dir = process.cwd()
  for (let i = 0; i < 8; i++) {
    const candidate = join(dir, "Auth/Auth.Domain/Entities/ApplicationDelegationGrant.cs")
    if (existsSync(candidate)) return readFileSync(candidate, "utf8")
    dir = dirname(dir)
  }
  throw new Error("ApplicationDelegationGrant.cs not found above " + process.cwd())
}

describe("the rate-limit rule, as the server states it", () => {
  it("has the same least, greatest and starting values as ApplicationDelegationGrant.cs", () => {
    const source = grantSource()
    const constant = (name: string) => {
      const match = source.match(new RegExp(`public const int ${name} = ([\\d_]+);`))
      expect(match, name).not.toBeNull()
      return Number((match?.[1] ?? "").replaceAll("_", ""))
    }

    expect(constant("MinRequestsPerMinutePerPerson")).toBe(REQUESTS_PER_MINUTE_MIN)
    expect(constant("MaxRequestsPerMinutePerPerson")).toBe(REQUESTS_PER_MINUTE_MAX)
    expect(constant("DefaultRequestsPerMinutePerPerson")).toBe(REQUESTS_PER_MINUTE_DEFAULT)
  })
})

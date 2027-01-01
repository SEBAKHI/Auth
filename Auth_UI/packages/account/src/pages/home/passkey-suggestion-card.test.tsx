import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { MemoryRouter } from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"

/**
 * OI-357: the account's home suggests a first passkey under the applications (G5), adds it in
 * place (G6) and shares «Don't ask again on this device» with the offer after a sign-in (G7).
 *
 * Deliberate breaks, each verified red: every condition of the card left out in turn; the account
 * read before the device answered; the card tied to the account alone once «Add» was pressed (T6);
 * the sentence for an administrator left out (T7); the focus given to nothing (T8); the third
 * button storing nothing (T9).
 */

const mocks = vi.hoisted(() => ({
  get: vi.fn(),
  post: vi.fn(),
  platformAvailable: vi.fn(),
  loadWebAuthn: vi.fn(),
  startRegistration: vi.fn(),
  toastSuccess: vi.fn(),
  signInOptions: { passkeySignInOffered: true } as { passkeySignInOffered?: boolean } | null,
  permissions: [] as string[],
}))

vi.mock("@authsystem/api/env", () => ({ API_BASE_URL: "https://api.example.com" }))
vi.mock("@authsystem/api/client", () => ({
  api: { GET: mocks.get, POST: mocks.post },
  refreshSessionNow: () => Promise.resolve(true),
}))
vi.mock("@authsystem/ui/branding", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@authsystem/ui/branding")>()),
  useSignInOptions: () => mocks.signInOptions,
}))
vi.mock("@authsystem/auth/passkey/webauthn", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@authsystem/auth/passkey/webauthn")>()),
  loadWebAuthn: mocks.loadWebAuthn,
  platformAuthenticatorAvailable: mocks.platformAvailable,
}))
vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({ logout: vi.fn(), permissions: mocks.permissions, mfaRequirement: "none" }),
}))
vi.mock("sonner", () => ({ toast: { success: mocks.toastSuccess, error: vi.fn() } }))

const ME_PATH = "/api/v1/Users/me"
const PROOFS_PATH = "/api/v1/auth/reauthentication"
const PROOFS = { passkey: false, password: true, emailCode: false, secondStep: "None", canProveInPlace: true }
const OPTIONS_PATH = "/api/v1/auth/passkeys/registration/options"
const ME = {
  id: "u-1",
  email: "person@example.test",
  passkeyCount: 0,
  emailCodeAvailable: true,
  qualifyingMfa: false,
  totpEnabled: false,
}
const REGISTRATION = {
  options: { challenge: "r1", rp: { id: "localhost", name: "Example" }, user: { id: "aGFuZGxl" } },
  expiresAt: "2099-01-01T00:00:00Z",
  emailCodeRequired: false,
}
const CREATED = { id: "cred-new", rawId: "cred-new", type: "public-key" }

const response = (status: number) => ({ status, ok: status < 300, headers: new Headers() })
const ok = (data: unknown) => ({ data, error: undefined, response: response(200) })
const problem = (status: number, code: string) => ({
  data: undefined,
  error: { status, code, detail: `server sentence for ${code}` },
  response: response(status),
})

let client: QueryClient
let account: unknown

/** «Passkeys answered off» lives as long as its module: each test loads the page afresh. */
async function renderPage(cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })) {
  await (await import("@authsystem/api/published-codes")).loadPublishedErrorCodes()
  const { MyApplicationsPage } = await import("./my-applications-page")
  client = cache
  const view = render(
    <QueryClientProvider client={client}>
      <MemoryRouter>
        <MyApplicationsPage />
      </MemoryRouter>
    </QueryClientProvider>
  )
  await screen.findByText(i18n.t("myApplications.emptyTitle"))
  return view
}

const card = () => screen.findByTestId("passkey-suggestion")
const addButton = () => screen.getByRole("button", { name: i18n.t("auth.passkeyOffer.add") })
const dontAsk = () => screen.getByRole("button", { name: i18n.t("auth.passkeyOffer.dontAsk") })
const pageHeader = () => screen.getByRole("group", { name: i18n.t("myApplications.title") })
const meReads = () => mocks.get.mock.calls.filter(([path]) => path === ME_PATH).length
/** What was answered is on the screen: the query tells its readers a moment after the answer. */
const settled = () => act(async () => new Promise((resolve) => setTimeout(resolve, 50)))
const declinedHere = () => window.localStorage.getItem("auth.passkeyOffer.off")

async function openDialog() {
  await userEvent.click(addButton())
  return screen.findByRole("dialog", { name: i18n.t("profile.passkeys.addTitle") })
}

beforeEach(() => {
  vi.resetModules()
  vi.stubGlobal("PublicKeyCredential", function PublicKeyCredential() {})
  account = ok(ME)
  mocks.get.mockReset().mockImplementation((path: string) =>
    Promise.resolve(
      path === ME_PATH ? account : ok(path === PROOFS_PATH ? PROOFS : [])
    )
  )
  mocks.post.mockReset().mockImplementation((path: string) =>
    Promise.resolve(ok(path === OPTIONS_PATH ? REGISTRATION : { id: "p-1", name: "Laptop" }))
  )
  mocks.platformAvailable.mockReset().mockResolvedValue(true)
  mocks.startRegistration.mockReset().mockResolvedValue(CREATED)
  mocks.loadWebAuthn.mockReset().mockResolvedValue({
    startRegistration: mocks.startRegistration,
    WebAuthnAbortService: { cancelCeremony: vi.fn() },
  })
  mocks.toastSuccess.mockReset()
  mocks.signInOptions = { passkeySignInOffered: true }
  mocks.permissions = []
  window.localStorage.clear()
})

afterEach(() => {
  vi.unstubAllGlobals()
})

describe("who the card is for (G5)", () => {
  it("suggests a passkey in the offer's own words, under the applications", async () => {
    await renderPage()

    const shown = await card()
    expect(shown).toHaveTextContent(i18n.t("auth.passkeyOffer.title"))
    expect(shown).toHaveTextContent(i18n.t("auth.passkeyOffer.body"))
    expect(within(shown).getAllByRole("button").map((button) => button.textContent)).toEqual([
      i18n.t("auth.passkeyOffer.add"),
      i18n.t("auth.passkeyOffer.dontAsk"),
    ])
    const applications = screen.getByText(i18n.t("myApplications.emptyTitle"))
    expect(
      applications.compareDocumentPosition(shown) & Node.DOCUMENT_POSITION_FOLLOWING
    ).toBeTruthy()
  })

  it("shows for an account that can add one with its app, email off", async () => {
    account = ok({ ...ME, emailCodeAvailable: false, qualifyingMfa: true })
    await renderPage()

    expect(await card()).toBeInTheDocument()
  })

  // What it asks, the cheap first: the device (times asked), then the account (times read).
  it.each([
    ["passkeys do not run", 0, 0, () => void (mocks.signInOptions = { passkeySignInOffered: false })],
    ["the deployment has not said", 0, 0, () => void (mocks.signInOptions = null)],
    ["this browser asked not to be asked", 0, 0, () => window.localStorage.setItem("auth.passkeyOffer.off", "1")],
    ["a passkey request on this page answered 404", 0, 0, async () => {
      (await import("@authsystem/auth/passkey/passkey-offer")).notePasskeysOff()
    }],
    ["this device cannot make one", 1, 0, () => void mocks.platformAvailable.mockResolvedValue(false)],
    ["the device has not answered", 1, 0, () => void mocks.platformAvailable.mockReturnValue(new Promise(() => {}))],
    ["the account holds one", 1, 1, () => void (account = ok({ ...ME, passkeyCount: 1 }))],
    ["the account says nothing of its passkeys", 1, 1, () => void (account = ok({ ...ME, passkeyCount: undefined }))],
    ["the account could not add one", 1, 1, () => void (account = ok({ ...ME, emailCodeAvailable: false }))],
    ["the account cannot be read", 1, 1, () => void (account = problem(500, "Http.InternalServerError"))],
    ["the account has not answered", 1, 1, () => void (account = new Promise(() => {}))],
  ])("leaves the page as it was when %s", async (_, asked, reads, given) => {
    await given()
    const { container } = await renderPage()
    await waitFor(() => expect(meReads()).toBe(reads))
    await settled()

    // The title and the applications, and nothing in the card's place, no spinner either.
    expect(container.firstElementChild?.children).toHaveLength(2)
    expect(meReads()).toBe(reads)
    expect(mocks.platformAvailable).toHaveBeenCalledTimes(asked)
  })
})

// Deliberate breaks, verified red: the app's own 30 seconds; a stale answer taken as known; the
// card gone while the account is read again; an old answer known before the card asks.
describe("the account it reads (G5)", () => {
  it("is the one the header's menu read, however long ago", async () => {
    const cache = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } })
    cache.setQueryData(["me"], ME, { updatedAt: Date.now() - 3_600_000 })
    await renderPage(cache)

    expect(await card()).toBeInTheDocument()
    await settled()
    expect(meReads()).toBe(0)
  })

  it("is not known while something changed it and it could not be read again", async () => {
    const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    cache.setQueryData(["me"], ME)
    await cache.invalidateQueries({ queryKey: ["me"] })
    account = problem(500, "Http.InternalServerError")
    await renderPage(cache)

    await waitFor(() => expect(meReads()).toBe(1))
    await settled()
    expect(screen.queryByTestId("passkey-suggestion")).not.toBeInTheDocument()
  })

  it("is not known while it is read again after a passkey was added on another page", async () => {
    const cache = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    cache.setQueryData(["me"], ME)
    await cache.invalidateQueries({ queryKey: ["me"] })
    let answer!: (value: unknown) => void
    account = new Promise((resolve) => (answer = resolve))
    await renderPage(cache)

    await waitFor(() => expect(meReads()).toBe(1))
    await settled()
    expect(screen.queryByTestId("passkey-suggestion")).not.toBeInTheDocument()

    await act(async () => answer(ok({ ...ME, passkeyCount: 1 })))
    await settled()
    expect(cache.getQueryData(["me"])).toMatchObject({ passkeyCount: 1 })
    expect(screen.queryByTestId("passkey-suggestion")).not.toBeInTheDocument()
  })

  it("keeps the card while it is read again (a theme chosen in the header), and not once that failed", async () => {
    await renderPage()
    const shown = await card()
    let answer!: (value: unknown) => void
    account = new Promise((resolve) => (answer = resolve))

    act(() => void client.invalidateQueries({ queryKey: ["me"] }))
    await waitFor(() => expect(meReads()).toBe(2))
    await settled()
    expect(shown).toBeInTheDocument()

    await act(async () => answer(problem(500, "Http.InternalServerError")))
    await waitFor(() => expect(shown).not.toBeInTheDocument())
  })
})

describe("adding from the card (G6)", () => {
  it("adds in place, then says so, goes, and gives the focus to the page's title (T8)", async () => {
    await renderPage()
    await card()

    const dialog = await openDialog()
    account = ok({ ...ME, passkeyCount: 1 })
    fireEvent.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))

    await waitFor(() =>
      expect(mocks.toastSuccess).toHaveBeenCalledWith(i18n.t("auth.passkeyOffer.added"))
    )
    expect(screen.queryByTestId("passkey-suggestion")).not.toBeInTheDocument()
    await waitFor(() => expect(pageHeader()).toHaveFocus())
  })

  it("keeps the dialog and the card whatever the account answers meanwhile (T6)", async () => {
    await renderPage()
    await card()
    const dialog = await openDialog()

    account = ok({ ...ME, passkeyCount: 1 })
    await act(() => client.invalidateQueries({ queryKey: ["me"] }))
    await settled()

    expect(client.getQueryData(["me"])).toMatchObject({ passkeyCount: 1 })
    expect(dialog).toBeInTheDocument()
    expect(screen.getByTestId("passkey-suggestion")).toBeInTheDocument()
  })

  it("gives the focus back to «Add» when the dialog is cancelled", async () => {
    await renderPage()
    await card()
    const dialog = await openDialog()

    await userEvent.click(within(dialog).getByRole("button", { name: i18n.t("common.cancel") }))

    await waitFor(() => expect(addButton()).toHaveFocus())
  })

  // Deliberate break, verified red: the window closed without a word to the card.
  it("asks for a fresh proof where the gate does: cancelled, the focus is back on «Add»; given, it goes on", async () => {
    await renderPage()
    await card()
    mocks.post.mockResolvedValueOnce(problem(403, "Auth.ReauthenticationRequired"))
    await userEvent.click(addButton())
    const window_ = () => screen.findByRole("dialog", { name: i18n.t("auth.reauthenticate.title") })
    await userEvent.click(within(await window_()).getByRole("button", { name: i18n.t("common.cancel") }))

    await waitFor(() => expect(addButton()).toHaveFocus())
    expect(screen.queryByTestId("passkey-suggestion-message")).not.toBeInTheDocument()

    mocks.post.mockResolvedValueOnce(problem(403, "Auth.ReauthenticationRequired"))
    await userEvent.click(addButton())
    await userEvent.type(await within(await window_()).findByLabelText(i18n.t("auth.password")), "pw{Enter}")

    const dialog = await screen.findByRole("dialog", { name: i18n.t("profile.passkeys.addTitle") })
    await settled()
    expect(dialog).toContainElement(document.activeElement as HTMLElement)
  })

  it.each([
    ["passkeys were switched off", 404, "Http.NotFound", 1],
    ["email was switched off", 409, "Passkey.EmailRequired", 2],
  ])("says why, and stays, when %s since (T6)", async (_, status, code, reads) => {
    await renderPage()
    await card()
    mocks.post.mockResolvedValue(problem(status, code))
    account = ok({ ...ME, emailCodeAvailable: false })

    await userEvent.click(addButton())

    expect(await screen.findByTestId("passkey-suggestion-message")).not.toBeEmptyDOMElement()
    await waitFor(() => expect(meReads()).toBe(reads))
    await settled()
    expect(screen.getByTestId("passkey-suggestion-message")).toBeInTheDocument()
  })

  it.each([
    ["an administrator with no app", ["users:read"], false, true],
    ["an administrator with the app", ["users:read"], true, false],
    ["a person who administers nothing", [], false, false],
  ])("tells %s what a first passkey costs, or not (T7)", async (_, permissions, totpEnabled, told) => {
    mocks.permissions = permissions
    account = ok({ ...ME, totpEnabled })
    await renderPage()

    const shown = await card()
    if (!told) {
      expect(within(shown).queryByTestId("passkey-only-notice")).not.toBeInTheDocument()
      return
    }
    const notice = within(shown).getByTestId("passkey-only-notice")
    expect(notice).toHaveTextContent(i18n.t("auth.passkeyOffer.onlyWayIn"))
    // Read where it stands: it comes late, and an alert would break in on every visit.
    expect(notice).toHaveAttribute("role", "note")
    expect(notice.compareDocumentPosition(addButton()) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
  })
})

describe("«Don't ask again on this device» (G7)", () => {
  it("is the offer's own choice, ends the card, and gives the focus to the page's title", async () => {
    const view = await renderPage()
    await card()

    await userEvent.click(dontAsk())

    expect(declinedHere()).toBe("1")
    expect(screen.queryByTestId("passkey-suggestion")).not.toBeInTheDocument()
    expect(pageHeader()).toHaveFocus()

    // And it stays away on the next visit, which then asks the account nothing.
    view.unmount()
    const reads = meReads()
    await renderPage()
    expect(screen.queryByTestId("passkey-suggestion")).not.toBeInTheDocument()
    expect(meReads()).toBe(reads)
  })
})

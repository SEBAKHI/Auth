import { QueryClient, QueryClientProvider, useQuery } from "@tanstack/react-query"
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { afterEach, beforeEach, describe, expect, it, onTestFinished, vi } from "vitest"

import i18n from "@authsystem/i18n"
import type { Schemas } from "@authsystem/api/types"

/**
 * Profile › Security › Passkeys (S20 PR C, IN 7 and IN 12): shown only while
 * passkeys run here; add in two clicks, the ceremony started inside the
 * confirm (T-C2); rename in place; remove behind a confirmation held until the
 * request settles; and after every fresh read of the list, the browser told
 * which passkeys the account still accepts, on every device but Apple's.
 */

const mocks = vi.hoisted(() => ({
  get: vi.fn(),
  post: vi.fn(),
  patch: vi.fn(),
  del: vi.fn(),
  loadWebAuthn: vi.fn(),
  startRegistration: vi.fn(),
  cancelCeremony: vi.fn(),
  signal: vi.fn(),
  logout: vi.fn(),
  permissions: [] as string[],
  toastSuccess: vi.fn(),
  toastError: vi.fn(),
}))

vi.mock("@authsystem/api/client", () => ({
  api: { GET: mocks.get, POST: mocks.post, PATCH: mocks.patch, DELETE: mocks.del },
  // The window refreshes this browser's token before it hands back (REVIEW-FIXES 152 F23).
  refreshSessionNow: () => Promise.resolve(true),
}))
vi.mock("@authsystem/auth/passkey/webauthn", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@authsystem/auth/passkey/webauthn")>()),
  loadWebAuthn: mocks.loadWebAuthn,
}))
vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({ logout: mocks.logout, permissions: mocks.permissions, mfaRequirement: "none" }),
}))
vi.mock("sonner", () => ({ toast: { success: mocks.toastSuccess, error: mocks.toastError } }))

import { setAccessToken } from "@authsystem/api/token-store"
import {
  readRememberedAccounts,
  REMEMBERED_ACCOUNTS_KEY,
} from "@authsystem/auth/remembered-accounts"
import { FULL_PROOF_KEY } from "@authsystem/auth/sign-in-method"

import { PASSKEYS_QUERY_KEY, usePasskeys } from "./passkey-list"
import { PasskeysCard } from "./passkeys-card"

type Me = Schemas["UserDto"]
type Passkey = Schemas["PasskeyDto"]

const ME = {
  id: "11111111-1111-1111-1111-111111111111",
  email: "admin@example.com",
  qualifyingMfa: true,
  totpEnabled: true,
  emailCodeAvailable: true,
} as Me

const LAPTOP: Passkey = {
  id: "aaaaaaaa-0000-0000-0000-000000000001",
  name: "Work laptop",
  createdAt: "2026-10-01T09:00:00Z",
  lastUsedAt: "2026-11-01T09:00:00Z",
  isBackupEligible: true,
  isBackedUp: true,
  lastCounterRegressionAt: null,
  credentialId: "Y3JlZC1sYXB0b3A",
}

const KEY: Passkey = {
  id: "aaaaaaaa-0000-0000-0000-000000000002",
  name: "مفتاح الأمان",
  createdAt: "2026-10-02T09:00:00Z",
  lastUsedAt: null,
  isBackupEligible: false,
  isBackedUp: false,
  lastCounterRegressionAt: null,
  credentialId: "Y3JlZC1rZXk",
}

const HANDLE = "dXNlci1oYW5kbGU"

function list(passkeys: Passkey[], userHandle: string | null = HANDLE) {
  return { rpId: "localhost", userHandle, passkeys }
}

function response(status: number) {
  return { status, headers: new Headers() } as unknown as Response
}

function ok<T>(data: T) {
  return { data, error: undefined, response: response(200) }
}

function problem(status: number, code: string) {
  return {
    data: undefined,
    error: { status, code, detail: `server sentence for ${code}` },
    response: response(status),
  }
}

/** The list the server answers, one read after another; the last one repeats. */
/** What the window that proves the person again asks for. */
const PROOF_OPTIONS = { passkey: false, password: true, emailCode: false, secondStep: "None", canProveInPlace: true }
let proofOptions: typeof PROOF_OPTIONS = PROOF_OPTIONS

function givenLists(...answers: unknown[]) {
  const queue = [...answers]
  mocks.get.mockImplementation(async (path: string) => {
    if (path === "/api/v1/auth/reauthentication") return { data: proofOptions, error: undefined }
    if (path !== "/api/v1/auth/passkeys") return { data: undefined, error: { status: 404 }, response: response(404) }
    const next = queue.length > 1 ? queue.shift() : queue[0]
    return next
  })
}

const REGISTRATION = {
  options: { challenge: "r1", rp: { id: "localhost", name: "Example" }, user: { id: HANDLE } },
  expiresAt: "2099-01-01T00:00:00Z",
  emailCodeRequired: false,
}

const CREATED = { id: "cred-new", rawId: "cred-new", type: "public-key" }

function Section({ me }: { me: Me }) {
  const passkeys = usePasskeys()
  return <PasskeysCard me={me} passkeys={passkeys} />
}

function renderCard(me: Me = ME, client = new QueryClient({ defaultOptions: { queries: { retry: false } } })) {
  render(
    <QueryClientProvider client={client}>
      <Section me={me} />
    </QueryClientProvider>
  )
  return client
}

function listReads() {
  return mocks.get.mock.calls.filter(([path]) => path === "/api/v1/auth/passkeys").length
}

beforeEach(() => {
  mocks.get.mockReset()
  mocks.post.mockReset()
  mocks.patch.mockReset()
  mocks.del.mockReset()
  mocks.signal.mockReset().mockResolvedValue(undefined)
  mocks.logout.mockReset()
  mocks.permissions = []
  proofOptions = PROOF_OPTIONS
  mocks.toastSuccess.mockReset()
  mocks.toastError.mockReset()
  mocks.startRegistration.mockReset().mockResolvedValue(CREATED)
  mocks.cancelCeremony.mockReset()
  mocks.loadWebAuthn.mockReset().mockResolvedValue({
    startRegistration: mocks.startRegistration,
    WebAuthnAbortService: { cancelCeremony: mocks.cancelCeremony },
  })
  vi.stubGlobal(
    "PublicKeyCredential",
    Object.assign(function PublicKeyCredential() {}, { signalAllAcceptedCredentials: mocks.signal })
  )
  window.sessionStorage.clear()
})

afterEach(() => {
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

describe("PasskeysCard: when it is shown", () => {
  it("is not there while passkeys do not run: the list answers 404", async () => {
    givenLists(problem(404, "General.NotFound"))
    renderCard()

    await waitFor(() => expect(listReads()).toBe(1))
    expect(screen.queryByTestId("passkeys-card")).not.toBeInTheDocument()
    expect(mocks.signal).not.toHaveBeenCalled()
  })

  it("is not there when a first read fails and the account holds none: passkeys may not run here", async () => {
    // The gateway answers before the API's 404, so a 429 or a 503 says nothing of
    // whether passkeys run: a deployment without them must not show the card.
    givenLists(problem(503, "General.Unavailable"))
    const client = renderCard({ ...ME, passkeyCount: 0 })

    await waitFor(() => expect(client.getQueryState(PASSKEYS_QUERY_KEY)?.status).toBe("error"))
    expect(screen.queryByTestId("passkeys-card")).not.toBeInTheDocument()
  })

  it("says a failed first read, with a retry, for an account known to hold a passkey", async () => {
    givenLists(problem(503, "General.Unavailable"), ok(list([LAPTOP])))
    const user = userEvent.setup()
    renderCard({ ...ME, passkeyCount: 1 })

    await user.click(await screen.findByRole("button", { name: i18n.t("common.retry") }))

    expect(await screen.findAllByTestId("passkey-row")).toHaveLength(1)
  })

  it("lists the passkeys: the owner's name in any script, synced, last used, and the counter's way out", async () => {
    givenLists(ok(list([LAPTOP, { ...KEY, lastCounterRegressionAt: "2026-11-02T09:00:00Z" }])))
    renderCard()

    const rows = await screen.findAllByTestId("passkey-row")
    expect(rows).toHaveLength(2)
    // A list of items, as a screen reader announces it (axe: aria-required-children).
    expect(within(screen.getByRole("list")).getAllByRole("listitem")).toEqual(rows)
    expect(within(rows[0]).getByText("Work laptop")).toHaveAttribute("dir", "auto")
    expect(within(rows[0]).getByText(i18n.t("profile.passkeys.synced"))).toBeInTheDocument()
    expect(within(rows[1]).getByText("مفتاح الأمان")).toHaveAttribute("dir", "auto")
    expect(within(rows[1]).queryByText(i18n.t("profile.passkeys.synced"))).not.toBeInTheDocument()
    expect(within(rows[1]).getByText(new RegExp(i18n.t("profile.passkeys.neverUsed")))).toBeInTheDocument()
    expect(within(rows[1]).getByTestId("passkey-counter-regressed")).toHaveTextContent(
      i18n.t("profile.passkeys.counterRegressed")
    )
    expect(within(rows[0]).queryByTestId("passkey-counter-regressed")).not.toBeInTheDocument()
  })

  it("says there are none yet, and offers to add one", async () => {
    givenLists(ok(list([])))
    renderCard()

    expect(await screen.findByText(i18n.t("profile.passkeys.emptyTitle"))).toBeInTheDocument()
    expect(screen.getByRole("button", { name: i18n.t("profile.passkeys.add") })).toBeEnabled()
  })

  // OI-357 (G7): that choice ends the offer after a sign-in and the card on the account's home.
  // Deliberate break, verified red: the addition here hidden by it too.
  it("offers to add one whatever this browser answered to «Don't ask again on this device»", async () => {
    window.localStorage.setItem("auth.passkeyOffer.off", "1")
    onTestFinished(() => window.localStorage.removeItem("auth.passkeyOffer.off"))
    givenLists(ok(list([])))
    renderCard()

    expect(await screen.findByRole("button", { name: i18n.t("profile.passkeys.add") })).toBeEnabled()
  })

  it("offers no addition while email is off and the account has no qualifying factor (N9)", async () => {
    givenLists(ok(list([])))
    renderCard({ ...ME, emailCodeAvailable: false, qualifyingMfa: false, totpEnabled: false })

    expect(await screen.findByTestId("passkeys-need-app-first")).toHaveTextContent(
      i18n.t("profile.passkeys.needsAppFirst")
    )
    expect(screen.queryByRole("button", { name: i18n.t("profile.passkeys.add") })).not.toBeInTheDocument()
  })

  it("offers the addition with email off once the account has a qualifying factor", async () => {
    givenLists(ok(list([])))
    renderCard({ ...ME, emailCodeAvailable: false })

    expect(await screen.findByRole("button", { name: i18n.t("profile.passkeys.add") })).toBeEnabled()
  })
})

describe("PasskeysCard: the browser told which passkeys stay (IN 12, D-S20-7)", () => {
  it("is told after the list loads, with the ids, the user handle and the RP ID", async () => {
    givenLists(ok(list([LAPTOP, KEY])))
    renderCard()

    await waitFor(() => expect(mocks.signal).toHaveBeenCalledTimes(1))
    expect(mocks.signal).toHaveBeenCalledWith({
      rpId: "localhost",
      userId: HANDLE,
      allAcceptedCredentialIds: [LAPTOP.credentialId, KEY.credentialId],
    })
  })

  it("is told from a fresh answer only, never from the list already in hand", async () => {
    let answer!: (value: unknown) => void
    mocks.get.mockImplementation(
      () =>
        new Promise((resolve) => {
          answer = resolve
        })
    )
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    client.setQueryData(PASSKEYS_QUERY_KEY, list([LAPTOP, KEY]))
    renderCard(ME, client)

    // The cached rows show, and the browser is told nothing about them.
    expect(await screen.findAllByTestId("passkey-row")).toHaveLength(2)
    await waitFor(() => expect(listReads()).toBe(1))
    expect(mocks.signal).not.toHaveBeenCalled()

    await act(async () => answer(ok(list([KEY]))))
    await waitFor(() => expect(mocks.signal).toHaveBeenCalledTimes(1))
    expect(mocks.signal).toHaveBeenCalledWith(
      expect.objectContaining({ allAcceptedCredentialIds: [KEY.credentialId] })
    )
  })

  it("is told nothing by a read that a newer read replaced, even when it answers last", async () => {
    const answers: Array<(value: unknown) => void> = []
    mocks.get.mockImplementation(() => new Promise((resolve) => answers.push(resolve)))
    const client = renderCard()
    await waitFor(() => expect(listReads()).toBe(1))
    await act(async () => answers[0](ok(list([LAPTOP]))))
    await waitFor(() => expect(mocks.signal).toHaveBeenCalledTimes(1))

    // A change to the account reads the list again; the addition's own read replaces that one.
    act(() => void client.invalidateQueries({ queryKey: PASSKEYS_QUERY_KEY }))
    await waitFor(() => expect(listReads()).toBe(2))
    act(() => void client.invalidateQueries({ queryKey: PASSKEYS_QUERY_KEY }))
    await waitFor(() => expect(listReads()).toBe(3))

    await act(async () => answers[2](ok(list([LAPTOP, KEY]))))
    await waitFor(() => expect(mocks.signal).toHaveBeenCalledTimes(2))
    // The older read, without the passkey just added, answers last.
    await act(async () => answers[1](ok(list([LAPTOP]))))
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 0))
    })

    expect(mocks.signal).toHaveBeenCalledTimes(2)
    expect(mocks.signal).toHaveBeenLastCalledWith(
      expect.objectContaining({ allAcceptedCredentialIds: [LAPTOP.credentialId, KEY.credentialId] })
    )
  })

  it.each([
    ["an iPhone", "Mozilla/5.0 (iPhone; CPU iPhone OS 18_0 like Mac OS X) AppleWebKit/605.1.15"],
    ["an iPad", "Mozilla/5.0 (iPad; CPU OS 18_0 like Mac OS X) AppleWebKit/605.1.15"],
    ["a Mac", "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/605.1.15"],
  ])("is told nothing on %s (OI-279)", async (_label, userAgent) => {
    vi.spyOn(window.navigator, "userAgent", "get").mockReturnValue(userAgent)
    givenLists(ok(list([LAPTOP])))
    renderCard()

    expect(await screen.findAllByTestId("passkey-row")).toHaveLength(1)
    expect(mocks.signal).not.toHaveBeenCalled()
  })

  it("is told nothing where the client hints say macOS", async () => {
    Object.defineProperty(window.navigator, "userAgentData", {
      value: { platform: "macOS" },
      configurable: true,
    })
    try {
      givenLists(ok(list([LAPTOP])))
      renderCard()

      expect(await screen.findAllByTestId("passkey-row")).toHaveLength(1)
      expect(mocks.signal).not.toHaveBeenCalled()
    } finally {
      delete (window.navigator as { userAgentData?: unknown }).userAgentData
    }
  })

  it("is told nothing for an account without a user handle", async () => {
    givenLists(ok(list([LAPTOP], null)))
    renderCard()

    expect(await screen.findAllByTestId("passkey-row")).toHaveLength(1)
    expect(mocks.signal).not.toHaveBeenCalled()
  })

  it("breaks nothing where the browser lacks the call", async () => {
    vi.stubGlobal("PublicKeyCredential", function PublicKeyCredential() {})
    givenLists(ok(list([LAPTOP])))
    renderCard()

    expect(await screen.findAllByTestId("passkey-row")).toHaveLength(1)
  })
})

describe("PasskeysCard: adding a passkey", () => {
  beforeEach(() => {
    proofOptions = PROOF_OPTIONS
  })

  async function openDialog(user: ReturnType<typeof userEvent.setup>) {
    await user.click(await screen.findByRole("button", { name: i18n.t("profile.passkeys.add") }))
    return screen.findByRole("dialog")
  }

  it("asks for the options at the first click, then a titled dialog whose confirm starts the ceremony inside the click", async () => {
    givenLists(ok(list([])), ok(list([LAPTOP])))
    mocks.post.mockImplementation(async (path: string) =>
      path === "/api/v1/auth/passkeys/registration/options"
        ? ok(REGISTRATION)
        : ok({ ...LAPTOP })
    )
    const user = userEvent.setup()
    renderCard()

    const dialog = await openDialog(user)
    expect(mocks.post).toHaveBeenCalledWith("/api/v1/auth/passkeys/registration/options")
    expect(within(dialog).getByRole("heading", { name: i18n.t("profile.passkeys.addTitle") })).toBeInTheDocument()
    expect(dialog).toHaveAccessibleName(i18n.t("profile.passkeys.addTitle"))
    await user.type(within(dialog).getByLabelText(i18n.t("profile.passkeys.name")), "Work laptop")

    fireEvent.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))
    // T-C2: no await between the click and the ceremony.
    expect(mocks.startRegistration).toHaveBeenCalledTimes(1)
    expect(mocks.startRegistration).toHaveBeenCalledWith({ optionsJSON: REGISTRATION.options })

    await waitFor(() =>
      expect(mocks.post).toHaveBeenCalledWith("/api/v1/auth/passkeys/registration/verify", {
        body: { credential: CREATED, name: "Work laptop", emailCode: null },
      })
    )
    await waitFor(() => expect(screen.queryByRole("dialog")).not.toBeInTheDocument())
    expect(mocks.toastSuccess).toHaveBeenCalledWith(
      i18n.t("profile.passkeys.added", { name: LAPTOP.name })
    )
    // The list is read again, and the browser is told from that fresh read.
    await waitFor(() =>
      expect(mocks.signal).toHaveBeenLastCalledWith(
        expect.objectContaining({ allAcceptedCredentialIds: [LAPTOP.credentialId] })
      )
    )
    expect(listReads()).toBe(2)
  })

  // OI-358 (G7): only a passkey this device holds is a faster way in here.
  it.each<[string, () => void, string[]]>([
    [
      "made by this device",
      () => mocks.startRegistration.mockResolvedValue({ ...CREATED, authenticatorAttachment: "platform" }),
      ["passkey", "password"],
    ],
    ["by a browser that does not say", () => {}, ["passkey", "password"]],
    [
      "made on a phone or a security key",
      () => mocks.startRegistration.mockResolvedValue({ ...CREATED, authenticatorAttachment: "cross-platform" }),
      ["password"],
    ],
    [
      "already on this device",
      () =>
        mocks.startRegistration.mockRejectedValue(
          Object.assign(new Error("excluded"), { name: "InvalidStateError" })
        ),
      ["passkey", "password"],
    ],
    [
      "given up",
      () =>
        mocks.startRegistration.mockRejectedValue(
          Object.assign(new Error("cancelled"), { name: "NotAllowedError" })
        ),
      ["password"],
    ],
  ])("a passkey %s: how this browser starts the account from then on", async (_, given, ways) => {
    onTestFinished(() => {
      window.localStorage.removeItem(REMEMBERED_ACCOUNTS_KEY)
      setAccessToken(null)
    })
    setAccessToken(`e30.${btoa(JSON.stringify({ sub: ME.id }))}.sig`)
    window.localStorage.setItem(
      REMEMBERED_ACCOUNTS_KEY,
      JSON.stringify([{ id: ME.id, email: ME.email, name: null, ways: ["password"] }])
    )
    givenLists(ok(list([])), ok(list([LAPTOP])))
    mocks.post.mockImplementation(async (path: string) =>
      path === "/api/v1/auth/passkeys/registration/options" ? ok(REGISTRATION) : ok({ ...LAPTOP })
    )
    given()
    renderCard()
    const dialog = await openDialog(userEvent.setup())

    await act(async () => {
      fireEvent.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))
    })

    await waitFor(() => expect(readRememberedAccounts()[0].ways).toEqual(ways))
  })

  it("says a passkey of the account is already on this device (InvalidStateError)", async () => {
    givenLists(ok(list([])))
    mocks.post.mockResolvedValue(ok(REGISTRATION))
    mocks.startRegistration.mockRejectedValue(Object.assign(new Error("excluded"), { name: "InvalidStateError" }))
    const user = userEvent.setup()
    renderCard()

    const dialog = await openDialog(user)
    fireEvent.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))

    expect(await within(dialog).findByTestId("add-passkey-message")).toHaveTextContent(
      i18n.t("profile.passkeys.alreadyOnThisDevice")
    )
  })

  // Whatever the ceremony raised is the browser's: never the server's unknown
  // fault, whose sentence sends the person to support, and no sign-in advice to a
  // person who is signed in.
  it.each([
    ["a name the helper knows", Object.assign(new Error("no"), { name: "SecurityError" })],
    ["a name the helper passes through as it is", new DOMException("A request is already pending.", "OperationError")],
    ["no credential from the browser (the helper's plain Error)", new Error("Registration was not completed")],
  ])("says that the device refused, in the words of adding a passkey: %s", async (_label, error) => {
    givenLists(ok(list([])))
    mocks.post.mockResolvedValue(ok(REGISTRATION))
    mocks.startRegistration.mockRejectedValue(error)
    const user = userEvent.setup()
    renderCard()

    const dialog = await openDialog(user)
    fireEvent.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))

    expect(await within(dialog).findByTestId("add-passkey-message")).toHaveTextContent(
      i18n.t("profile.passkeys.deviceRefused")
    )
  })

  it("says nothing when the person cancels the browser's dialog", async () => {
    givenLists(ok(list([])))
    mocks.post.mockResolvedValue(ok(REGISTRATION))
    mocks.startRegistration.mockRejectedValue(Object.assign(new Error("cancelled"), { name: "NotAllowedError" }))
    const user = userEvent.setup()
    renderCard()

    const dialog = await openDialog(user)
    fireEvent.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))

    await waitFor(() => expect(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") })).toBeEnabled())
    expect(within(dialog).queryByTestId("add-passkey-message")).not.toBeInTheDocument()
  })

  it("shows a name too long on the name field", async () => {
    givenLists(ok(list([])))
    mocks.post.mockImplementation(async (path: string) =>
      path === "/api/v1/auth/passkeys/registration/options"
        ? ok(REGISTRATION)
        : problem(400, "Passkey.NameTooLong")
    )
    const user = userEvent.setup()
    renderCard()

    const dialog = await openDialog(user)
    fireEvent.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))

    expect(await within(dialog).findByText("server sentence for Passkey.NameTooLong")).toBeInTheDocument()
    expect(within(dialog).getByLabelText(i18n.t("profile.passkeys.name"))).toHaveAttribute("aria-invalid", "true")
    // The server checks the name after spending the challenge: only fresh options
    // can go on, and no second ceremony runs on these.
    expect(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.tryAgain") })).toBeInTheDocument()
    expect(within(dialog).queryByRole("button", { name: i18n.t("profile.passkeys.create") })).not.toBeInTheDocument()
  })

  it("refuses a name over the limit before the device is asked: the limit is on code points", async () => {
    givenLists(ok(list([])))
    mocks.post.mockResolvedValue(ok(REGISTRATION))
    const user = userEvent.setup()
    renderCard()

    const dialog = await openDialog(user)
    const field = within(dialog).getByLabelText(i18n.t("profile.passkeys.name"))
    const create = within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") })

    fireEvent.change(field, { target: { value: "😀".repeat(65) } })
    fireEvent.click(create)

    expect(mocks.startRegistration).not.toHaveBeenCalled()
    expect(
      within(dialog).getByText(i18n.t("profile.passkeys.nameTooLong", { max: 64 }))
    ).toBeInTheDocument()

    // Sixty-four of them are 128 UTF-16 units, and fit.
    fireEvent.change(field, { target: { value: "😀".repeat(64) } })
    fireEvent.click(create)

    expect(mocks.startRegistration).toHaveBeenCalledTimes(1)
  })

  it("the limit reached at the verify offers only fresh options", async () => {
    givenLists(ok(list([])))
    mocks.post.mockImplementation(async (path: string) =>
      path === "/api/v1/auth/passkeys/registration/options"
        ? ok(REGISTRATION)
        : problem(409, "Passkey.LimitReached")
    )
    const user = userEvent.setup()
    renderCard()

    const dialog = await openDialog(user)
    fireEvent.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))

    expect(await within(dialog).findByTestId("add-passkey-message")).toHaveTextContent(
      "server sentence for Passkey.LimitReached"
    )
    expect(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.tryAgain") })).toBeInTheDocument()
  })

  it("a refused ceremony gives no sign-in advice to a person who is signed in, and starts again with fresh options", async () => {
    givenLists(ok(list([])))
    mocks.post.mockImplementation(async (path: string) =>
      path === "/api/v1/auth/passkeys/registration/options"
        ? ok(REGISTRATION)
        : problem(400, "Passkey.VerificationFailed")
    )
    const user = userEvent.setup()
    renderCard()

    const dialog = await openDialog(user)
    fireEvent.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))

    const message = await within(dialog).findByTestId("add-passkey-message")
    expect(message).toHaveTextContent("server sentence for Passkey.VerificationFailed")
    expect(message).toHaveTextContent(i18n.t("profile.passkeys.startAgain"))
    expect(message).not.toHaveTextContent(i18n.t("auth.passkey.removedPasskeyWayOut"))

    await user.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.tryAgain") }))
    await waitFor(() =>
      expect(
        mocks.post.mock.calls.filter(([path]) => path === "/api/v1/auth/passkeys/registration/options")
      ).toHaveLength(2)
    )
  })

  it("a device clock ahead of the server's can still add a passkey: the server decides, not that clock", async () => {
    givenLists(ok(list([])))
    mocks.post.mockResolvedValue(
      ok({ ...REGISTRATION, expiresAt: new Date(Date.now() - 60_000).toISOString() })
    )
    const user = userEvent.setup()
    renderCard()

    const dialog = await openDialog(user)
    fireEvent.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))

    expect(mocks.startRegistration).toHaveBeenCalledTimes(1)
  })

  it("asks for fresh options once these have outlived their five minutes on this page's own clock", async () => {
    givenLists(ok(list([])))
    mocks.post.mockResolvedValue(ok(REGISTRATION))
    const user = userEvent.setup()
    renderCard()

    const dialog = await openDialog(user)
    const start = performance.now()
    vi.spyOn(performance, "now").mockReturnValue(start + 5 * 60_000)
    fireEvent.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))

    expect(mocks.startRegistration).not.toHaveBeenCalled()
    await waitFor(() =>
      expect(
        mocks.post.mock.calls.filter(([path]) => path === "/api/v1/auth/passkeys/registration/options")
      ).toHaveLength(2)
    )
  })

  function emailCodePosts() {
    return mocks.post.mock.calls.filter(([path]) => path === "/api/v1/auth/passkeys/registration/email-code").length
  }

  it("offers a new code once the wait is over, and asks for it", async () => {
    givenLists(ok(list([])))
    mocks.post.mockImplementation(async (path: string) =>
      path === "/api/v1/auth/passkeys/registration/options"
        ? ok({ ...REGISTRATION, emailCodeRequired: true })
        : ok({ emailCodeRequired: true, sentTo: "a***@example.com", expiresAt: "2099-01-01T00:00:00Z" })
    )
    const user = userEvent.setup()
    renderCard({ ...ME, qualifyingMfa: false, totpEnabled: false })

    const dialog = await openDialog(user)
    await user.click(within(dialog).getByRole("button", { name: i18n.t("auth.emailMeACode") }))
    await waitFor(() => expect(emailCodePosts()).toBe(1))
    expect(
      await within(dialog).findByRole("button", { name: i18n.t("accountDeletion.resendIn", { seconds: 60 }) })
    ).toBeDisabled()

    const realNow = Date.now.bind(Date)
    vi.spyOn(Date, "now").mockImplementation(() => realNow() + 61_000)
    await user.click(await within(dialog).findByRole("button", { name: i18n.t("accountDeletion.resendCode") }))

    await waitFor(() => expect(emailCodePosts()).toBe(2))
  })

  it("asks for fresh options when the server says no code is needed any more", async () => {
    givenLists(ok(list([])))
    mocks.post.mockImplementation(async (path: string) =>
      path === "/api/v1/auth/passkeys/registration/options"
        ? ok({ ...REGISTRATION, emailCodeRequired: true })
        : ok({ emailCodeRequired: false, sentTo: null, expiresAt: null })
    )
    const user = userEvent.setup()
    renderCard({ ...ME, qualifyingMfa: false, totpEnabled: false })

    const dialog = await openDialog(user)
    await user.click(within(dialog).getByRole("button", { name: i18n.t("auth.emailMeACode") }))

    await waitFor(() =>
      expect(
        mocks.post.mock.calls.filter(([path]) => path === "/api/v1/auth/passkeys/registration/options")
      ).toHaveLength(2)
    )
    expect(screen.queryByText(i18n.t("auth.emailCodeSentTo", { email: "" }))).not.toBeInTheDocument()
  })

  it("leaves no ceremony behind when the page goes", async () => {
    givenLists(ok(list([])))
    mocks.post.mockResolvedValue(ok(REGISTRATION))
    const user = userEvent.setup()
    renderCard()

    await openDialog(user)
    expect(mocks.cancelCeremony).not.toHaveBeenCalled()
    cleanup()

    expect(mocks.cancelCeremony).toHaveBeenCalled()
  })

  it("shows the limit in place when the account holds as many as it may", async () => {
    givenLists(ok(list([LAPTOP])))
    mocks.post.mockResolvedValue(problem(409, "Passkey.LimitReached"))
    const user = userEvent.setup()
    renderCard()

    await user.click(await screen.findByRole("button", { name: i18n.t("profile.passkeys.add") }))

    expect(await screen.findByTestId("passkeys-message")).toHaveTextContent(
      "server sentence for Passkey.LimitReached"
    )
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument()
  })

  // OI-358 B. Deliberate break, verified red: the window narrowed for every account whose factor is
  // a passkey, as before: somebody whose passkey is elsewhere could not go on from it.
  it("asks an ordinary account whose factor is a passkey for what the gate takes, its password too", async () => {
    proofOptions = { ...PROOF_OPTIONS, passkey: true }
    givenLists(ok(list([LAPTOP])))
    mocks.post.mockResolvedValue(problem(403, "Auth.ReauthenticationRequired"))
    const user = userEvent.setup()
    renderCard({ ...ME, qualifyingMfa: true, totpEnabled: false })

    await user.click(await screen.findByRole("button", { name: i18n.t("profile.passkeys.add") }))

    const dialog = await screen.findByRole("dialog", { name: i18n.t("auth.reauthenticate.title") })
    expect(await within(dialog).findByLabelText(i18n.t("auth.password"))).toBeInTheDocument()
    expect(within(dialog).queryByText(i18n.t("auth.reauthenticate.passkeyBody"))).not.toBeInTheDocument()
  })

  it.each([
    ["administers the platform", ["users:read"], true],
    ["has no email to prove its mailbox with", [], false],
  ])("asks for the passkey alone in place, for an account whose factor is one and that %s (T-C7), and its way out names it", async (_label, permissions, emailCodeAvailable) => {
    mocks.permissions = permissions
    proofOptions = { ...PROOF_OPTIONS, passkey: true }
    givenLists(ok(list([LAPTOP])))
    mocks.post.mockResolvedValue(problem(403, "Auth.ReauthenticationRequired"))
    const user = userEvent.setup()
    renderCard({ ...ME, qualifyingMfa: true, totpEnabled: false, emailCodeAvailable })

    await user.click(await screen.findByRole("button", { name: i18n.t("profile.passkeys.add") }))

    const dialog = await screen.findByRole("dialog", { name: i18n.t("auth.reauthenticate.title") })
    expect(within(dialog).getByText(i18n.t("auth.reauthenticate.passkeyBody"))).toBeInTheDocument()
    expect(within(dialog).queryByLabelText(i18n.t("auth.password"))).not.toBeInTheDocument()
    expect(mocks.logout).not.toHaveBeenCalled()

    await user.click(within(dialog).getByRole("button", { name: i18n.t("auth.reauthenticate.signOutLink") }))
    expect(within(dialog).getByText(i18n.t("auth.reauthenticatePasskeyBody"))).toBeInTheDocument()
    await user.click(
      within(dialog).getByRole("button", { name: i18n.t("auth.reauthenticateWithPasskeyAction") })
    )
    await waitFor(() => expect(mocks.logout).toHaveBeenCalledTimes(1))
    // The sign-in page then offers the passkey first.
    expect(window.sessionStorage.getItem(FULL_PROOF_KEY)).toBe("passkey")
  })

  // OI-358 B. Deliberate break, verified red for both: the account not read again. The window then
  // took the password, the gate refused again, and the window came back with no word why.
  it.each(["options", "verify"])("narrows the window to the passkey when email went off since the page read the account, at the %s", async (refusedAt) => {
    proofOptions = { ...PROOF_OPTIONS, passkey: true }
    givenLists(ok(list([LAPTOP])))
    mocks.post.mockImplementation(async (path: string) =>
      path.endsWith(refusedAt) ? problem(403, "Auth.ReauthenticationRequired") : ok(REGISTRATION)
    )
    const account = { ...ME, qualifyingMfa: true, totpEnabled: false }
    const readAgain = vi.fn().mockResolvedValue({ ...account, emailCodeAvailable: false })
    function Page() {
      const { data } = useQuery({ queryKey: ["me"], queryFn: readAgain, initialData: account, staleTime: Infinity })
      return <Section me={data} />
    }
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <Page />
      </QueryClientProvider>
    )
    const user = userEvent.setup()
    await user.click(await screen.findByRole("button", { name: i18n.t("profile.passkeys.add") }))
    if (refusedAt === "verify") {
      const adding = await screen.findByRole("dialog", { name: i18n.t("profile.passkeys.addTitle") })
      await user.click(within(adding).getByRole("button", { name: i18n.t("profile.passkeys.create") }))
    }

    const proof = await screen.findByRole("dialog", { name: i18n.t("auth.reauthenticate.title") })
    expect(await within(proof).findByText(i18n.t("auth.reauthenticate.passkeyBody"))).toBeInTheDocument()
    expect(within(proof).queryByLabelText(i18n.t("auth.password"))).not.toBeInTheDocument()
    expect(readAgain).toHaveBeenCalledTimes(1)
  })

  it("asks for the proof where the person stands, and the addition goes on from there", async () => {
    givenLists(ok(list([])))
    let proved = false
    mocks.post.mockImplementation(async (path: string) => {
      if (path === "/api/v1/auth/reauthentication") {
        proved = true
        return ok(undefined)
      }
      return proved ? ok(REGISTRATION) : problem(403, "Auth.ReauthenticationRequired")
    })
    const user = userEvent.setup()
    renderCard()

    await user.click(await screen.findByRole("button", { name: i18n.t("profile.passkeys.add") }))

    const proof = await screen.findByRole("dialog", { name: i18n.t("auth.reauthenticate.title") })
    expect(within(proof).getByText(i18n.t("profile.passkeys.needsRecentSignIn"))).toBeInTheDocument()
    await user.type(await within(proof).findByLabelText(i18n.t("auth.password")), "my password")
    await user.click(within(proof).getByRole("button", { name: i18n.t("auth.reauthenticate.confirm") }))

    // The person is where they were, and the dialog that adds the passkey is open.
    expect(await screen.findByRole("dialog", { name: i18n.t("profile.passkeys.addTitle") })).toBeInTheDocument()
    expect(mocks.logout).not.toHaveBeenCalled()
  })

  it("starts again when the emailed code finds no registration waiting (N6), never with its sentence", async () => {
    givenLists(ok(list([])))
    mocks.post.mockImplementation(async (path: string) =>
      path === "/api/v1/auth/passkeys/registration/options"
        ? ok({ ...REGISTRATION, emailCodeRequired: true })
        : problem(400, "TwoFactor.SetupRequired")
    )
    const user = userEvent.setup()
    renderCard({ ...ME, qualifyingMfa: false, totpEnabled: false })

    const dialog = await openDialog(user)
    expect(within(dialog).getByText(i18n.t("profile.passkeys.emailCodeNeeded"))).toBeInTheDocument()
    await user.click(within(dialog).getByRole("button", { name: i18n.t("auth.emailMeACode") }))

    expect(await within(dialog).findByTestId("add-passkey-message")).toHaveTextContent(
      i18n.t("profile.passkeys.startAgain")
    )
    expect(within(dialog).queryByText("server sentence for TwoFactor.SetupRequired")).not.toBeInTheDocument()

    await user.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.tryAgain") }))
    await waitFor(() =>
      expect(
        mocks.post.mock.calls.filter(([path]) => path === "/api/v1/auth/passkeys/registration/options")
      ).toHaveLength(2)
    )
  })
})

/**
 * OI-280 PR B (T-B5, T-B7, V-B9): the addition the card uses is the one every page
 * shares. When the time a sign-in by code counts for runs out between the options
 * and the bind, verify asks for the emailed code with nothing spent: the dialog
 * emails it, and sends the SAME answer again with the code, without asking the
 * device twice. Deliberate break, verified red: fresh options instead of the
 * resubmission.
 */
describe("PasskeysCard: the time a sign-in by code counts for runs out (T-B5)", () => {
  function verifyBodies() {
    return mocks.post.mock.calls
      .filter(([path]) => path === "/api/v1/auth/passkeys/registration/verify")
      .map(([, init]) => (init as { body: unknown }).body)
  }

  it("emails the code, then sends the same answer again with it, the device asked once", async () => {
    givenLists(ok(list([])), ok(list([LAPTOP])))
    let verifies = 0
    mocks.post.mockImplementation(async (path: string) => {
      if (path === "/api/v1/auth/passkeys/registration/options") return ok(REGISTRATION)
      if (path === "/api/v1/auth/passkeys/registration/email-code") {
        return ok({ emailCodeRequired: true, sentTo: "a***@example.com", expiresAt: "2099-01-01T00:00:00Z" })
      }
      verifies += 1
      return verifies === 1 ? problem(400, "TwoFactor.EmailCodeRequired") : ok({ ...LAPTOP })
    })
    const user = userEvent.setup()
    renderCard({ ...ME, qualifyingMfa: false, totpEnabled: false })

    await user.click(await screen.findByRole("button", { name: i18n.t("profile.passkeys.add") }))
    const dialog = await screen.findByRole("dialog")
    fireEvent.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))

    // The code went out by itself, and the dialog says why.
    expect(await within(dialog).findByTestId("add-passkey-code-after-all")).toHaveTextContent(
      i18n.t("profile.passkeys.codeAfterAll")
    )
    await waitFor(() =>
      expect(mocks.post).toHaveBeenCalledWith("/api/v1/auth/passkeys/registration/email-code")
    )
    await user.type(await within(dialog).findByLabelText(i18n.t("profile.passkeys.emailCode")), "123456")
    await user.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))

    await waitFor(() => expect(mocks.toastSuccess).toHaveBeenCalled())
    expect(mocks.startRegistration).toHaveBeenCalledTimes(1)
    expect(verifyBodies()).toEqual([
      { credential: CREATED, name: null, emailCode: null },
      { credential: CREATED, name: null, emailCode: "123456" },
    ])
    expect(
      mocks.post.mock.calls.filter(([path]) => path === "/api/v1/auth/passkeys/registration/options")
    ).toHaveLength(1)
  })

  it("a wrong code keeps the held answer: the code is typed again", async () => {
    givenLists(ok(list([])))
    let verifies = 0
    mocks.post.mockImplementation(async (path: string) => {
      if (path === "/api/v1/auth/passkeys/registration/options") return ok(REGISTRATION)
      if (path === "/api/v1/auth/passkeys/registration/email-code") {
        return ok({ emailCodeRequired: true, sentTo: "a***@example.com", expiresAt: "2099-01-01T00:00:00Z" })
      }
      verifies += 1
      return verifies === 1
        ? problem(400, "TwoFactor.EmailCodeRequired")
        : problem(400, "TwoFactor.EmailCodeInvalid")
    })
    const user = userEvent.setup()
    renderCard({ ...ME, qualifyingMfa: false, totpEnabled: false })

    await user.click(await screen.findByRole("button", { name: i18n.t("profile.passkeys.add") }))
    const dialog = await screen.findByRole("dialog")
    fireEvent.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))
    await user.type(await within(dialog).findByLabelText(i18n.t("profile.passkeys.emailCode")), "000000")
    await user.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))

    expect(await within(dialog).findByTestId("add-passkey-message")).toHaveTextContent(
      "server sentence for TwoFactor.EmailCodeInvalid"
    )
    expect(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") })).toBeInTheDocument()
    expect(mocks.startRegistration).toHaveBeenCalledTimes(1)
  })

  it("says Passkey.EmailRequired in a plain sentence with the way out, never the general failure", async () => {
    givenLists(ok(list([])))
    mocks.post.mockResolvedValue(problem(400, "Passkey.EmailRequired"))
    const user = userEvent.setup()
    renderCard({ ...ME, qualifyingMfa: false, totpEnabled: false })

    await user.click(await screen.findByRole("button", { name: i18n.t("profile.passkeys.add") }))

    expect(await screen.findByTestId("passkeys-message")).toHaveTextContent(
      i18n.t("profile.passkeys.needsAppFirst")
    )
    expect(screen.queryByText("server sentence for Passkey.EmailRequired")).not.toBeInTheDocument()
  })

  it("says Passkey.EmailRequired once when the account, read again, says email is off (REVIEW 160 F12)", async () => {
    givenLists(ok(list([])))
    mocks.post.mockResolvedValue(problem(400, "Passkey.EmailRequired"))
    const before = { ...ME, qualifyingMfa: false, totpEnabled: false }
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
    const view = render(
      <QueryClientProvider client={client}>
        <Section me={before} />
      </QueryClientProvider>
    )
    await userEvent.setup().click(await screen.findByRole("button", { name: i18n.t("profile.passkeys.add") }))
    await screen.findByTestId("passkeys-message")

    view.rerender(
      <QueryClientProvider client={client}>
        <Section me={{ ...before, emailCodeAvailable: false }} />
      </QueryClientProvider>
    )

    expect(screen.getAllByText(i18n.t("profile.passkeys.needsAppFirst"))).toHaveLength(1)
    expect(screen.getByTestId("passkeys-need-app-first")).toBeInTheDocument()
    expect(screen.queryByTestId("passkeys-message")).not.toBeInTheDocument()
  })

  it("does not say a code was sent when the automatic send failed: the button to ask for one stands (REVIEW 160 F12)", async () => {
    givenLists(ok(list([])))
    mocks.post.mockImplementation(async (path: string) => {
      if (path === "/api/v1/auth/passkeys/registration/options") return ok(REGISTRATION)
      if (path === "/api/v1/auth/passkeys/registration/email-code") return problem(500, "Http.InternalServerError")
      return problem(400, "TwoFactor.EmailCodeRequired")
    })
    const user = userEvent.setup()
    renderCard({ ...ME, qualifyingMfa: false, totpEnabled: false })

    await user.click(await screen.findByRole("button", { name: i18n.t("profile.passkeys.add") }))
    const dialog = await screen.findByRole("dialog")
    fireEvent.click(within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.create") }))

    expect(await within(dialog).findByRole("button", { name: i18n.t("auth.emailMeACode") })).toBeInTheDocument()
    await waitFor(() =>
      expect(mocks.post).toHaveBeenCalledWith("/api/v1/auth/passkeys/registration/email-code")
    )
    expect(within(dialog).queryByTestId("add-passkey-code-after-all")).not.toBeInTheDocument()
  })
})

describe("PasskeysCard: renaming and removing", () => {
  beforeEach(() => {
    proofOptions = PROOF_OPTIONS
  })

  it("renames in place, and reads the list again", async () => {
    givenLists(ok(list([LAPTOP])), ok(list([{ ...LAPTOP, name: "Home laptop" }])))
    mocks.patch.mockResolvedValue({ error: undefined, response: response(204) })
    const user = userEvent.setup()
    renderCard()

    await user.click(await screen.findByRole("button", { name: i18n.t("profile.passkeys.renameNamed", { name: "Work laptop" }) }))
    const field = screen.getByLabelText(i18n.t("profile.passkeys.name"))
    await user.clear(field)
    await user.type(field, "Home laptop")
    await user.click(screen.getByRole("button", { name: i18n.t("common.save") }))

    expect(mocks.patch).toHaveBeenCalledWith("/api/v1/auth/passkeys/{id}", {
      params: { path: { id: LAPTOP.id } },
      body: { name: "Home laptop" },
    })
    expect(await screen.findByText("Home laptop")).toBeInTheDocument()
    // The form is gone: the focus goes back to the button that opened it.
    expect(screen.getByRole("button", { name: i18n.t("profile.passkeys.renameNamed", { name: "Home laptop" }) })).toHaveFocus()
  })

  it("keeps the name being typed when a later look at the list fails, and says that it failed", async () => {
    givenLists(ok(list([LAPTOP])), problem(503, "General.Unavailable"))
    const user = userEvent.setup()
    const client = renderCard()
    await user.click(
      await screen.findByRole("button", {
        name: i18n.t("profile.passkeys.renameNamed", { name: "Work laptop" }),
      })
    )
    const field = screen.getByLabelText(i18n.t("profile.passkeys.name"))
    await user.clear(field)
    await user.type(field, "Home lap")

    await act(async () => {
      await client.refetchQueries({ queryKey: PASSKEYS_QUERY_KEY })
      // The page hears of it a tick later.
      await new Promise((done) => setTimeout(done, 10))
    })

    expect(screen.getByLabelText(i18n.t("profile.passkeys.name"))).toHaveValue(
      "Home lap"
    )
    expect(
      screen.getByRole("button", { name: i18n.t("common.retry") })
    ).toBeInTheDocument()
    expect(
      screen.getByRole("button", { name: i18n.t("profile.passkeys.add") })
    ).toBeEnabled()
  })

  it("returns the focus to the rename button when Escape closes the form", async () => {
    givenLists(ok(list([LAPTOP])))
    const user = userEvent.setup()
    renderCard()

    const rename = await screen.findByRole("button", { name: i18n.t("profile.passkeys.renameNamed", { name: "Work laptop" }) })
    await user.click(rename)
    await user.keyboard("{Escape}")

    expect(screen.getByRole("button", { name: i18n.t("profile.passkeys.renameNamed", { name: "Work laptop" }) })).toHaveFocus()
  })

  it("removes behind a confirmation that names the passkey and the other devices, held until the request settles", async () => {
    givenLists(ok(list([LAPTOP, KEY])), ok(list([KEY])))
    let settle!: (value: unknown) => void
    mocks.del.mockImplementation(
      () =>
        new Promise((resolve) => {
          settle = resolve
        })
    )
    const user = userEvent.setup()
    renderCard()

    await user.click(await screen.findByRole("button", { name: i18n.t("profile.passkeys.removeNamed", { name: "Work laptop" }) }))
    const dialog = await screen.findByRole("alertdialog")
    expect(within(dialog).getByText(i18n.t("profile.passkeys.removeTitle", { name: "Work laptop" }))).toBeInTheDocument()
    expect(within(dialog).getByText(i18n.t("profile.passkeys.removeBody"))).toBeInTheDocument()

    const remove = within(dialog).getByRole("button", { name: i18n.t("profile.passkeys.remove") })
    // A plain button: the dialog's own action would close it before the answer.
    expect(remove).toHaveAttribute("data-slot", "button")
    await user.click(remove)

    expect(mocks.del).toHaveBeenCalledWith("/api/v1/auth/passkeys/{id}", {
      params: { path: { id: LAPTOP.id } },
    })
    expect(screen.getByRole("alertdialog")).toBeInTheDocument()
    expect(
      within(screen.getByRole("alertdialog")).getByRole("button", { name: new RegExp(i18n.t("profile.passkeys.remove")) })
    ).toBeDisabled()

    await act(async () => settle({ error: undefined, response: response(204) }))

    await waitFor(() => expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument())
    expect(mocks.toastSuccess).toHaveBeenCalledWith(
      i18n.t("profile.passkeys.removed", { name: "Work laptop" })
    )
    await waitFor(() =>
      expect(mocks.signal).toHaveBeenLastCalledWith(
        expect.objectContaining({ allAcceptedCredentialIds: [KEY.credentialId] })
      )
    )
    await waitFor(() =>
      expect(screen.getByRole("button", { name: i18n.t("profile.passkeys.add") })).toHaveFocus()
    )
  })

  it("shows a refused removal on the card, and keeps the passkey", async () => {
    givenLists(ok(list([LAPTOP])))
    mocks.del.mockResolvedValue(problem(429, "General.RateLimited"))
    const user = userEvent.setup()
    renderCard()

    await user.click(await screen.findByRole("button", { name: i18n.t("profile.passkeys.removeNamed", { name: "Work laptop" }) }))
    await user.click(within(await screen.findByRole("alertdialog")).getByRole("button", { name: i18n.t("profile.passkeys.remove") }))

    await waitFor(() => expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument())
    expect(screen.getByTestId("passkeys-message")).toHaveTextContent(i18n.t("auth.passkey.rateLimited"))
    expect(screen.getAllByTestId("passkey-row")).toHaveLength(1)
  })

  it("asks a passkey-only account removing a lost passkey for a plain proof, not for the passkey it lost, and the removal goes on from it", async () => {
    proofOptions = { ...PROOF_OPTIONS, passkey: true }
    // Adding beside a passkey needs a two-factor session (PK7); removing asks only
    // for a recent first factor, or a person who lost the passkey could never
    // remove it: their password counts here.
    givenLists(ok(list([LAPTOP])))
    mocks.del.mockResolvedValueOnce(problem(403, "Auth.ReauthenticationRequired")).mockResolvedValue(ok(undefined))
    const user = userEvent.setup()
    renderCard({ ...ME, qualifyingMfa: true, totpEnabled: false })

    await user.click(await screen.findByRole("button", { name: i18n.t("profile.passkeys.removeNamed", { name: "Work laptop" }) }))
    await user.click(within(await screen.findByRole("alertdialog")).getByRole("button", { name: i18n.t("profile.passkeys.remove") }))

    const proof = await screen.findByRole("dialog", { name: i18n.t("auth.reauthenticate.title") })
    expect(within(proof).getByText(i18n.t("profile.passkeys.needsRecentSignIn"))).toBeInTheDocument()
    expect(screen.queryByText(i18n.t("auth.reauthenticate.passkeyBody"))).not.toBeInTheDocument()

    mocks.post.mockResolvedValue(ok(undefined))
    await user.type(await within(proof).findByLabelText(i18n.t("auth.password")), "my password")
    await user.click(within(proof).getByRole("button", { name: i18n.t("auth.reauthenticate.confirm") }))

    // REVIEW-FIXES 152 F26: with the passkey the person confirmed, and no confirmation again.
    // Deliberate break, verified red: the hand-back opening the confirmation again, as before.
    await waitFor(() =>
      expect(mocks.toastSuccess).toHaveBeenCalledWith(i18n.t("profile.passkeys.removed", { name: "Work laptop" }))
    )
    expect(mocks.del).toHaveBeenCalledTimes(2)
    expect(mocks.del.mock.calls.map(([, options]) => options)).toEqual([
      { params: { path: { id: LAPTOP.id } } },
      { params: { path: { id: LAPTOP.id } } },
    ])
    expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument()
    expect(mocks.logout).not.toHaveBeenCalled()
  })
})

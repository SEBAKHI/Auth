import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import {
  cleanup,
  render,
  screen,
  waitFor,
  within,
} from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"

const get = vi.fn()
const post = vi.fn()
const put = vi.fn()
const hasPermission = vi.fn<(permission: string) => boolean>(() => true)

vi.mock("@authsystem/api/client", () => ({
  api: {
    GET: (...args: unknown[]) => get(...args),
    POST: (...args: unknown[]) => post(...args),
    PUT: (...args: unknown[]) => put(...args),
    DELETE: vi.fn(),
  },
}))

vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({ hasPermission }),
}))

import { ApplicationMachineKeysTab } from "./application-machine-keys"

const APP_ID = "11111111-1111-1111-1111-111111111111"
const PEM =
  "-----BEGIN PRIVATE KEY-----\nMIGHAgEAMBMGByqGSM49AgEGCCqGSM49AwEHBG0wawIBAQQg-test-only\n-----END PRIVATE KEY-----\n"
const KID = "q0Wd9Ywm0y8Kx5pWQZ1tQ8e3Sx0cVd1Jg2mN4kq7rTU"

const activeKey = {
  id: "22222222-2222-2222-2222-222222222222",
  applicationId: APP_ID,
  kid: "existing-kid",
  name: "Production server",
  algorithm: "ES256",
  createdAt: "2026-10-01T08:00:00Z",
  createdBy: "33333333-3333-3333-3333-333333333333",
  lastUsedAt: null,
  isRevoked: false,
  revokedAt: null,
  revokeReason: null,
}

const generated = {
  id: "44444444-4444-4444-4444-444444444444",
  kid: KID,
  clientId: "shop",
  issuer: "https://auth.example.com",
  tokenEndpoint: "https://auth.example.com/api/v1/auth/token",
  algorithm: "ES256",
  privateKeyPem: PEM,
  createdAt: "2026-10-11T08:00:00Z",
}

function renderTab() {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  })
  const view = render(
    <QueryClientProvider client={client}>
      <ApplicationMachineKeysTab appId={APP_ID} />
    </QueryClientProvider>
  )
  return { ...view, client }
}

/** What the query client's mutation cache still holds, serialized. */
function mutationCacheText(client: QueryClient) {
  return JSON.stringify(
    client
      .getMutationCache()
      .getAll()
      .map((mutation) => mutation.state)
  )
}

/** Everything the page holds right now, dialogs included, as one string. */
function pageText() {
  const values = [...document.querySelectorAll("textarea, input")].map(
    (element) => (element as HTMLInputElement).value
  )
  return [document.body.textContent ?? "", ...values].join("\n")
}

describe("application machine keys", () => {
  beforeEach(async () => {
    get.mockReset()
    post.mockReset()
    hasPermission.mockReturnValue(true)
    get.mockResolvedValue({ data: [activeKey] })
    await i18n.changeLanguage("en")
  })

  afterEach(() => cleanup())

  it("shows a generated private key once, and closing the result clears it for good", async () => {
    post.mockResolvedValue({ data: generated })
    const user = userEvent.setup()
    const { client } = renderTab()

    await screen.findByText("existing-kid")
    await user.click(screen.getByRole("button", { name: "Generate key" }))
    const form = await screen.findByRole("dialog", { name: "New application key" })
    await user.click(within(form).getByRole("button", { name: "Create" }))

    // The request asked the server to generate: no public key was sent.
    await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
    expect(post.mock.calls[0]?.[0]).toBe(
      "/api/v1/applications/{applicationId}/machine-keys"
    )
    expect(post.mock.calls[0]?.[1]).toEqual({
      params: { path: { applicationId: APP_ID } },
      body: { name: null, publicKeyJwk: null, purpose: "Machine" },
    })

    const result = await screen.findByRole("dialog", {
      name: "Application key created",
    })
    expect(within(result).getByLabelText("Private key (PEM)")).toHaveValue(PEM)
    expect(within(result).getByLabelText("Client ID")).toHaveValue("shop")
    expect(within(result).getByLabelText("Key ID (kid)")).toHaveValue(KID)
    expect(
      within(result).getByLabelText("Issuer (the assertion's audience)")
    ).toHaveValue("https://auth.example.com")
    expect(within(result).getByLabelText("Token endpoint")).toHaveValue(
      "https://auth.example.com/api/v1/auth/token"
    )
    expect(pageText()).toContain("BEGIN PRIVATE KEY")

    // Neither Escape nor a click outside closes it: that would lose the only copy.
    await user.keyboard("{Escape}")
    expect(
      screen.getByRole("dialog", { name: "Application key created" })
    ).toBeInTheDocument()

    // The footer button; the corner X closes the same way.
    const closeButtons = within(result).getAllByRole("button", {
      name: "Close",
    })
    expect(closeButtons.length).toBeGreaterThan(0)
    await user.click(closeButtons[closeButtons.length - 1]!)
    await waitFor(() =>
      expect(
        screen.queryByRole("dialog", { name: "Application key created" })
      ).not.toBeInTheDocument()
    )
    expect(pageText()).not.toContain("BEGIN PRIVATE KEY")
    // Nor does the query client keep the creation's answer.
    expect(mutationCacheText(client)).not.toContain("BEGIN PRIVATE KEY")

    // Opening the create dialog again shows a fresh form, never the old key.
    await user.click(screen.getByRole("button", { name: "Generate key" }))
    await screen.findByRole("dialog", { name: "New application key" })
    expect(pageText()).not.toContain("BEGIN PRIVATE KEY")
    expect(pageText()).not.toContain(KID)
  })

  it("downloads the private key as <kid>.pem", async () => {
    post.mockResolvedValue({ data: generated })
    const createObjectURL = vi.fn((blob: Blob) => {
      void blob
      return "blob:machine-key"
    })
    const revokeObjectURL = vi.fn()
    Object.assign(URL, { createObjectURL, revokeObjectURL })
    const clicked: string[] = []
    const click = vi
      .spyOn(HTMLAnchorElement.prototype, "click")
      .mockImplementation(function (this: HTMLAnchorElement) {
        clicked.push(this.download)
      })

    const user = userEvent.setup()
    renderTab()
    await user.click(
      await screen.findByRole("button", { name: "Generate key" })
    )
    await user.click(
      within(
        await screen.findByRole("dialog", { name: "New application key" })
      ).getByRole("button", { name: "Create" })
    )
    const result = await screen.findByRole("dialog", {
      name: "Application key created",
    })
    await user.click(within(result).getByRole("button", { name: "Download" }))

    expect(clicked).toEqual([`${KID}.pem`])
    expect(await createObjectURL.mock.calls[0]?.[0].text()).toBe(PEM)
    await waitFor(() =>
      expect(revokeObjectURL).toHaveBeenCalledWith("blob:machine-key")
    )
    click.mockRestore()
  })

  it("registers a pasted public key and shows no private key", async () => {
    post.mockResolvedValue({ data: { ...generated, privateKeyPem: null } })
    const jwk = '{"kty":"EC","crv":"P-256","x":"AAAA","y":"BBBB"}'
    const user = userEvent.setup()
    renderTab()

    await user.click(
      await screen.findByRole("button", { name: "Generate key" })
    )
    const form = await screen.findByRole("dialog", { name: "New application key" })
    await user.type(within(form).getByLabelText("Name"), "Edge server")
    await user.click(
      within(form).getByRole("radio", { name: "Use my public key" })
    )
    const textarea = within(form).getByLabelText("Public key (JWK)")
    await user.click(textarea)
    await user.paste(jwk)
    await user.click(within(form).getByRole("button", { name: "Create" }))

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
    expect(post.mock.calls[0]?.[1]).toMatchObject({
      body: { name: "Edge server", publicKeyJwk: jwk },
    })
    const result = await screen.findByRole("dialog", {
      name: "Application key created",
    })
    expect(
      within(result).queryByLabelText("Private key (PEM)")
    ).not.toBeInTheDocument()
  })

  it("puts a refused public key on its field", async () => {
    post.mockResolvedValue({
      error: {
        status: 400,
        code: "MachineKey.InvalidPublicKey",
        detail: "The public key must be a new EC P-256 key in JWK form.",
      },
    })
    const user = userEvent.setup()
    renderTab()

    await user.click(
      await screen.findByRole("button", { name: "Generate key" })
    )
    const form = await screen.findByRole("dialog", { name: "New application key" })
    await user.click(
      within(form).getByRole("radio", { name: "Use my public key" })
    )
    await user.click(within(form).getByLabelText("Public key (JWK)"))
    await user.paste('{"kty":"RSA"}')
    await user.click(within(form).getByRole("button", { name: "Create" }))

    expect(
      await within(form).findByText(/must be a new EC P-256 key/)
    ).toBeInTheDocument()
    expect(
      screen.queryByRole("dialog", { name: "Application key created" })
    ).not.toBeInTheDocument()
  })

  it("revokes after a confirmation that names the key", async () => {
    post.mockResolvedValue({ data: undefined })
    const user = userEvent.setup()
    renderTab()

    await user.click(await screen.findByRole("button", { name: "Revoke" }))
    const confirm = await screen.findByRole("alertdialog")
    expect(
      within(confirm).getByText(/Production server stops obtaining tokens/)
    ).toBeInTheDocument()
    expect(post).not.toHaveBeenCalled()

    await user.click(within(confirm).getByRole("button", { name: "Revoke" }))
    await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
    expect(post.mock.calls[0]).toEqual([
      "/api/v1/applications/{applicationId}/machine-keys/{keyId}/revoke",
      { params: { path: { applicationId: APP_ID, keyId: activeKey.id } } },
    ])
  })

  it("in every language, the revoke confirmation's two buttons say different things", async () => {
    // Arabic and Urdu use one word for "cancel" in the common catalogue; a revoke
    // button with that same word would make the confirmation a coin toss.
    for (const language of ["ar", "fa", "fr", "tr", "ur", "zh", "en"]) {
      await i18n.changeLanguage(language)
      expect(i18n.t("machineKeys.revoke"), language).not.toBe(
        i18n.t("common.cancel")
      )
    }
  })

  it("offers neither generate nor revoke without the permissions", async () => {
    hasPermission.mockImplementation(
      (permission) => permission === "apikeys:read"
    )
    renderTab()

    await screen.findByText("existing-kid")
    expect(
      screen.queryByRole("button", { name: "Generate key" })
    ).not.toBeInTheDocument()
    expect(
      screen.queryByRole("button", { name: "Revoke" })
    ).not.toBeInTheDocument()
  })

  it("creates a sign-in key when that purpose is chosen (OI-171)", async () => {
    post.mockResolvedValue({ data: { ...generated, purpose: "SignIn" } })
    const user = userEvent.setup()
    renderTab()

    await user.click(await screen.findByRole("button", { name: "Generate key" }))
    const form = await screen.findByRole("dialog", { name: "New application key" })
    expect(
      within(form).getByText(/obtains machine tokens \(client credentials\)/)
    ).toBeInTheDocument()
    await user.click(within(form).getByRole("radio", { name: "Sign-in" }))
    expect(
      within(form).getByText(/completes the sign-ins sent to its server-side redirect URIs/)
    ).toBeInTheDocument()
    await user.click(within(form).getByRole("button", { name: "Create" }))

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
    expect(post.mock.calls[0]?.[1]?.body).toEqual({
      name: null,
      publicKeyJwk: null,
      purpose: "SignIn",
    })
  })

  it("names each key's purpose in the list, a key from before purposes as Machine", async () => {
    get.mockResolvedValue({
      data: [
        activeKey,
        { ...activeKey, id: "55555555-5555-5555-5555-555555555555", kid: "sign-in-kid", name: "Web server", purpose: "SignIn" },
      ],
    })
    renderTab()

    const machineRow = (await screen.findByText("existing-kid")).closest("tr")!
    const signInRow = screen.getByText("sign-in-kid").closest("tr")!
    expect(within(machineRow).getByText("Machine")).toBeInTheDocument()
    expect(within(signInRow).getByText("Sign-in")).toBeInTheDocument()
    expect(screen.getByRole("columnheader", { name: /Purpose/ })).toBeInTheDocument()
  })

  it("creates a delegation key for a holder of applications:update (OI-293)", async () => {
    post.mockResolvedValue({ data: { ...generated, purpose: "Delegation" } })
    const user = userEvent.setup()
    renderTab()

    await user.click(await screen.findByRole("button", { name: "Generate key" }))
    const form = await screen.findByRole("dialog", { name: "New application key" })
    await user.click(within(form).getByRole("radio", { name: "Delegation" }))
    expect(
      within(form).getByText(/acts for this application's signed-in users/)
    ).toBeInTheDocument()
    await user.click(within(form).getByRole("button", { name: "Create" }))

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
    expect(post.mock.calls[0]?.[1]?.body).toEqual({
      name: null,
      publicKeyJwk: null,
      purpose: "Delegation",
    })
  })

  it("does not offer a delegation key without applications:update, the server's second gate", async () => {
    hasPermission.mockImplementation((permission) => permission !== "applications:update")
    const user = userEvent.setup()
    renderTab()

    await user.click(await screen.findByRole("button", { name: "Generate key" }))
    const form = await screen.findByRole("dialog", { name: "New application key" })
    expect(within(form).getByRole("radio", { name: "Sign-in" })).toBeInTheDocument()
    expect(within(form).queryByRole("radio", { name: "Delegation" })).not.toBeInTheDocument()
  })

  it.each([["Delegation"], [3]])(
    "names a delegation key Delegation in the list, whether the purpose comes as %s",
    async (purpose) => {
      get.mockResolvedValue({
        data: [{ ...activeKey, kid: "delegation-kid", name: "Assistant server", purpose }],
      })
      renderTab()

      const row = (await screen.findByText("delegation-kid")).closest("tr")!
      expect(within(row).getByText("Delegation")).toBeInTheDocument()
      expect(within(row).queryByText("Machine")).not.toBeInTheDocument()
    }
  )
})

describe("the machine directory switch (OI-202)", () => {
  const ACCESS_PATH = "/api/v1/applications/{applicationId}/machine-keys/access"

  beforeEach(async () => {
    get.mockReset()
    put.mockReset()
    hasPermission.mockReturnValue(true)
    get.mockImplementation((path: string) =>
      Promise.resolve({
        data:
          path === ACCESS_PATH ? { organizationsReadAll: true } : [activeKey],
      })
    )
    await i18n.changeLanguage("en")
  })

  afterEach(() => cleanup())

  it("shows the consent as the server holds it, naming the scope and its bounds", async () => {
    renderTab()

    const toggle = await screen.findByRole("switch", {
      name: "Organization directory for the application's server",
    })
    await waitFor(() => expect(toggle).toBeChecked())
    expect(toggle).toBeEnabled()
    const bounds =
      /^organizations\.read\.all: .*in every organization that enabled this application, and in no other\.$/
    expect(screen.getByText(bounds)).toBeInTheDocument()
    expect(get).toHaveBeenCalledWith(ACCESS_PATH, {
      params: { path: { applicationId: APP_ID } },
    })
  })

  it("switching it off sends exactly the new value to the access endpoint", async () => {
    put.mockResolvedValue({ data: { organizationsReadAll: false } })
    const user = userEvent.setup()
    renderTab()

    const toggle = await screen.findByRole("switch", {
      name: "Organization directory for the application's server",
    })
    await waitFor(() => expect(toggle).toBeChecked())
    await user.click(toggle)

    await waitFor(() => expect(put).toHaveBeenCalledTimes(1))
    expect(put).toHaveBeenCalledWith(ACCESS_PATH, {
      params: { path: { applicationId: APP_ID } },
      body: { organizationsReadAll: false },
    })
  })

  it("stays off after switching it off, even while a read would still say on", async () => {
    // The GET mock keeps answering true: the switch must show the stored
    // value the PUT answered, not snap back to a stale or refetched read.
    put.mockResolvedValue({ data: { organizationsReadAll: false } })
    const user = userEvent.setup()
    renderTab()

    const toggle = await screen.findByRole("switch", {
      name: "Organization directory for the application's server",
    })
    await waitFor(() => expect(toggle).toBeChecked())
    await user.click(toggle)

    await waitFor(() => expect(put).toHaveBeenCalledTimes(1))
    await waitFor(() => expect(toggle).toBeEnabled())
    expect(toggle).not.toBeChecked()
  })

  it("binds the label to the switch only while the switch is shown", async () => {
    get.mockImplementation((path: string) =>
      path === ACCESS_PATH
        ? new Promise(() => {})
        : Promise.resolve({ data: [activeKey] })
    )
    renderTab()

    await screen.findByText("existing-kid")
    const label = screen.getByText(
      "Organization directory for the application's server"
    )
    expect(label).not.toHaveAttribute("for")
  })

  it("cannot be changed without the permission to create keys", async () => {
    hasPermission.mockImplementation(
      (permission) => permission === "apikeys:read"
    )
    renderTab()

    const toggle = await screen.findByRole("switch", {
      name: "Organization directory for the application's server",
    })
    await waitFor(() => expect(toggle).toBeChecked())
    expect(toggle).toBeDisabled()
  })

  it("shows no switch, never one that reads off, until the server has answered", async () => {
    let answer: (value: unknown) => void = () => {}
    get.mockImplementation((path: string) =>
      path === ACCESS_PATH
        ? new Promise((resolve) => (answer = resolve))
        : Promise.resolve({ data: [activeKey] })
    )
    renderTab()

    await screen.findByText("existing-kid")
    expect(
      screen.getByText("Organization directory for the application's server")
    ).toBeInTheDocument()
    expect(screen.queryByRole("switch")).not.toBeInTheDocument()

    answer({ data: { organizationsReadAll: true } })
    expect(await screen.findByRole("switch")).toBeChecked()
  })

  it("shows no switch when the server could not be read", async () => {
    get.mockImplementation((path: string) =>
      path === ACCESS_PATH
        ? Promise.reject(new Error("unreachable"))
        : Promise.resolve({ data: [activeKey] })
    )
    renderTab()

    await screen.findByText("existing-kid")
    const field = screen
      .getByText("Organization directory for the application's server")
      .closest('[data-slot="field"]')
    expect(field).not.toBeNull()
    // The placeholder goes once the read has failed, and no switch replaces it.
    await waitFor(() =>
      expect(field!.querySelector('[data-slot="skeleton"]')).toBeNull()
    )
    expect(screen.queryByRole("switch")).not.toBeInTheDocument()
  })

  it("names the switch in every language", async () => {
    for (const language of ["en", "ar", "tr", "fr", "zh", "ur", "fa"]) {
      await i18n.changeLanguage(language)
      expect(i18n.t("machineKeys.directoryAccess")).not.toBe(
        "machineKeys.directoryAccess"
      )
      expect(i18n.t("machineKeys.directoryAccessHint")).toMatch(
        /^organizations\.read\.all/
      )
    }
  })
})

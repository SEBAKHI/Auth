import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { MemoryRouter } from "react-router-dom"
import { beforeEach, describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"
import { RecentProofContext } from "@authsystem/auth/recent-proof"
import { en } from "@authsystem/i18n/locales/en"

import { BulkCreatePage } from "./bulk-create-page"

/**
 * The page that adds several people (owner, 2026-12-21). Deliberate breaks, each
 * verified red: the taken addresses sent; the platform role offered with the
 * welcome message; the passwords dialog left out, or closed by Escape; the
 * manual entry sent bare, past the window that asks for a proof; the page usable
 * with email off; a platform role offered while a new account cannot take it.
 */

const { get, post } = vi.hoisted(() => ({ get: vi.fn(), post: vi.fn() }))

vi.mock("@authsystem/api/client", () => ({
  api: {
    GET: (...args: unknown[]) => get(...args),
    POST: (...args: unknown[]) => post(...args),
  },
}))
vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({ hasPermission: () => true, user: { id: "viewer" } }),
}))
vi.mock("@authsystem/api/password-policy", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@authsystem/api/password-policy")>()),
  usePasswordPolicy: () => ({ policy: undefined, isPending: false }),
}))

const ROLES = [
  { id: "r-app", name: "Shop clerk", applicationId: "shop", applicationName: "Shop", permissions: ["shop:read"], canGrant: true },
  { id: "r-admin", name: "Platform admin", applicationId: null, permissions: ["users:read"], canGrant: true },
]
let emailSending = true
let enforcing = false
const proof = vi.fn<(send: () => Promise<unknown>) => Promise<unknown>>()

function renderPage() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  render(
    <QueryClientProvider client={client}>
      <RecentProofContext value={proof as never}>
        <MemoryRouter initialEntries={["/users/bulk"]}>
          <BulkCreatePage />
        </MemoryRouter>
      </RecentProofContext>
    </QueryClientProvider>
  )
  return userEvent.setup()
}

const bc = en.users.bulkCreate
const sentTo = (path: string) =>
  post.mock.calls.filter(([called]) => called === path).map(([, options]) => options.body)

beforeEach(() => {
  emailSending = true
  enforcing = false
  get.mockReset().mockImplementation((path: string) =>
    Promise.resolve({
      data:
        path === "/api/v1/Users/creation-options"
          ? { emailSending, mostByHand: 20, mostWithWelcome: 100, platformRolesAtCreation: !enforcing }
          : ROLES,
    })
  )
  post.mockReset().mockImplementation((path: string, options: { body: Record<string, unknown> }) => {
    if (path === "/api/v1/Users/bulk/check") {
      const emails = options.body.emails as string[]
      return Promise.resolve({
        data: emails.map((email) => ({
          email,
          state: email.startsWith("taken") ? "Taken" : email.includes("@") ? "Available" : "Invalid",
        })),
      })
    }
    const people = options.body.people as Array<{ email: string }>
    return Promise.resolve({
      data: {
        created: people.flatMap((p, index) => (p.email.startsWith("refused") ? [] : [{ index, userId: `u-${index}`, roleError: null }])),
        refused: people.flatMap((p, index) =>
          p.email.startsWith("refused") ? [{ index, error: { code: "User.PasswordTooShort", detail: "Too short." } }] : []
        ),
      },
    })
  })
  proof.mockReset().mockImplementation((send) => send())
})

describe("the welcome message", () => {
  it("checks the pasted addresses, and adds only the ones that are free", { timeout: 15_000 }, async () => {
    const user = renderPage()
    // Pasted, as an administrator brings a list: typed key by key, it outlasted a busy runner's timeout.
    await user.click(await screen.findByLabelText(bc.pasteLabel))
    await user.paste("rana@example.test Rana Haddad\ntaken@example.test\nnot an address\nRANA@example.test")
    await user.click(screen.getByRole("button", { name: bc.check }))

    const list = await screen.findByRole("list", { name: bc.pasteLabel })
    const items = within(list).getAllByRole("listitem")
    expect(items).toHaveLength(4)
    ;[bc.states.available, bc.states.taken, bc.states.invalid, bc.states.duplicate].forEach((state, index) =>
      expect(items[index]).toHaveTextContent(state)
    )

    await user.click(screen.getByRole("button", { name: bc.createWelcome.replace("{{count}}", "1") }))

    await waitFor(() => expect(sentTo("/api/v1/Users/bulk/welcome")).toHaveLength(1))
    expect(sentTo("/api/v1/Users/bulk/welcome")[0]).toEqual({
      people: [expect.objectContaining({ email: "rana@example.test", firstName: "Rana", lastName: "Haddad", password: null, accountType: 1, preferredLanguage: "en" })],
    })
    // The one added leaves the list; the others stay, with what was wrong with them.
    const after = screen.getByRole("list", { name: bc.pasteLabel })
    await waitFor(() => expect(within(after).queryByText("rana@example.test")).toBeNull())
    expect(within(after).getByText("taken@example.test")).toBeVisible()
  })

  it("offers no role that gives authority over the platform, and says where those are given", async () => {
    const user = renderPage()
    await screen.findByText(bc.welcomeRolesNote)

    await user.click(screen.getByRole("combobox", { name: bc.role }))
    expect(await screen.findByRole("option", { name: /Shop clerk/ })).toBeVisible()
    expect(screen.queryByRole("option", { name: /Platform admin/ })).toBeNull()
  })
})

describe("the manual entry", () => {
  it("adds each person with the password on screen, behind the proof window, and shows the passwords once", { timeout: 15_000 }, async () => {
    const user = renderPage()
    await user.click(await screen.findByRole("tab", { name: bc.manualTab }))
    const first = screen.getByRole("group", { name: bc.personNumber.replace("{{number}}", "1") })
    await user.type(within(first).getByLabelText(en.common.email), "new@example.test")
    await user.type(within(first).getByLabelText(en.users.firstName), "Sami")
    await user.type(within(first).getByLabelText(en.users.lastName), "Nasser")
    const password = (within(first).getByLabelText(en.users.password) as HTMLInputElement).value
    expect(password).toHaveLength(20)

    await user.click(screen.getByRole("button", { name: bc.addRow }))
    const second = screen.getByRole("group", { name: bc.personNumber.replace("{{number}}", "2") })
    await user.type(within(second).getByLabelText(en.common.email), "refused@example.test")
    await user.click(screen.getByRole("button", { name: bc.createManual.replace("{{count}}", "2") }))

    const dialog = await screen.findByRole("dialog", { name: bc.passwordsTitle })
    expect(proof).toHaveBeenCalledTimes(1)
    expect(sentTo("/api/v1/Users/bulk")[0]).toMatchObject({
      requirePasswordChange: true,
      people: [{ email: "new@example.test", password, firstName: "Sami" }, { email: "refused@example.test" }],
    })
    expect(within(dialog).getByText("new@example.test")).toBeVisible()
    expect(within(dialog).getByText(password)).toBeVisible()
    expect(within(dialog).queryByText("refused@example.test")).toBeNull()

    // An Escape, or a click beside it, does not throw away the only copy of the passwords.
    await user.keyboard("{Escape}")
    expect(screen.getByRole("dialog", { name: bc.passwordsTitle })).toBeVisible()
    await user.click(within(dialog).getByRole("button", { name: en.common.close }))
    await waitFor(() => expect(screen.queryByRole("dialog", { name: bc.passwordsTitle })).toBeNull())
    // The refused one stays, with its reason; the added one is gone, and its password with it.
    expect(screen.getByText("Too short.")).toBeVisible()
    expect(screen.queryByDisplayValue(password)).toBeNull()
  })
})

it("offers no platform role while a new account cannot take one, and says why", async () => {
  enforcing = true
  const user = renderPage()
  await user.click(await screen.findByRole("tab", { name: bc.manualTab }))

  expect(await screen.findByText(bc.enforcementRolesNote)).toBeVisible()
  await user.click(screen.getByRole("combobox", { name: bc.role }))
  expect(await screen.findByRole("option", { name: /Shop clerk/ })).toBeVisible()
  expect(screen.queryByRole("option", { name: /Platform admin/ })).toBeNull()
})

it("checks the list again when a save stops part-way, so the ones added read as taken", async () => {
  const user = renderPage()
  await user.click(await screen.findByLabelText(bc.pasteLabel))
  await user.paste("rana@example.test")
  await user.click(screen.getByRole("button", { name: bc.check }))
  await screen.findByRole("list", { name: bc.pasteLabel })
  post.mockImplementationOnce(() => Promise.resolve({ error: { status: 500, code: "Http.InternalServerError" } }))

  await user.click(screen.getByRole("button", { name: bc.createWelcome.replace("{{count}}", "1") }))

  await waitFor(() => expect(sentTo("/api/v1/Users/bulk/check")).toHaveLength(2))
})

it("adds nobody while email sending is off, and says why", async () => {
  emailSending = false
  renderPage()

  expect(await screen.findByText(bc.emailOffTitle)).toBeVisible()
  expect(screen.queryByRole("tab")).toBeNull()
  expect(screen.getByRole("link", { name: bc.emailOffAction })).toHaveAttribute("href", "/admin/system-settings/Email")
})

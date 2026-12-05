import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { cleanup, render, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"

/**
 * OI-293 P3 (T7): the default role for new members in the edit dialog. It offers
 * the application's roles and "None", keeps a stored role whatever its state,
 * sends the field only when it changed (null otherwise, which the API reads as
 * "unchanged"), and its hint says when the role is given: once to each person at
 * their next entry while the application is open to everyone, earlier members
 * included (owner decision Q7 (a)); while the application is restricted, that it
 * is given only once it is open. The API is answered at the typed client.
 */

const get = vi.fn()
const put = vi.fn()

vi.mock("@authsystem/api/client", () => ({
  api: {
    GET: (...args: unknown[]) => get(...args),
    POST: vi.fn(),
    PUT: (...args: unknown[]) => put(...args),
    DELETE: vi.fn(),
  },
}))

import { ApplicationEditDialog } from "./application-dialogs"

const APP_ID = "44444444-4444-4444-4444-444444444444"
const MEMBER = "55555555-5555-5555-5555-555555555555"
const SUPPORT = "66666666-6666-6666-6666-666666666666"
const RETIRED = "77777777-7777-7777-7777-777777777777"
const EMPTY_GUID = "00000000-0000-0000-0000-000000000000"

const ROLES = [
  { id: MEMBER, name: "Member", isActive: true },
  { id: SUPPORT, name: "Support", isActive: true },
  { id: RETIRED, name: "Retired", isActive: false },
]

function detail(
  defaultMemberRoleId: string | null,
  accessMode: "Everyone" | "Restricted" = "Everyone"
) {
  return {
    id: APP_ID,
    code: "SHOP",
    name: "Shop",
    baseUrl: "https://shop.example.com",
    isActive: true,
    accessMode,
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
    defaultMemberRoleId,
  }
}

function ok<T>(data: T) {
  return Promise.resolve({
    data,
    response: new Response(null, { status: 200 }),
  })
}

function answer(
  defaultMemberRoleId: string | null,
  accessMode: "Everyone" | "Restricted" = "Everyone"
) {
  get.mockImplementation((path: string) => {
    if (path === "/api/v1/Applications/{id}/roles") return ok(ROLES)
    if (path === "/api/v1/Applications/{id}/mfa-readiness") {
      return ok({ activeUsers: 0, withQualifyingFactor: 0, withoutQualifyingFactor: 0, windowDays: 30 })
    }
    return ok(detail(defaultMemberRoleId, accessMode))
  })
}

function renderEdit() {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  })
  return render(
    <QueryClientProvider client={client}>
      <ApplicationEditDialog
        open
        onOpenChange={() => {}}
        application={{ id: APP_ID, name: "Shop" }}
      />
    </QueryClientProvider>
  )
}

const picker = () =>
  screen.findByRole("combobox", { name: i18n.t("applications.defaultMemberRole") })

async function save(user: ReturnType<typeof userEvent.setup>) {
  await user.click(screen.getByRole("button", { name: i18n.t("common.save") }))
  await waitFor(() => expect(put).toHaveBeenCalled())
  return put.mock.calls[0][1].body as Record<string, unknown>
}

beforeEach(async () => {
  await i18n.changeLanguage("en")
  put.mockImplementation(() => ok(detail(null)))
})

afterEach(() => {
  cleanup()
  vi.clearAllMocks()
})

describe("the default role for new members in the edit dialog", () => {
  it("offers None and the application's active roles, and keeps a stored inactive role", async () => {
    answer(RETIRED)
    const user = userEvent.setup()
    renderEdit()

    const select = await picker()
    await waitFor(() => expect(select).toHaveTextContent(`Retired (${i18n.t("common.inactive")})`))

    await user.click(select)
    const options = (await screen.findAllByRole("option")).map((option) => option.textContent)
    expect(options).toEqual([
      i18n.t("common.none"),
      "Member",
      "Support",
      `Retired (${i18n.t("common.inactive")})`,
    ])
  })

  it("a save that leaves the role alone sends null, so the API checks nothing", async () => {
    answer(MEMBER)
    const user = userEvent.setup()
    renderEdit()

    await waitFor(async () => expect(await picker()).toHaveTextContent("Member"))
    const body = await save(user)

    expect(body).toHaveProperty("defaultMemberRoleId", null)
  })

  it("choosing a role sends its id", async () => {
    answer(null)
    const user = userEvent.setup()
    renderEdit()

    const select = await picker()
    await waitFor(() => expect(select).toHaveTextContent(i18n.t("common.none")))
    await user.click(select)
    await user.click(await screen.findByRole("option", { name: "Support" }))
    const body = await save(user)

    expect(body.defaultMemberRoleId).toBe(SUPPORT)
  })

  it("choosing None for a stored role sends the empty id, which clears it", async () => {
    answer(MEMBER)
    const user = userEvent.setup()
    renderEdit()

    const select = await picker()
    await waitFor(() => expect(select).toHaveTextContent("Member"))
    await user.click(select)
    await user.click(await screen.findByRole("option", { name: i18n.t("common.none") }))
    const body = await save(user)

    expect(body.defaultMemberRoleId).toBe(EMPTY_GUID)
  })

  it("while the application is open to everyone, the hint says earlier members receive it too", async () => {
    answer(null, "Everyone")
    renderEdit()
    await picker()

    const hint = i18n.t("applications.defaultMemberRoleHint")
    expect(await screen.findByText(hint)).toBeInTheDocument()
    // Owner decision Q7 (a): never "new members only".
    expect(hint).toMatch(/including people who used it before/)
    expect(hint).toMatch(/strangers included/)
    expect(screen.queryByText(i18n.t("applications.defaultMemberRoleHintRestricted"))).not.toBeInTheDocument()
  })

  it("while the application is restricted, the picker stays usable and the hint says when it is given", async () => {
    answer(null, "Restricted")
    renderEdit()

    const select = await picker()
    expect(select).toBeEnabled()
    expect(
      await screen.findByText(i18n.t("applications.defaultMemberRoleHintRestricted"))
    ).toBeInTheDocument()
    expect(screen.queryByText(i18n.t("applications.defaultMemberRoleHint"))).not.toBeInTheDocument()
  })
})

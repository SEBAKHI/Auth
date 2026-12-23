import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { MemoryRouter, Route, Routes } from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"
import { PERMISSIONS } from "@/lib/constants"

const apiCall = vi.fn()
const grantedPermissions = new Set<string>()

const user = {
  id: "11111111-1111-1111-1111-111111111111",
  email: "operator@example.test",
  displayName: "Console Operator",
  firstName: "Console",
  lastName: "Operator",
  status: "Active",
  emailConfirmed: false,
  phoneConfirmed: false,
  twoFactorEnabled: false,
  preferredLanguage: "en",
  timeZone: "UTC",
  createdAt: "2026-08-20T07:00:00Z",
  // What the API says this administrator may do here; absent = an older API.
  allowedActions: undefined as Record<string, boolean | null> | undefined,
  // Absent = an API from before account types.
  accountType: undefined as string | undefined,
}

vi.mock("@authsystem/api/client", () => {
  const request = (path: string, options?: unknown) => {
    apiCall(path, options)
    if (path === "/api/v1/Users/{id}") {
      return Promise.resolve({ data: user })
    }
    return Promise.resolve({ data: [] })
  }
  return {
    api: {
      GET: request,
      POST: request,
      PUT: request,
      PATCH: request,
      DELETE: request,
    },
  }
})

vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({
    hasPermission: (permission: string) => grantedPermissions.has(permission),
  }),
}))

vi.mock("@authsystem/api/use-profile-image", () => ({
  useProfileImage: () => ({
    pending: false,
    onChange: vi.fn(),
    onRemove: vi.fn(),
  }),
}))

vi.mock("@authsystem/ui/crumbs", () => ({
  usePageBreadcrumb: () => undefined,
}))

vi.mock("@authsystem/ui/data-table/data-table", () => ({
  DataTable: () => <div data-testid="data-table" />,
}))

vi.mock("@authsystem/ui/common/detail-list", () => ({
  DetailList: () => <div data-testid="detail-list" />,
}))

vi.mock("@authsystem/ui/common/avatar-menu", () => ({
  AvatarMenu: () => <div data-testid="avatar-menu" />,
}))

vi.mock("@authsystem/ui/common/entity-avatar", () => ({
  EntityAvatar: () => <div data-testid="entity-avatar" />,
}))

vi.mock("./user-form-dialog", () => ({
  UserFormDialog: ({ open }: { open: boolean }) =>
    open ? <div role="dialog" aria-label="Edit user" /> : null,
}))

vi.mock("./user-roles-dialog", () => ({
  UserRolesDialog: ({ open }: { open: boolean }) =>
    open ? <div role="dialog" aria-label="Manage roles" /> : null,
}))

vi.mock("./user-permissions-dialog", () => ({
  UserPermissionsDialog: ({ open }: { open: boolean }) =>
    open ? <div role="dialog" aria-label="Manage permissions" /> : null,
}))

vi.mock("@authsystem/ui/common/verify-email-dialog", () => ({
  VerifyEmailDialog: ({ open }: { open: boolean }) =>
    open ? <div role="dialog" aria-label="Confirm email" /> : null,
}))

import { UserDetailPage } from "./user-detail-page"

function renderPage(permissions: string[]) {
  grantedPermissions.clear()
  permissions.forEach((permission) => grantedPermissions.add(permission))
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  })
  return render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[`/users/${user.id}`]}>
        <Routes>
          <Route path="/users/:id" element={<UserDetailPage />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  )
}

type UserEventApi = ReturnType<typeof userEvent.setup>

/**
 * The surface puts exactly one action out front - the primary - and everything
 * else behind the named menu. These helpers ask for an action by NAME and let
 * the surface decide where it lives, so a change of which action is promoted
 * does not rewrite every case below.
 */
function promotedActions() {
  return [
    ...document.querySelectorAll<HTMLElement>(
      '[data-slot="page-action-surface-action"]'
    ),
  ]
}

async function openActionMenu(api: UserEventApi) {
  await api.click(screen.getByRole("button", { name: "Actions" }))
  return within(await screen.findByRole("menu"))
}

/** Every action the page offers: the primary first, then the menu, in order. */
async function actionLabels(api: UserEventApi) {
  const labels: (string | null)[] = []

  labels.push(...promotedActions().map((button) => button.textContent))

  if (screen.queryByRole("button", { name: "Actions" })) {
    const menu = await openActionMenu(api)
    labels.push(
      ...menu.getAllByRole("menuitem").map((item) => item.textContent)
    )
    await api.keyboard("{Escape}")
  }

  return labels
}

async function clickAction(api: UserEventApi, name: string | RegExp) {
  const promoted = screen.queryByRole("button", { name })
  if (promoted && promotedActions().includes(promoted)) {
    await api.click(promoted)
    return
  }

  const menu = await openActionMenu(api)
  await api.click(menu.getByRole("menuitem", { name }))
}

describe("UserDetailPage action surface", () => {
  beforeEach(async () => {
    apiCall.mockClear()
    grantedPermissions.clear()
    await i18n.changeLanguage("en")
  })

  it.each([
    [PERMISSIONS.users.update, ["Edit"]],
    [PERMISSIONS.users.manageRoles, ["Manage roles"]],
    [PERMISSIONS.users.managePermissions, ["Manage permissions"]],
    [
      PERMISSIONS.users.manage,
      [
        "Send password reset email",
        "Resend confirmation email",
        "Lock",
        "Deactivate account",
      ],
    ],
    [PERMISSIONS.users.delete, ["Delete"]],
  ])("exposes only actions allowed by %s", async (permission, expected) => {
    renderPage([permission])
    const userEventApi = userEvent.setup()
    await screen.findByText("Console Operator", { selector: "h1" })

    expect(await actionLabels(userEventApi)).toEqual(expected)
  })

  it("connects visible edit, assignment, email, status, and danger actions", async () => {
    renderPage([
      PERMISSIONS.users.update,
      PERMISSIONS.users.manageRoles,
      PERMISSIONS.users.managePermissions,
      PERMISSIONS.users.manage,
      PERMISSIONS.users.delete,
    ])
    const userEventApi = userEvent.setup()
    await screen.findByText("Console Operator", { selector: "h1" })

    await clickAction(userEventApi, "Edit")
    expect(screen.getByRole("dialog", { name: "Edit user" })).toBeVisible()
    await clickAction(userEventApi, "Manage roles")
    expect(screen.getByRole("dialog", { name: "Manage roles" })).toBeVisible()
    await clickAction(userEventApi, "Manage permissions")
    expect(
      screen.getByRole("dialog", { name: "Manage permissions" })
    ).toBeVisible()

    await clickAction(userEventApi, "Send password reset email")
    // The administrator's own endpoint (S13, D7): users.manage, no bot check, and
    // the account named by its id; the link goes to the account's own address.
    await waitFor(() =>
      expect(apiCall).toHaveBeenCalledWith("/api/v1/Users/{id}/password-reset", {
        params: { path: { id: user.id } },
      })
    )
    expect(apiCall).not.toHaveBeenCalledWith("/api/v1/Auth/forgot-password", expect.anything())
  })

  it("keeps destructive and confirm-required actions behind dialogs", async () => {
    renderPage([PERMISSIONS.users.manage, PERMISSIONS.users.delete])
    const userEventApi = userEvent.setup()
    await screen.findByText("Console Operator", { selector: "h1" })

    await clickAction(userEventApi, "Lock")
    expect(
      screen.getByRole("alertdialog", { name: "Lock account" })
    ).toBeVisible()
    await userEventApi.click(screen.getByRole("button", { name: "Cancel" }))

    const menu = await openActionMenu(userEventApi)
    expect(menu.getByRole("menuitem", { name: "Delete" })).toHaveAttribute(
      "data-variant",
      "destructive"
    )
    await userEventApi.click(menu.getByRole("menuitem", { name: "Delete" }))
    expect(
      screen.getByRole("alertdialog", { name: "Delete user" })
    ).toBeVisible()
  })
})

/**
 * The actions that change a person's access, driven to the request they send.
 *
 * Which of these the page offers depends on the account's current state - you
 * cannot unlock an account that is not locked - so each case sets the state
 * first and then asserts on the call, not on the button.
 *
 * Restoring access (unlock, activate) acts on the click; taking it away asks
 * first. Both halves of that rule are pinned here.
 */
describe("acting on a user's access", () => {
  const originalStatus = user.status

  afterEach(() => {
    user.status = originalStatus
    user.emailConfirmed = false
  })

  it("unlocks a locked account straight from the action", async () => {
    user.status = "Locked"
    renderPage([PERMISSIONS.users.manage])
    const userEventApi = userEvent.setup()
    await screen.findByText("Console Operator", { selector: "h1" })

    await clickAction(userEventApi, "Unlock")

    await waitFor(() =>
      expect(apiCall).toHaveBeenCalledWith(
        "/api/v1/Users/{id}/unlock",
        expect.anything()
      )
    )
  }, 15_000)

  it("activates an inactive account straight from the action", async () => {
    user.status = "Inactive"
    renderPage([PERMISSIONS.users.manage])
    const userEventApi = userEvent.setup()
    await screen.findByText("Console Operator", { selector: "h1" })

    await clickAction(userEventApi, "Activate account")

    await waitFor(() =>
      expect(apiCall).toHaveBeenCalledWith(
        "/api/v1/Users/{id}/activate",
        expect.anything()
      )
    )
  }, 15_000)

  // It used to act on the click here and ask in the list. Deactivating signs the
  // person out everywhere, so both places ask, naming the person.
  // Deliberate break, verified red: send the request from the action itself.
  it("asks before it deactivates, and sends nothing until the answer", async () => {
    apiCall.mockClear()
    renderPage([PERMISSIONS.users.manage])
    const userEventApi = userEvent.setup()
    await screen.findByText("Console Operator", { selector: "h1" })
    const sent = () =>
      apiCall.mock.calls.filter(
        ([path]) => path === "/api/v1/Users/{id}/deactivate"
      )

    await clickAction(userEventApi, "Deactivate account")
    const question = await screen.findByRole("alertdialog", {
      name: "Deactivate this account?",
    })
    expect(question).toHaveTextContent("Console Operator")
    await userEventApi.click(screen.getByRole("button", { name: "Cancel" }))
    await waitFor(() => expect(screen.queryByRole("alertdialog")).toBeNull())
    expect(sent()).toHaveLength(0)

    await clickAction(userEventApi, "Deactivate account")
    await userEventApi.click(
      await screen.findByRole("button", { name: "Deactivate account" })
    )
    await waitFor(() => expect(sent()).toHaveLength(1))
    // Answered: the question closes by itself.
    await waitFor(() => expect(screen.queryByRole("alertdialog")).toBeNull())
  }, 15_000)

  it("locks only after the reason dialog is confirmed", async () => {
    renderPage([PERMISSIONS.users.manage])
    const userEventApi = userEvent.setup()
    await screen.findByText("Console Operator", { selector: "h1" })

    await clickAction(userEventApi, "Lock")
    const dialog = await screen.findByRole("alertdialog", {
      name: "Lock account",
    })
    // Opening the dialog is not the action.
    expect(apiCall).not.toHaveBeenCalledWith(
      "/api/v1/Users/{id}/lock",
      expect.anything()
    )

    await userEventApi.click(
      within(dialog).getByRole("button", { name: "Lock" })
    )
    await waitFor(() =>
      expect(apiCall).toHaveBeenCalledWith(
        "/api/v1/Users/{id}/lock",
        expect.anything()
      )
    )
  }, 15_000)

  it("offers to resend confirmation while the address is unconfirmed", async () => {
    renderPage([PERMISSIONS.users.manage])
    const userEventApi = userEvent.setup()
    await screen.findByText("Console Operator", { selector: "h1" })

    await clickAction(userEventApi, /resend|confirmation/i)

    expect(await screen.findByRole("dialog")).toBeInTheDocument()
  }, 15_000)
})

/**
 * OI-224: the page offers an account action only when the API would accept it
 * from this administrator — the account's `allowedActions`, which the API
 * computes with the rules the actions enforce. A refused action is hidden, not
 * disabled; a response without the field (an older API) keeps every control.
 * Deliberate break: ignore one field in the page.
 */
describe("moving the account between the team and the users", () => {
  beforeEach(async () => {
    apiCall.mockClear()
    await i18n.changeLanguage("en")
  })
  afterEach(() => {
    user.accountType = undefined
    user.allowedActions = undefined
  })

  it.each([
    ["User", "Move to the team", 1],
    ["Team", "Move to users", 2],
  ])(
    "offers a %s account the other type, and sends it",
    async (type, name, sent) => {
      user.accountType = type
      const api = userEvent.setup()
      renderPage([PERMISSIONS.users.read, PERMISSIONS.users.update])
      await screen.findByTestId("detail-list")

      await clickAction(api, name)

      expect(apiCall).toHaveBeenCalledWith("/api/v1/Users/{id}/account-type", {
        params: { path: { id: user.id } },
        body: { accountType: sent },
      })
    }
  )

  it.each([
    ["on an API from before account types", undefined, undefined],
    [
      "while the account holds authority over the platform",
      "Team",
      { leaveTeam: false },
    ],
    ["when the account may not be edited", "User", { update: false }],
  ])("is not offered %s", async (_when, type, allowedActions) => {
    user.accountType = type
    user.allowedActions = allowedActions
    const api = userEvent.setup()
    renderPage([
      PERMISSIONS.users.read,
      PERMISSIONS.users.update,
      PERMISSIONS.users.manageRoles,
    ])
    await screen.findByTestId("detail-list")

    const offered = await actionLabels(api)
    expect(offered).toContain("Manage roles")
    expect(offered).not.toContain("Move to users")
    expect(offered).not.toContain("Move to the team")
  })
})

describe("the account's allowed actions", () => {
  const ALL = [
    PERMISSIONS.users.update,
    PERMISSIONS.users.manageRoles,
    PERMISSIONS.users.managePermissions,
    PERMISSIONS.users.manage,
    PERMISSIONS.users.delete,
  ]
  const refusedEverything = {
    update: false,
    profileImage: false,
    lock: false,
    unlock: false,
    activate: false,
    deactivate: false,
    delete: false,
    permanentDelete: false,
  }

  beforeEach(async () => {
    apiCall.mockClear()
    await i18n.changeLanguage("en")
  })

  afterEach(() => {
    user.allowedActions = undefined
    user.status = "Active"
  })

  it("hides every action the API would refuse, and keeps the rest", async () => {
    user.allowedActions = refusedEverything
    renderPage(ALL)
    const userEventApi = userEvent.setup()
    await screen.findByText("Console Operator", { selector: "h1" })

    expect(await actionLabels(userEventApi)).toEqual([
      "Manage roles",
      "Manage permissions",
      "Send password reset email",
      "Resend confirmation email",
    ])
    expect(screen.getByTestId("entity-avatar")).toBeInTheDocument()
    expect(screen.queryByTestId("avatar-menu")).not.toBeInTheDocument()
  })

  it.each([
    ["update", "Active", "Edit"],
    ["lock", "Active", "Lock"],
    ["deactivate", "Active", "Deactivate account"],
    ["delete", "Active", "Delete"],
    ["unlock", "Locked", "Unlock"],
    ["activate", "Inactive", "Activate account"],
  ])(
    "hides %s alone when only it is refused",
    async (field, status, label) => {
      user.status = status
      user.allowedActions = { [field]: false }
      renderPage(ALL)
      const userEventApi = userEvent.setup()
      await screen.findByText("Console Operator", { selector: "h1" })

      const labels = await actionLabels(userEventApi)
      expect(labels).not.toContain(label)
      expect(labels).toContain("Manage roles")
      expect(labels.length).toBeGreaterThan(3)
    },
    15_000
  )

  it("hides the image controls when the image is refused", async () => {
    user.allowedActions = { profileImage: false }
    renderPage(ALL)
    await screen.findByText("Console Operator", { selector: "h1" })

    expect(screen.getByTestId("entity-avatar")).toBeInTheDocument()
    expect(screen.queryByTestId("avatar-menu")).not.toBeInTheDocument()
  })

  it("keeps every control when the response says nothing (an older API)", async () => {
    renderPage(ALL)
    const userEventApi = userEvent.setup()
    await screen.findByText("Console Operator", { selector: "h1" })

    expect(await actionLabels(userEventApi)).toEqual([
      "Edit",
      "Manage roles",
      "Manage permissions",
      "Send password reset email",
      "Resend confirmation email",
      "Lock",
      "Deactivate account",
      "Delete",
    ])
    expect(screen.getByTestId("avatar-menu")).toBeInTheDocument()
  })
})

import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import type { ReactElement } from "react"
import { MemoryRouter, Route, Routes } from "react-router-dom"
import { beforeEach, describe, expect, it, vi } from "vitest"

import { en } from "@authsystem/i18n/locales/en"

import { PermissionDetailPage } from "../permissions/permission-detail-page"
import { RoleDetailPage } from "../roles/role-detail-page"

/**
 * "Add users" on a role's page gives that role, and on a permission's page that
 * permission. The two pages share the dialog, so the endpoint and who is left
 * out are what each page has to get right by itself.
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

const id = "11111111-1111-1111-1111-111111111111"
const role = {
  id,
  name: "Support",
  code: "support",
  isActive: true,
  permissions: ["users:read"],
}
const permission = {
  id,
  name: "View users",
  code: "users:read",
  isActive: true,
}
let canGrant: boolean | undefined
let applicationId: string | undefined

function answers(path: string) {
  switch (path) {
    case "/api/v1/Roles/{id}":
      return { ...role, applicationId }
    case "/api/v1/Permissions/{id}":
      return { ...permission, applicationId }
    case "/api/v1/Roles":
      return [{ ...role, canGrant }]
    case "/api/v1/Permissions":
      return [{ ...permission, canGrant }]
    case "/api/v1/Users":
      return {
        users: [
          {
            id: "ada",
            displayName: "Ada Lovelace",
            email: "ada@example.test",
            status: "Active",
          },
        ],
        totalCount: 1,
      }
    case "/api/v1/Permissions/{id}/users":
      return {
        users: [
          {
            userId: "u1",
            displayName: "Super",
            email: "s@example.test",
            status: "Active",
            viaRole: true,
            roleNames: "Admin",
            wildcardCodes: "*",
          },
          {
            userId: "u2",
            displayName: "Scoped",
            email: "c@example.test",
            status: "Active",
            viaDirect: true,
            onlyInApplications: "CRM",
          },
        ],
        totalCount: 2,
        totalPages: 1,
      }
    default:
      return { users: [], applications: [], totalCount: 0, totalPages: 0 }
  }
}

function renderPage(route: string, page: ReactElement) {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  })
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[route.replace(":id", id)]}>
        <Routes>
          <Route path={route} element={page} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  )
  return userEvent.setup()
}

beforeEach(() => {
  canGrant = true
  applicationId = undefined
  get
    .mockReset()
    .mockImplementation((path: string) =>
      Promise.resolve({ data: answers(path) })
    )
  post
    .mockReset()
    .mockResolvedValue({ data: { succeededCount: 1, failures: [] } })
})

describe.each([
  [
    "role",
    "/roles/:id",
    <RoleDetailPage />,
    "/api/v1/Roles/{id}/users",
    "withoutRoleId",
  ],
  [
    "permission",
    "/permissions/:id",
    <PermissionDetailPage />,
    "/api/v1/Permissions/{id}/users",
    "withoutPermissionId",
  ],
] as const)(
  "Add users on a %s's page",
  (_kind, route, page, endpoint, without) => {
    it("gives this one, to people who do not have it, and reads the list again", async () => {
      const user = renderPage(route, page)
      await user.click(
        await screen.findByRole("button", { name: en.users.bulkAdd.action })
      )
      await user.click(
        await screen.findByRole("checkbox", { name: /Ada Lovelace/ })
      )

      expect(
        get.mock.calls.find(([path]) => path === "/api/v1/Users")?.[1].params
          .query
      ).toMatchObject({ [without]: id })

      const reads = () =>
        get.mock.calls.filter(([path]) => path === endpoint).length
      const before = reads()
      await user.click(
        screen.getByRole("button", {
          name: en.users.bulkAdd.submit.replace("{{count}}", "1"),
        })
      )
      await waitFor(() =>
        expect(post).toHaveBeenCalledWith(endpoint, {
          params: { path: { id } },
          body: { userIds: ["ada"], expiresAt: null },
        })
      )
      await waitFor(() => expect(reads()).toBeGreaterThan(before))
    }, 15_000)

    it.each([
      ["the platform", undefined, 1],
      ["an application", "app-1", undefined],
    ])(
      "starts with the team only when it belongs to the platform (%s)",
      async (_of, application, accountType) => {
        applicationId = application
        const user = renderPage(route, page)
        await user.click(
          await screen.findByRole("button", { name: en.users.bulkAdd.action })
        )
        await screen.findByRole("checkbox", { name: /Ada Lovelace/ })

        const first = get.mock.calls.find(([path]) => path === "/api/v1/Users")
        expect(first?.[1].params.query.accountType).toBe(accountType)
      }
    )

    it("is not offered to someone the server would refuse", async () => {
      canGrant = false
      renderPage(route, page)
      await screen.findAllByRole("table")
      await waitFor(() =>
        expect(get.mock.calls.some(([path]) => path === endpoint)).toBe(true)
      )

      expect(
        screen.queryByRole("button", { name: en.users.bulkAdd.action })
      ).toBeNull()
    })
  }
)

describe("a permission's users", () => {
  it("say through what they can use it, and where, when it is not everywhere", async () => {
    renderPage("/permissions/:id", <PermissionDetailPage />)

    // The table draws its rows again as its columns settle, so the text is
    // looked up at each try rather than held on to.
    await waitFor(() => {
      expect(
        screen.getByText(en.permissions.viaWildcard.replace("{{codes}}", "*"))
      ).toBeVisible()
      expect(
        screen.getByText(en.permissions.onlyIn.replace("{{names}}", "CRM"))
      ).toBeVisible()
    })
  })
})

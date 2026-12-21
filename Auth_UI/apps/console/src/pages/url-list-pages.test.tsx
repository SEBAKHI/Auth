import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { act, cleanup, render, screen, waitFor } from "@testing-library/react"
import type { ReactNode } from "react"
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom"
import { afterEach, describe, expect, it, vi } from "vitest"

const mocks = vi.hoisted(() => ({
  tables: new Map<string, Record<string, unknown>>(),
  apiCall: vi.fn(),
  /** What the page handed the logo control, so its save path can be driven. */
  logo: {} as Record<string, unknown>,
}))

function emptyPayload() {
  return Object.assign([], {
    id: "11111111-1111-1111-1111-111111111111",
    name: "Test entity",
    code: "TEST",
    email: "test@example.test",
    isActive: true,
    accessMode: "Restricted",
    users: [],
    applications: [],
    organizations: [],
    roles: [],
    permissions: [],
    logs: [],
    templates: [],
    layouts: [],
    items: [],
    outboxItems: [],
    apiKeys: [],
    webhookKeys: [],
    environments: [],
    members: [],
    invitations: [],
    implications: [],
    totalCount: 0,
    totalPages: 5,
    pageNumber: 1,
    pageSize: 20,
  })
}

vi.mock("@authsystem/api/client", () => {
  const request = (...args: unknown[]) => {
    mocks.apiCall(...args)
    return Promise.resolve({ data: emptyPayload(), error: undefined })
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
    hasPermission: () => true,
    user: { id: "99999999-9999-9999-9999-999999999999" },
  }),
}))

vi.mock("@authsystem/ui/crumbs", () => ({
  usePageBreadcrumb: () => undefined,
}))

vi.mock("@authsystem/ui/data-table/data-table", () => ({
  DataTable: (props: Record<string, unknown>) => {
    mocks.tables.set(String(props.tableId), props)
    return <div data-testid={`table-${String(props.tableId)}`} />
  },
}))

vi.mock("@authsystem/ui/common/search-input", () => ({
  SearchInput: ({
    value,
    onChange,
    placeholder,
  }: {
    value?: string
    onChange?: (value: string) => void
    placeholder?: string
  }) => (
    <input
      aria-label={placeholder ?? "search"}
      value={value ?? ""}
      onChange={(event) => onChange?.(event.target.value)}
    />
  ),
}))

vi.mock("@authsystem/ui/common/page-header", () => ({
  PageHeader: ({
    title,
    actions,
    leading,
  }: {
    title?: ReactNode
    actions?: ReactNode
    leading?: ReactNode
  }) => (
    <header>
      {leading}
      {title}
      {actions}
    </header>
  ),
}))

vi.mock("@authsystem/ui/common/detail-list", () => ({
  DetailList: () => <div data-testid="detail-list" />,
}))

vi.mock("@authsystem/ui/common/confirm-dialog", () => ({
  ConfirmDialog: () => null,
}))

vi.mock("@authsystem/ui/common/logo-avatar", () => ({
  LogoAvatar: (props: Record<string, unknown>) => {
    Object.assign(mocks.logo, props)
    return <div data-testid="logo-avatar" />
  },
}))

vi.mock("@authsystem/ui/common/themed-logo", () => ({
  ThemedLogo: (props: Record<string, unknown>) => {
    Object.assign(mocks.logo, props)
    return <div data-testid="themed-logo" />
  },
}))

vi.mock("@authsystem/ui/tabs", async () => {
  const React = await import("react")
  const ActiveTab = React.createContext("")
  return {
    Tabs: ({
      children,
      value,
      defaultValue,
    }: {
      children?: ReactNode
      value?: string
      defaultValue?: string
    }) => (
      <ActiveTab.Provider value={value ?? defaultValue ?? ""}>
        <div>{children}</div>
      </ActiveTab.Provider>
    ),
    TabsList: ({ children }: { children?: ReactNode }) => <div>{children}</div>,
    TabsTrigger: ({ children }: { children?: ReactNode }) => (
      <button type="button">{children}</button>
    ),
    TabsContent: ({
      children,
      value,
    }: {
      children?: ReactNode
      value: string
    }) =>
      React.useContext(ActiveTab) === value ? <div>{children}</div> : null,
    // The notification section strip borrows these class strings to look like
    // a tab list while staying real navigation. Appearance is not what these
    // cases assert, so the stubs keep the mock free of the Radix primitives.
    tabsListVariants: () => "",
    tabsTriggerVariants: () => "",
  }
})

import { OrganizationDetailPage } from "@authsystem/account/pages/organizations/organization-detail-page"
import { OrganizationsPage } from "@authsystem/account/pages/organizations/organizations-page"
import { ApiKeysPage } from "./api-keys/api-keys-page"
import { ApplicationDetailPage } from "./applications/application-detail-page"
import { ApplicationsPage } from "./applications/applications-page"
import { AuditLogsPage } from "./audit-logs/audit-logs-page"
import { NotificationLayoutsPage } from "./notifications/notification-layouts-page"
import { NotificationOutboxPage } from "./notifications/notification-outbox-page"
import { NotificationTemplatesPage } from "./notifications/notification-templates-page"
import { OrganizationsAdminPage } from "./organizations/organizations-admin-page"
import { PermissionDetailPage } from "./permissions/permission-detail-page"
import { PermissionsPage } from "./permissions/permissions-page"
import { RoleDetailPage } from "./roles/role-detail-page"
import { RolesPage } from "./roles/roles-page"
import { UserDetailPage } from "./users/user-detail-page"
import { UsersPage } from "./users/users-page"
import { WebhookKeysPage } from "./webhook-keys/webhook-keys-page"

function LocationProbe() {
  const location = useLocation()
  return <output aria-label="location">{location.search}</output>
}

function renderRoute(path: string, route: string, element: ReactNode) {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  })
  return render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[path]}>
        <LocationProbe />
        <Routes>
          <Route path={route} element={element} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  )
}

afterEach(() => {
  cleanup()
  mocks.tables.clear()
  mocks.apiCall.mockClear()
})

describe("URL-owned list page integration", () => {
  it("hydrates the users page and forwards typed state to its table and API", async () => {
    renderRoute(
      "/users?q=alice&page=3&pageSize=50&sort=name&direction=asc&includeDeleted=1",
      "/users",
      <UsersPage />
    )

    await waitFor(() => expect(mocks.tables.has("users")).toBe(true))
    const table = mocks.tables.get("users")
    expect(table?.sorting).toEqual([{ id: "name", desc: false }])
    expect(table?.pagination).toEqual(
      expect.objectContaining({ pageIndex: 2, pageSize: 50 })
    )
    expect(screen.getByLabelText("location")).toHaveTextContent(
      "q=alice&page=3&pageSize=50&sort=name&direction=asc&includeDeleted=1"
    )
    await waitFor(() =>
      expect(mocks.apiCall).toHaveBeenCalledWith(
        "/api/v1/Users",
        expect.objectContaining({
          params: expect.objectContaining({
            query: expect.objectContaining({
              pageNumber: 3,
              pageSize: 50,
              includeDeleted: true,
            }),
          }),
        })
      )
    )
  })

  // The server ignores a filter it was not sent and answers with everybody, so
  // one dropped on the way looks like a filter that found nobody left out.
  it("sends every filter in the address to the API, for the table and its export", async () => {
    const id = (last: number) => `aaaaaaaa-0000-0000-0000-00000000000${last}`
    const narrowing = {
      status: [3, 4],
      roleId: id(1),
      permissionId: id(2),
      applicationId: id(3),
      organizationId: id(4),
      twoFactorEnabled: false,
      neverSignedIn: true,
      createdFrom: new Date(2026, 11, 1).toISOString(),
      createdBefore: new Date(2026, 11, 3).toISOString(),
    }
    renderRoute(
      `/users?status=locked,pending&roleId=${id(1)}&permissionId=${id(2)}&applicationId=${id(3)}&organizationId=${id(4)}&twoFactor=off&lastLogin=never&createdFrom=2026-12-01&createdTo=2026-12-02`,
      "/users",
      <UsersPage />
    )
    const all = () =>
      mocks.apiCall.mock.calls
        .filter(([path]) => path === "/api/v1/Users")
        .map(([, options]) => options.params.query)
    // The other tab's count is a single-row request beside the table's.
    const asked = () => all().filter((query) => query.pageSize !== 1)

    await waitFor(() => expect(all()).toHaveLength(2))
    expect(asked()).toHaveLength(1)
    expect(asked()[0]).toMatchObject({
      pageNumber: 1,
      pageSize: 20,
      accountType: 1,
      ...narrowing,
    })
    expect(all().filter((query) => query.pageSize === 1)).toEqual([
      expect.objectContaining({ accountType: 2, ...narrowing }),
    ])

    const { onExportAll } = mocks.tables.get("users") as {
      onExportAll: () => Promise<unknown>
    }
    await act(() => onExportAll())
    expect(asked().at(-1)).toMatchObject({ pageSize: 100, ...narrowing })
  })

  it.each([
    ["lastLogin=recent", "lastLoginFrom"],
    ["lastLogin=stale", "lastLoginBefore"],
    ["includeDeleted=1&status=deleted", "onlyDeleted"],
  ])("sends %s as %s", async (address, parameter) => {
    renderRoute(`/users?${address}`, "/users", <UsersPage />)

    await waitFor(() =>
      expect(mocks.apiCall).toHaveBeenCalledWith(
        "/api/v1/Users",
        expect.objectContaining({
          params: {
            query: expect.objectContaining({ [parameter]: expect.anything() }),
          },
        })
      )
    )
  })

  it("asks again when a filter is chosen: the answer to another question is not this one's", async () => {
    renderRoute("/users", "/users", <UsersPage />)
    const asked = () =>
      mocks.apiCall.mock.calls.filter(
        ([path, options]) =>
          path === "/api/v1/Users" && options.params.query.pageSize !== 1
      )
    await waitFor(() => expect(asked()).toHaveLength(1))

    const bar = mocks.tables.get("users")?.toolbarExtras as {
      props: { onChange: (next: object) => void }
    }
    act(() => bar.props.onChange({ twoFactor: "on" }))

    await waitFor(() => expect(asked()).toHaveLength(2))
    expect(asked()[1][1].params.query).toMatchObject({ twoFactorEnabled: true })
  })

  it.each([
    [
      "role-users",
      "/roles/:id",
      "/api/v1/Roles/{id}/users",
      <RoleDetailPage />,
    ],
    [
      "permission-users",
      "/permissions/:id",
      "/api/v1/Permissions/{id}/users",
      <PermissionDetailPage />,
    ],
  ])(
    "filters %s by status on the server, not on the loaded page",
    async (tableId, route, endpoint, page) => {
      renderRoute(
        `${route.replace(":id", "11111111-1111-1111-1111-111111111111")}?users.status=locked`,
        route,
        page
      )

      await waitFor(() =>
        expect(mocks.apiCall).toHaveBeenCalledWith(
          endpoint,
          expect.objectContaining({
            params: expect.objectContaining({
              query: expect.objectContaining({ status: [3] }),
            }),
          })
        )
      )
      expect(mocks.tables.get(tableId)?.serverFiltering).toBe(true)
    }
  )

  it.each([
    ["applications", "/applications", <ApplicationsPage />],
    ["organizations-all", "/organizations", <OrganizationsAdminPage />],
    ["audit-logs", "/audit-logs", <AuditLogsPage />],
    [
      "notification-templates",
      "/notifications/templates",
      <NotificationTemplatesPage />,
    ],
    [
      "notification-outbox",
      "/notifications/outbox",
      <NotificationOutboxPage />,
    ],
    [
      "notification-layouts",
      "/notifications/layouts",
      <NotificationLayoutsPage />,
    ],
    ["roles", "/roles", <RolesPage />],
    ["permissions", "/permissions", <PermissionsPage />],
    ["api-keys", "/api-keys", <ApiKeysPage />],
    ["webhook-keys", "/webhook-keys", <WebhookKeysPage />],
    ["organizations", "/organizations", <OrganizationsPage />],
  ])("renders %s with controlled URL state", async (tableId, path, page) => {
    renderRoute(`${path}?q=bounded&sort=none`, path, page)
    await waitFor(() => expect(mocks.tables.has(tableId)).toBe(true))
    expect(mocks.tables.get(tableId)?.sorting).toEqual([])
  })
})

describe("namespaced detail-list integration", () => {
  it.each([
    [
      "/applications/:id",
      "/applications/11111111-1111-1111-1111-111111111111?tab=organizations&users.page=2&organizations.status=active",
      <ApplicationDetailPage />,
      ["app-orgs"],
    ],
    [
      "/applications/:id",
      "/applications/11111111-1111-1111-1111-111111111111?users.page=2&users.status=active",
      <ApplicationDetailPage />,
      ["app-users"],
    ],
    [
      "/roles/:id",
      "/roles/11111111-1111-1111-1111-111111111111?tab=permissions&users.page=2&users.status=locked",
      <RoleDetailPage />,
      ["role-perms"],
    ],
    [
      "/roles/:id",
      "/roles/11111111-1111-1111-1111-111111111111?users.page=2&users.status=locked",
      <RoleDetailPage />,
      ["role-users"],
    ],
    [
      "/permissions/:id",
      "/permissions/11111111-1111-1111-1111-111111111111?tab=implications&users.page=2",
      <PermissionDetailPage />,
      ["permission-implications"],
    ],
    [
      "/permissions/:id",
      "/permissions/11111111-1111-1111-1111-111111111111?users.page=2",
      <PermissionDetailPage />,
      ["permission-users"],
    ],
    [
      "/users/:id",
      "/users/11111111-1111-1111-1111-111111111111?tab=audit&audit.page=2&audit.entityType=User",
      <UserDetailPage />,
      ["user-audit"],
    ],
    [
      "/organizations/:id",
      "/organizations/11111111-1111-1111-1111-111111111111?tab=members&members.page=2&members.role=Owner",
      <OrganizationDetailPage />,
      ["org-members"],
    ],
  ])(
    "keeps each embedded table isolated on %s",
    async (route, path, page, ids) => {
      renderRoute(path, route, page)
      await waitFor(() =>
        expect(ids.every((id) => mocks.tables.has(id))).toBe(true)
      )
      expect(screen.getByLabelText("location").textContent).toMatch(/\w+\./)
    }
  )
})

/**
 * The callbacks an embedded table hands back to its page.
 *
 * The cases above prove each table reads its own slice of the URL. These prove
 * the other direction - what the page does when the table reports a change -
 * which is where the filter, export and column-value code actually lives.
 */
describe("what a page does with its table's callbacks", () => {
  const APP_PATH =
    "/applications/11111111-1111-1111-1111-111111111111"

  async function mountApplication(path = APP_PATH) {
    mocks.tables.clear()
    mocks.apiCall.mockClear()
    renderRoute(path, "/applications/:id", <ApplicationDetailPage />)
    await waitFor(() => expect(mocks.tables.size).toBeGreaterThan(0))
  }

  function table(id: string) {
    const props = mocks.tables.get(id)
    if (!props) throw new Error(`no table captured for ${id}`)
    return props
  }

  it("writes a user filter chosen in the table back into the URL", async () => {
    await mountApplication()

    const onChange = table("app-users").onColumnFiltersChange as (
      next: Array<{ id: string; value: unknown }>
    ) => void
    act(() =>
      onChange([
        { id: "accessSource", value: ["direct"] },
        { id: "status", value: ["active"] },
      ])
    )

    // `accessSource` publishes itself as `access`: the URL is a public
    // surface and carries the shorter name.
    await waitFor(() => {
      const search = screen.getByLabelText("location").textContent ?? ""
      expect(search).toContain("users.access=direct")
      expect(search).toContain("users.status=active")
    })
  })

  it("clears those filters when the table reports none", async () => {
    await mountApplication(`${APP_PATH}?users.access=direct&users.status=active`)

    const onChange = table("app-users").onColumnFiltersChange as (
      next: unknown[]
    ) => void
    act(() => onChange([]))

    await waitFor(() => {
      const search = screen.getByLabelText("location").textContent ?? ""
      expect(search).not.toContain("users.access")
      expect(search).not.toContain("users.status")
    })
  })

  it("writes an organization filter back into its own namespace", async () => {
    await mountApplication(`${APP_PATH}?tab=organizations`)

    const onChange = table("app-orgs").onColumnFiltersChange as (
      next: Array<{ id: string; value: unknown }>
    ) => void
    act(() => onChange([{ id: "isActive", value: ["active"] }]))

    await waitFor(() =>
      expect(screen.getByLabelText("location").textContent).toContain(
        "organizations.status=active"
      )
    )
  })

  it("walks every page of users when the table asks for an export", async () => {
    await mountApplication()
    mocks.apiCall.mockClear()

    await act(async () => {
      await (table("app-users").onExportAll as () => Promise<unknown>)()
    })

    // The export is not the on-screen page: it goes back to the API for the
    // whole set rather than exporting the twenty rows already in view.
    const calls = mocks.apiCall.mock.calls.filter(
      ([path]) => path === "/api/v1/Applications/{id}/users"
    )
    expect(calls.length).toBeGreaterThan(0)
  })

  it("names a user by display name, falling back to their full name", async () => {
    await mountApplication()

    const columns = table("app-users").columns as Array<{
      id?: string
      accessorFn?: (row: Record<string, unknown>) => unknown
    }>
    const name = columns.find((column) => column.id === "firstName")
    expect(name?.accessorFn?.({ displayName: "Ada L." })).toBe("Ada L.")
    expect(
      name?.accessorFn?.({ firstName: "Ada", lastName: "Lovelace", email: "a@b.c" })
    ).toContain("Ada")

    // An access route the API left unset reads as "more than one", not as blank.
    const source = columns.find((column) => column.id === "accessSource")
    expect(source?.accessorFn?.({ accessSource: "direct" })).toBe("direct")
    expect(source?.accessorFn?.({})).toBe("multiple")
  })

  it("saves each application logo into its own field", async () => {
    await mountApplication()

    type Persist = (key: string | null) => Promise<void>
    const bodyOf = async (persist: Persist, key: string | null) => {
      mocks.apiCall.mockClear()
      await act(async () => {
        await persist(key)
      })
      const call = mocks.apiCall.mock.calls.find(
        ([path]) => path === "/api/v1/Applications/{id}"
      )
      expect(call, "a PUT to the application").toBeTruthy()
      return (call![1] as { body: Record<string, unknown> }).body
    }

    const light = await bodyOf(mocks.logo.persistLight as Persist, "logos/app.png")
    expect(light.logoUrl).toBe("logos/app.png")
    // Absent, so the API leaves the dark-mode logo as it is.
    expect("logoUrlDark" in light).toBe(false)

    const dark = await bodyOf(mocks.logo.persistDark as Persist, "logos/app-dark.png")
    expect(dark.logoUrlDark).toBe("logos/app-dark.png")
    expect("logoUrl" in dark).toBe(true)

    // Removing the dark-mode logo sends "" (null would mean "unchanged").
    const removed = await bodyOf(mocks.logo.persistDark as Persist, null)
    expect(removed.logoUrlDark).toBe("")
  })

  it.each([
    [
      "roles",
      "/roles",
      <RolesPage />,
      "roles",
      { id: "isSystem", value: ["true"] },
      "system=true",
    ],
    [
      "the delivery log",
      "/notifications/outbox",
      <NotificationOutboxPage />,
      "notification-outbox",
      { id: "status", value: ["Dead"] },
      "status=Dead",
    ],
  ])(
    "writes a %s facet back into the URL",
    async (_name, path, page, tableId, filter, expected) => {
      mocks.tables.clear()
      renderRoute(path, path, page)
      await waitFor(() => expect(mocks.tables.has(tableId)).toBe(true))

      const onChange = mocks.tables.get(tableId)!.onColumnFiltersChange as (
        next: Array<{ id: string; value: unknown }>
      ) => void
      act(() => onChange([filter]))
      await waitFor(() =>
        expect(screen.getByLabelText("location").textContent).toContain(expected)
      )

      // And clearing it takes the parameter back out rather than leaving an
      // empty one behind.
      act(() => onChange([]))
      await waitFor(() =>
        expect(screen.getByLabelText("location").textContent).not.toContain(
          expected
        )
      )
    }
  )

  it("writes an audit filter chosen on a user's timeline back into the URL", async () => {
    mocks.tables.clear()
    renderRoute(
      "/users/11111111-1111-1111-1111-111111111111?tab=audit",
      "/users/:id",
      <UserDetailPage />
    )
    await waitFor(() => expect(mocks.tables.has("user-audit")).toBe(true))

    const onChange = mocks.tables.get("user-audit")!
      .onColumnFiltersChange as (next: Array<{ id: string; value: unknown }>) => void
    act(() => onChange([{ id: "entityType", value: ["User"] }]))

    await waitFor(() => {
      const search = screen.getByLabelText("location").textContent ?? ""
      // Free-form facets travel as JSON so a value containing a comma cannot
      // split into two.
      expect(decodeURIComponent(search)).toContain('audit.entityType=["User"]')
    })
  })
})

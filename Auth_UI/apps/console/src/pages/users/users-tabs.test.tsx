import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { fireEvent, render, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { MemoryRouter, useLocation, useNavigate } from "react-router-dom"
import { beforeEach, describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"
import { en } from "@authsystem/i18n/locales/en"

import {
  toUserQuery,
  USER_FILTER_SCHEMA,
  type UserListFilters,
} from "./user-filters"
import { UsersPage } from "./users-page"

/**
 * The team and the people who use the applications are two tabs of one list. The
 * page opens on the team; each tab says how many it holds under the search in
 * force, so somebody looked for in the wrong tab is not taken for missing.
 */

const { get, put, held } = vi.hoisted(() => ({
  get: vi.fn(),
  put: vi.fn(),
  held: { codes: null as string[] | null },
}))
vi.mock("@authsystem/api/client", () => ({
  api: {
    GET: (...args: unknown[]) => get(...args),
    PUT: (...args: unknown[]) => put(...args),
  },
}))
vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({
    user: { id: "me" },
    hasPermission: (code: string) => held.codes?.includes(code) ?? true,
  }),
}))

type Row = {
  id: string
  displayName: string
  email: string
  accountType?: string
  allowedActions?: object
}
const person = (
  id: string,
  displayName: string,
  accountType?: string
): Row => ({
  id,
  displayName,
  email: `${id}@example.test`,
  accountType,
})
let team: Row[]
let users: Row[]

/** The browser's address bar and its Back button, which no dialog covers. */
function Browser() {
  const navigate = useNavigate()
  return (
    <>
      <output aria-label="address">{useLocation().search}</output>
      <button onClick={() => void navigate(-1)}>browser-back</button>
    </>
  )
}

function open(address = "/users") {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  })
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[address]}>
        <Browser />
        <UsersPage />
      </MemoryRouter>
    </QueryClientProvider>
  )
  return userEvent.setup()
}

const tab = (name: string, count: string) =>
  screen.findByRole("tab", { name: `${name} ${count}` })
const asked = () =>
  get.mock.calls
    .filter(([path]) => path === "/api/v1/Users")
    .map(([, options]) => options.params.query)

beforeEach(() => {
  held.codes = null
  team = [person("ada", "Ada Lovelace", "Team")]
  users = [person("mia", "Mia Wong", "User"), person("noa", "Noa Levi", "User")]
  put.mockReset().mockResolvedValue({})
  get
    .mockReset()
    .mockImplementation(
      (
        path: string,
        options?: { params?: { query?: Record<string, unknown> } }
      ) => {
        if (path !== "/api/v1/Users") return Promise.resolve({ data: [] })
        const query = options?.params?.query ?? {}
        const term = String(query.searchTerm ?? "").toLowerCase()
        const listed = (query.accountType === 1 ? team : users).filter((row) =>
          row.displayName.toLowerCase().includes(term)
        )
        return Promise.resolve({
          data: {
            users: listed.slice(
              (Number(query.pageNumber) - 1) * Number(query.pageSize),
              Number(query.pageNumber) * Number(query.pageSize)
            ),
            totalCount: listed.length,
            totalPages: 1,
          },
        })
      }
    )
})

/** Every filter set at once; the type asks a new one to be added here. */
const EVERY: UserListFilters = {
  accountType: "user",
  includeDeleted: true,
  status: ["locked", "deleted"],
  roleId: "aaaaaaaa-0000-0000-0000-000000000001",
  permissionId: "aaaaaaaa-0000-0000-0000-000000000002",
  applicationId: "aaaaaaaa-0000-0000-0000-000000000003",
  organizationId: "aaaaaaaa-0000-0000-0000-000000000004",
  twoFactor: "off",
  password: "none",
  lastLogin: "never",
  createdFrom: "2026-12-01",
  createdTo: "2026-12-03",
}
/** The three answers no single choice gives together with the others. */
const CHOICES: UserListFilters[] = [
  EVERY,
  { ...EVERY, status: ["deleted"], lastLogin: "recent" },
  { ...EVERY, lastLogin: "stale" },
]

/**
 * The page writes each key of its request out by hand, so one left out sends
 * nothing and says nothing: the server answers with everybody, under a filter
 * that says otherwise. "No password" was merged that way (#247).
 *
 * Deliberate break, verified red: hasPassword not sent.
 */
describe("the filters of the Users page", () => {
  it.each(CHOICES.map((filters, index) => ({ filters, index })))(
    "all reach the server ($index)",
    async ({ filters }) => {
      const address = new URLSearchParams()
      for (const key of Object.keys(
        USER_FILTER_SCHEMA
      ) as (keyof UserListFilters)[]) {
        const written = USER_FILTER_SCHEMA[key].serialize(filters[key] as never)
        expect(written, key).toBeTruthy()
        address.set(key, written!)
      }
      open(`/users?${address}`)

      const wanted = JSON.parse(JSON.stringify(toUserQuery(filters)))
      await waitFor(() => expect(asked()[0]).toMatchObject(wanted))
    }
  )

  it("are all tried above, so a new one cannot be forgotten", () => {
    const tried = new Set(
      CHOICES.flatMap((filters) =>
        Object.entries(toUserQuery(filters))
          .filter(([, value]) => value !== undefined)
          .map(([key]) => key)
      )
    )
    expect([...tried].sort()).toEqual(Object.keys(toUserQuery(EVERY)).sort())
  })
})

describe("the tabs of the Users page", () => {
  it("open on the team, and count both", async () => {
    open()

    expect(await tab(en.users.tabs.team, "1")).toHaveAttribute(
      "aria-selected",
      "true"
    )
    expect(await tab(en.users.tabs.user, "2")).toHaveAttribute(
      "aria-selected",
      "false"
    )
    expect(await screen.findByText("Ada Lovelace")).toBeVisible()
    expect(screen.queryByText("Mia Wong")).toBeNull()
  })

  it("ask the server once for the open one, whose list says how many it holds", async () => {
    open()
    await tab(en.users.tabs.team, "1")
    await tab(en.users.tabs.user, "2")

    expect(asked()).toEqual([
      expect.objectContaining({ accountType: 1, pageSize: 20 }),
      expect.objectContaining({ accountType: 2, pageSize: 1 }),
    ])
  })

  it("are part of the address, and neither count changes with the open tab", async () => {
    const user = open()
    await user.click(await tab(en.users.tabs.user, "2"))

    expect(await screen.findByText("Mia Wong")).toBeVisible()
    expect(screen.queryByText("Ada Lovelace")).toBeNull()
    expect(screen.getByLabelText("address")).toHaveTextContent(
      "accountType=user"
    )
    expect(await tab(en.users.tabs.team, "1")).toBeVisible()
    expect(await tab(en.users.tabs.user, "2")).toBeVisible()
  })

  it("keep the search and the filters when the other one opens", async () => {
    const user = open("/users?q=mia&status=active")
    await user.click(await tab(en.users.tabs.user, "1"))

    expect(await screen.findByText("Mia Wong")).toBeVisible()
    const lists = asked().filter((query) => query.pageSize !== 1)
    expect(lists.at(-1)).toMatchObject({
      accountType: 2,
      searchTerm: "mia",
      status: [1],
    })
  })

  it("count the other one again when a filter changes", async () => {
    const user = open()
    await tab(en.users.tabs.user, "2")
    users = [...users, person("gone", "Gone Person", "User")]
    await user.click(screen.getByRole("switch", { name: en.users.showDeleted }))

    expect(await tab(en.users.tabs.user, "3")).toBeVisible()
  })

  it("lead from an empty tab to the results the other one holds", async () => {
    const user = open("/users?q=noa")

    await user.click(
      await screen.findByRole("button", {
        name: en.users.foundInOther
          .replace("{{tab}}", en.users.tabs.user)
          .replace("{{count}}", "1"),
      })
    )

    expect(await screen.findByText("Noa Levi")).toBeVisible()
  })

  it("keep their numbers while a new search is counted", async () => {
    const user = open()
    await tab(en.users.tabs.team, "1")
    await tab(en.users.tabs.user, "2")
    const before = asked().length
    get.mockImplementation(() => new Promise(() => {}))
    await user.type(
      screen.getByPlaceholderText(en.users.searchPlaceholder),
      "noa"
    )

    await waitFor(() => expect(asked().length).toBeGreaterThan(before))
    expect(await tab(en.users.tabs.team, "1")).toBeVisible()
    expect(await tab(en.users.tabs.user, "2")).toBeVisible()
  })

  it("do not call a tab empty for a page past its last", async () => {
    open("/users?page=9")

    await tab(en.users.tabs.team, "1")
    await tab(en.users.tabs.user, "2")
    expect(await screen.findByText(en.common.noResults)).toBeVisible()
    expect(screen.queryByRole("button", { name: /Results in/ })).toBeNull()
  })

  it("offer no way on when neither holds a result", async () => {
    open("/users?q=nobody")

    await tab(en.users.tabs.user, "0")
    expect(await screen.findByText(en.common.noResults)).toBeVisible()
    expect(screen.queryByRole("button", { name: /Results in/ })).toBeNull()
  })
})

it("an open form keeps what was typed when the browser's Back changes the tab behind it", async () => {
  const user = open()
  await user.click(await tab(en.users.tabs.user, "2"))
  await screen.findByText("Mia Wong")
  await user.click(screen.getByRole("button", { name: en.users.newUser }))
  const name = await screen.findByLabelText(en.users.firstName)
  await user.type(name, "Rana")

  fireEvent.click(screen.getByText("browser-back"))

  await waitFor(() =>
    expect(screen.getByLabelText("address")).not.toHaveTextContent(
      "accountType"
    )
  )
  expect(name).toHaveValue("Rana")
  expect(
    screen.getByRole("radio", { name: en.users.accountTypes.user })
  ).toBeChecked()
})

describe("moving an account from its row", () => {
  const openMenu = async (user: ReturnType<typeof userEvent.setup>) => {
    await screen.findByText("Ada Lovelace")
    await user.click(screen.getByRole("button", { name: en.common.actions }))
  }

  it("sends the other type, and asks for the lists and the counts again", async () => {
    const user = open()
    await openMenu(user)
    const before = asked().length
    team = []
    users = [...users, person("ada", "Ada Lovelace", "User")]
    await user.click(
      await screen.findByRole("menuitem", { name: en.users.moveTo.user })
    )

    expect(put).toHaveBeenCalledExactlyOnceWith(
      "/api/v1/Users/{id}/account-type",
      {
        params: { path: { id: "ada" } },
        body: { accountType: 2 },
      }
    )
    await waitFor(() => expect(asked().length).toBeGreaterThan(before))
    expect(await tab(en.users.tabs.team, "0")).toBeVisible()
    expect(await tab(en.users.tabs.user, "3")).toBeVisible()
  })

  it.each([
    [
      "the administrator may not edit accounts",
      () => (held.codes = ["users:read"]),
    ],
    [
      "the account holds authority over the platform",
      () => (team[0].allowedActions = { update: true, leaveTeam: false }),
    ],
    [
      "the API is from before account types",
      () => (team[0].accountType = undefined),
    ],
  ])("is not offered when %s", async (_, arrange) => {
    arrange()
    const user = open()
    await openMenu(user)

    expect(await screen.findByRole("menu")).toBeVisible()
    expect(
      screen.queryByRole("menuitem", { name: en.users.moveTo.user })
    ).toBeNull()
  })

  // Joining the team is an edit like any other; only leaving it has an answer of its own.
  it.each([
    [{ update: true, leaveTeam: false }, true],
    [{ update: false, leaveTeam: true }, false],
  ])("to the team follows the edit: %j", async (allowedActions, offered) => {
    users = [{ ...person("mia", "Mia Wong", "User"), allowedActions }]
    const user = open("/users?accountType=user")
    await screen.findByText("Mia Wong")
    await user.click(screen.getByRole("button", { name: en.common.actions }))

    expect(await screen.findByRole("menu")).toBeVisible()
    expect(
      screen.queryAllByRole("menuitem", { name: en.users.moveTo.team })
    ).toHaveLength(offered ? 1 : 0)
  })
})

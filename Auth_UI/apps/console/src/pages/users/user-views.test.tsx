import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import {
  Link,
  MemoryRouter,
  Route,
  Routes,
  useLocation,
  useNavigate,
} from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"
import { en } from "@authsystem/i18n/locales/en"
import {
  __resetDataTableStorage,
  setDataTableScope,
} from "@authsystem/ui/data-table/storage"
import { PERMISSIONS } from "@/lib/constants"

import { viewColumnsOf, type UserListView } from "./use-user-list-views"
import { UsersPage } from "./users-page"

/**
 * The saved views of the Users page, against an API that keeps them as the real one does. What
 * matters most: the filters a view puts in force are in the address and in the request, never
 * only in its name, since a view nobody noticed hides people.
 */

const { api, held } = vi.hoisted(() => ({
  api: { GET: vi.fn(), PUT: vi.fn(), POST: vi.fn(), DELETE: vi.fn() },
  held: { refused: [] as string[] },
}))
vi.mock("@authsystem/api/client", () => ({ api }))
vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({
    user: { id: "me" },
    hasPermission: (code: string) => !held.refused.includes(code),
  }),
}))

const text = en.users.views
const VIEWS = "/api/v1/Users/views"
const PREFERENCES = "/api/v1/Users/me/ui-preferences"
const APPLICATION = "aaaaaaaa-0000-0000-0000-000000000003"

const view = (id: string, over: Partial<UserListView> = {}): UserListView => ({
  id,
  name: `View ${id}`,
  query: "",
  layout: "{}",
  isShared: false,
  isMine: true,
  ownerName: null,
  ...over,
})
const LOCKED = view("locked", {
  name: "Locked users",
  query: "sort=email&direction=asc&accountType=user&status=locked",
  layout: JSON.stringify({ cols: { email: false }, order: [] }),
})
const COLLEAGUES = view("colleagues", {
  name: "Never signed in",
  query: "lastLogin=never",
  isShared: true,
  isMine: false,
  ownerName: "Layla Haddad",
})

let stored: UserListView[]
let preferences: Record<string, string>

beforeEach(() => {
  held.refused = []
  stored = [LOCKED, COLLEAGUES]
  preferences = {}
  localStorage.clear()
  __resetDataTableStorage()
  api.GET.mockReset().mockImplementation((path: string) => {
    if (path === VIEWS) return Promise.resolve({ data: stored })
    if (path === PREFERENCES) return Promise.resolve({ data: preferences })
    if (path !== "/api/v1/Users") return Promise.resolve({ data: [] })
    const users = [{ id: "ada", displayName: "Ada", email: "ada@example.test" }]
    return Promise.resolve({ data: { users, totalCount: 1, totalPages: 1 } })
  })
  // Asks for the stored layouts at once.
  setDataTableScope("me")
  api.PUT.mockReset().mockImplementation((path: string, { params, body }) => {
    if (path !== `${VIEWS}/{viewId}`) return Promise.resolve({})
    const old = stored.find(({ id }) => id === params.path.viewId)!
    const data = { ...old, ...body }
    stored = stored.map((item) => (item.id === old.id ? data : item))
    return Promise.resolve({ data })
  })
  api.POST.mockReset().mockImplementation((_path: string, { body }) => {
    const data = view("new", body)
    stored = [...stored, data]
    return Promise.resolve({ data })
  })
  api.DELETE.mockReset().mockImplementation((path: string, { params }) => {
    if (path === `${VIEWS}/{viewId}`) {
      stored = stored.filter(({ id }) => id !== params.path.viewId)
    }
    return Promise.resolve({})
  })
})
afterEach(() => __resetDataTableStorage())

function open(address = "/users") {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  })
  function OneUser() {
    const navigate = useNavigate()
    return <button onClick={() => navigate(-1)}>back</button>
  }
  function Address() {
    return (
      <>
        <output aria-label="address">{useLocation().search}</output>
        <Link to="/users">sidebar</Link>
      </>
    )
  }
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[address]}>
        <Address />
        <Routes>
          <Route path="/users" element={<UsersPage />} />
          <Route path="/users/:id" element={<OneUser />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  )
  return userEvent.setup()
}

const address = () =>
  Object.fromEntries(
    new URLSearchParams(screen.getByLabelText("address").textContent ?? "")
  )
/** What the open tab's list was asked for, the last time. */
const lastList = () =>
  api.GET.mock.calls
    .filter(
      ([path, options]) =>
        path === "/api/v1/Users" && options.params.query.pageSize !== 1
    )
    .at(-1)?.[1].params.query
const button = (name: string | RegExp) => screen.findByRole("button", { name })
const openMenu = async (
  user: ReturnType<typeof userEvent.setup>,
  name: string | RegExp = text.title
) => {
  await user.click(await button(name))
  return screen.findByRole("menu")
}
const pick = async (
  user: ReturnType<typeof userEvent.setup>,
  item: string | RegExp,
  from?: string | RegExp,
  role = "menuitem"
) => {
  const menu = await openMenu(user, from)
  await user.click(await within(menu).findByRole(role, { name: item }))
}
const openView = (
  user: ReturnType<typeof userEvent.setup>,
  name: string | RegExp,
  from?: string | RegExp
) => pick(user, name, from, "menuitemradio")
const row = () => screen.findByText("Ada")
const tickEmail = async (user: ReturnType<typeof userEvent.setup>) => {
  await user.click(await button(en.common.toggleColumns))
  await user.click(
    await screen.findByRole("menuitemcheckbox", {
      name: new RegExp(`^${en.common.email}`),
    })
  )
  await user.keyboard("{Escape}")
}
const lookAtAdaAndBack = async (user: ReturnType<typeof userEvent.setup>) => {
  await user.click(screen.getByRole("link", { name: "Ada" }))
  await user.click(await button("back"))
}
/** The heading of the email column, whose name goes on with its resize handle's. */
const emailHeading = () =>
  screen.queryByRole("columnheader", {
    name: new RegExp(`^${en.common.email}`),
  })

describe("opening a view", () => {
  it("puts its filters and its order in the address and in the request, and its columns in the table", async () => {
    const user = open("/users?q=ada&status=active&page=3&pageSize=50")
    await row()
    expect(emailHeading()).toBeVisible()

    await openView(user, /Locked users/)

    await waitFor(() =>
      expect(address()).toEqual({
        view: "locked",
        accountType: "user",
        status: "locked",
        sort: "email",
        direction: "asc",
        // How many rows fit the reader's screen is theirs, not the view's.
        pageSize: "50",
      })
    )
    await waitFor(() =>
      expect(lastList()).toMatchObject({
        accountType: 2,
        status: [3],
        sortBy: "email",
        pageNumber: 1,
        searchTerm: undefined,
      })
    )
    await row()
    expect(emailHeading()).toBeNull()
    expect(await button(/Locked users/)).toBeVisible()
  })

  it("keeps the reader's own columns for when it is left", async () => {
    const user = open("/users?view=locked&accountType=user&status=locked")
    await row()
    expect(emailHeading()).toBeNull()

    await openView(user, text.none, /Locked users/)

    await waitFor(() => expect(emailHeading()).toBeVisible())
    expect(address()).toEqual({ view: "all" })
    expect(localStorage.getItem("dt:me:users")).toBeNull()
  })

  it("survives a reload, and a link to a view the reader cannot see still filters", async () => {
    open("/users?view=somebody-elses&lastLogin=never")

    await row()
    expect(lastList()).toMatchObject({ neverSignedIn: true })
    expect(await button(text.title)).toBeVisible()
  })
})

describe("a view with changes", () => {
  const CHANGED = new RegExp(`Locked users.*${text.changed}`)

  it("says so, and saves them under the same name", async () => {
    const user = open(
      "/users?view=locked&accountType=user&status=locked&sort=email&direction=asc"
    )
    await row()
    expect(await button(/Locked users/)).not.toHaveTextContent(text.changed)

    await user.click(screen.getByRole("tab", { name: /^Team/ }))
    await pick(user, text.saveChanges, CHANGED)

    await waitFor(() => expect(api.PUT).toHaveBeenCalledOnce())
    expect(api.PUT.mock.calls[0]).toEqual([
      `${VIEWS}/{viewId}`,
      {
        params: { path: { viewId: "locked" } },
        body: {
          name: "Locked users",
          isShared: false,
          query: "sort=email&direction=asc&status=locked",
          layout: JSON.stringify({ cols: { email: false }, order: [] }),
        },
      },
    ])
    await waitFor(async () =>
      expect(await button(/Locked users/)).not.toHaveTextContent(text.changed)
    )
  })

  it("counts a column as one, and drops every change at once", async () => {
    const user = open(
      "/users?view=locked&accountType=user&status=locked&sort=email&direction=asc"
    )
    await row()

    await tickEmail(user)
    expect(emailHeading()).toBeVisible()

    // A look at one user keeps it, as it keeps the filters.
    await lookAtAdaAndBack(user)
    await waitFor(() => expect(emailHeading()).toBeVisible())

    await pick(user, text.discard, CHANGED)

    await waitFor(() => expect(emailHeading()).toBeNull())
    expect(await button(/Locked users/)).not.toHaveTextContent(text.changed)
    expect(api.PUT).not.toHaveBeenCalled()
  })

  it("does not share again what another tab stopped sharing", async () => {
    stored = [{ ...LOCKED, isShared: true }]
    const user = open("/users?view=locked&accountType=user")
    await row()
    stored = [LOCKED]

    await pick(user, text.saveChanges, CHANGED)

    await waitFor(() => expect(api.PUT).toHaveBeenCalledOnce())
    expect(api.PUT.mock.calls[0][1].body.isShared).toBe(false)
  })

  it("is not one for the order its statuses were ticked in", async () => {
    stored = [view("two", { query: "status=active%2Clocked" })]
    open("/users?view=two&status=locked%2Cactive")

    expect(await button(/View two/)).not.toHaveTextContent(text.changed)
  })

  it("renamed, keeps the filters it was saved with", async () => {
    const user = open("/users?view=locked&accountType=user")
    await pick(user, text.edit, CHANGED)
    const name = await screen.findByLabelText(en.common.name)
    await user.clear(name)
    await user.type(name, "Locked out")
    await user.click(await button(en.common.save))

    await waitFor(() => expect(api.PUT).toHaveBeenCalledOnce())
    expect(api.PUT.mock.calls[0][1].body).toEqual({
      name: "Locked out",
      isShared: false,
      query: LOCKED.query,
      layout: LOCKED.layout,
    })
    expect(
      await button(new RegExp(`Locked out.*${text.changed}`))
    ).toBeVisible()
  })
})

describe("saving the list as a view", () => {
  const save = async (user: ReturnType<typeof userEvent.setup>) => {
    await pick(user, text.saveAs)
    await user.type(await screen.findByLabelText(en.common.name), "  Mine  ")
    await user.click(screen.getByRole("switch", { name: text.share }))
    await user.click(await button(en.common.save))
  }

  it("keeps the filters, the order and the reader's columns, never the search text", async () => {
    localStorage.setItem(
      "dt:me:users",
      JSON.stringify({
        cols: { email: false },
        size: { name: 300 },
        order: ["name"],
      })
    )
    const user = open("/users?q=somebody&lastLogin=never&page=2")
    await row()
    await save(user)

    await waitFor(() => expect(api.POST).toHaveBeenCalledOnce())
    expect(api.POST.mock.calls[0]).toEqual([
      VIEWS,
      {
        body: {
          name: "Mine",
          isShared: true,
          query: "lastLogin=never",
          layout: JSON.stringify({ cols: { email: false }, order: ["name"] }),
        },
      },
    ])
    // The list stays as it was, and is under the view now.
    await waitFor(() =>
      expect(address()).toEqual({
        q: "somebody",
        lastLogin: "never",
        page: "2",
        view: "new",
      })
    )
    expect(await button(/Mine/)).not.toHaveTextContent(text.changed)
  })

  it("says under the name that it is taken, and keeps what was typed", async () => {
    api.POST.mockResolvedValue({
      error: {
        status: 409,
        code: "UserListView.NameTaken",
        detail: "You already have a view with this name.",
      },
    })
    const user = open()
    await save(user)

    const name = await screen.findByLabelText(en.common.name)
    await waitFor(() => expect(name).toHaveAttribute("aria-invalid", "true"))
    expect(name).toHaveFocus()
    expect(screen.getByRole("dialog")).toHaveTextContent(
      "You already have a view with this name."
    )
    expect(address()).toEqual({})
  })
})

describe("a colleague's shared view", () => {
  const address = "/users?view=colleagues&lastLogin=never&accountType=user"

  it("is named with who saved it, and cannot be changed", async () => {
    const user = open(address)
    const menu = await openMenu(user, /Views:\s*Never signed in/)

    const shared = within(menu).getByRole("group", { name: text.shared })
    expect(shared).toHaveTextContent("Never signed in")
    expect(shared).toHaveTextContent("By Layla Haddad")
    expect(
      within(menu).queryByRole("menuitem", { name: text.saveChanges })
    ).toBeNull()
    expect(within(menu).queryByRole("menuitem", { name: text.edit })).toBeNull()
  })

  it("is deleted by whoever manages users, who is told that everybody loses it", async () => {
    const user = open(address)
    await pick(user, text.delete, /Views:\s*Never signed in/)

    const dialog = await screen.findByRole("alertdialog")
    expect(dialog).toHaveTextContent(
      text.deleteSharedBody.replace("{{name}}", "Never signed in")
    )
    await user.click(
      within(dialog).getByRole("button", { name: en.common.delete })
    )

    await waitFor(() => expect(api.DELETE).toHaveBeenCalledOnce())
    // The list keeps what it was showing; only the name over it is gone.
    expect(await button(text.title)).toBeVisible()
  })

  it("is not deleted by anybody else", async () => {
    held.refused = [PERMISSIONS.users.manage]
    const user = open(address)
    const menu = await openMenu(user, /Views:\s*Never signed in/)

    expect(
      within(menu).queryByRole("menuitem", { name: text.delete })
    ).toBeNull()
  })
})

describe("a view that needs a filter the reader may not use", () => {
  it.each([
    [
      [PERMISSIONS.applications.read, PERMISSIONS.users.manage],
      `applicationId=${APPLICATION}`,
    ],
    [[PERMISSIONS.users.manage], "includeDeleted=1"],
  ])(
    "without %s is shown and explained, never opened wider (%s)",
    async (refused, query) => {
      held.refused = refused
      stored = [view("narrow", { query, isMine: false, isShared: true })]
      preferences = { "opening-view:users": '"narrow"' }
      const user = open()

      await row()
      expect(address()).toEqual({})
      const item = within(await openMenu(user)).getByRole("menuitem", {
        name: "View narrow",
      })
      expect(item).toHaveAttribute("aria-disabled", "true")
      expect(item).toHaveAccessibleDescription(text.unavailable)
    }
  )

  it("does not lend its name to the list its link shows", async () => {
    held.refused = [PERMISSIONS.users.manage]
    stored = [view("narrow", { query: "includeDeleted=1", isShared: true })]
    open("/users?view=narrow&includeDeleted=1")

    await row()
    expect(await button(text.title)).toBeVisible()
    expect(screen.queryByRole("button", { name: /View narrow/ })).toBeNull()
  })

  it.each([
    ["a colleague's", false, [text.delete]],
    ["one's own", true, [text.edit, text.delete]],
  ])("is still deleted: %s", async (_, isMine, actions) => {
    held.refused = [PERMISSIONS.applications.read]
    const query = `applicationId=${APPLICATION}`
    stored = [view("narrow", { query, isMine, isShared: true })]
    const user = open()
    // By keyboard: without a layout to measure, a submenu closes under the test's pointer.
    const menu = await openMenu(user)
    within(menu)
      .getByRole("menuitem", { name: /View narrow/ })
      .focus()
    await user.keyboard("{ArrowRight}")
    const remove = await screen.findByRole("menuitem", { name: text.delete })
    expect(
      within(remove.closest<HTMLElement>("[role=menu]")!)
        .getAllByRole("menuitem")
        .map((item) => item.textContent)
    ).toEqual(actions)

    remove.focus()
    await user.keyboard("{Enter}")
    await user.click(
      within(await screen.findByRole("alertdialog")).getByRole("button", {
        name: en.common.delete,
      })
    )

    await waitFor(() => expect(stored).toEqual([]))
  })
})

describe("the view the page opens on", () => {
  beforeEach(() => {
    preferences = { "opening-view:users": '"locked"' }
  })

  it("is in force before a row shows, with its name over the list", async () => {
    let answer: (value: unknown) => void = () => {}
    const get = api.GET.getMockImplementation()!
    api.GET.mockImplementation((path: string) =>
      path === PREFERENCES
        ? new Promise((resolve) => (answer = resolve))
        : get(path)
    )
    open()
    await waitFor(() => expect(lastList()).toBeDefined())
    await waitFor(() =>
      expect(screen.getByRole("tab", { name: /^Team/ })).toHaveTextContent("1")
    )
    expect(screen.queryByText("Ada")).toBeNull()

    answer({ data: preferences })

    await row()
    expect(address()).toMatchObject({ view: "locked", status: "locked" })
    expect(lastList()).toMatchObject({ status: [3], accountType: 2 })
    expect(await button(/Locked users/)).toBeVisible()
  })

  it("comes back with the sidebar's link, without the changes made meanwhile", async () => {
    const user = open()
    await row()
    await tickEmail(user)
    expect(await button(/Locked users/)).toHaveTextContent(text.changed)

    await user.click(screen.getByText("sidebar"))

    await waitFor(() =>
      expect(address()).toMatchObject({ view: "locked", status: "locked" })
    )
    await waitFor(async () =>
      expect(await button(/Locked users/)).not.toHaveTextContent(text.changed)
    )
    expect(emailHeading()).toBeNull()
  })

  it("is asked for again after a failure", async () => {
    const get = api.GET.getMockImplementation()!
    api.GET.mockImplementation((path: string) =>
      path === PREFERENCES
        ? Promise.resolve({ error: { status: 500 } })
        : get(path)
    )
    const user = open()
    await row()
    expect(address()).toEqual({})

    api.GET.mockImplementation(get)
    await lookAtAdaAndBack(user)

    await waitFor(() => expect(address()).toMatchObject({ view: "locked" }))
  })

  it("leaves a link that asks for something alone, and stays away when its filter is cleared", async () => {
    const user = open("/users?status=active")
    await row()
    await waitFor(() =>
      expect(address()).toEqual({ status: "active", view: "all" })
    )

    await user.click(await button(en.users.filters.clearAll))

    await waitFor(() =>
      expect(lastList()).toMatchObject({ status: undefined, accountType: 1 })
    )
    expect(address()).toEqual({ view: "all" })
  })

  it("is ignored once it is deleted, or no longer shared", async () => {
    stored = [COLLEAGUES]
    open()

    await row()
    expect(address()).toEqual({})
    expect(await button(text.title)).toBeVisible()
  })

  it("is chosen and dropped with one tick", async () => {
    preferences = {}
    const user = open(
      "/users?view=locked&accountType=user&status=locked&sort=email&direction=asc"
    )
    await pick(user, text.openOn, /Locked users/, "menuitemcheckbox")
    await waitFor(() => expect(api.PUT).toHaveBeenCalledOnce())
    expect(api.PUT.mock.calls[0]).toEqual([
      `${PREFERENCES}/{key}`,
      {
        params: { path: { key: "opening-view:users" } },
        body: { value: '"locked"' },
      },
    ])

    const menu = await openMenu(user, /Locked users/)
    const tick = within(menu).getByRole("menuitemcheckbox", {
      name: text.openOn,
    })
    expect(tick).toBeChecked()
    await user.click(tick)

    await waitFor(() => expect(api.DELETE).toHaveBeenCalledOnce())
    expect(api.DELETE.mock.calls[0][1]).toEqual({
      params: { path: { key: "opening-view:users" } },
    })
  })

  it("goes with it when it is deleted", async () => {
    const user = open()
    await row()
    await pick(user, text.delete, /Locked users/)
    await user.click(
      within(await screen.findByRole("alertdialog")).getByRole("button", {
        name: en.common.delete,
      })
    )

    await waitFor(() => expect(api.DELETE).toHaveBeenCalledTimes(2))
    expect(api.DELETE.mock.calls.map(([path]) => path)).toEqual([
      `${VIEWS}/{viewId}`,
      `${PREFERENCES}/{key}`,
    ])
    await waitFor(() =>
      expect(address()).toMatchObject({ view: "all", status: "locked" })
    )
  })
})

it("a list without views works when they cannot be loaded, and they can be asked for again", async () => {
  const get = api.GET.getMockImplementation()!
  api.GET.mockImplementation((path: string) =>
    path === VIEWS ? Promise.resolve({ error: { status: 500 } }) : get(path)
  )
  const user = open("/users?view=locked&status=locked")
  await row()
  const menu = await openMenu(user)
  expect(menu).toHaveTextContent(text.loadFailed)

  api.GET.mockImplementation(get)
  await user.click(
    within(menu).getByRole("menuitem", { name: en.common.retry })
  )

  expect(
    await within(menu).findByRole("menuitemradio", { name: /Locked users/ })
  ).toBeVisible()
})

describe("the columns of a view somebody else wrote", () => {
  it.each([
    ["not json", { cols: {}, order: [] }],
    ["null", { cols: {}, order: [] }],
    ['{"cols":[1],"order":{"a":1}}', { cols: {}, order: [] }],
    [
      '{"cols":{"email":false,"name":"x"},"order":["email",3]}',
      { cols: { email: false }, order: ["email"] },
    ],
  ])("are read as far as they make sense (%s)", (layout, columns) => {
    expect(viewColumnsOf(layout)).toEqual(columns)
  })
})

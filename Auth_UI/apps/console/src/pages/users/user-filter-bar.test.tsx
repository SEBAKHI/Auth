import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { beforeEach, describe, expect, it, vi } from "vitest"

import { en } from "@authsystem/i18n/locales/en"

import { UserFilterBar } from "./user-filter-bar"
import { NO_USER_FILTERS, type UserListFilters } from "./user-filters"

vi.mock("@authsystem/api/client", () => ({
  api: { GET: () => Promise.resolve({ data: [] }) },
}))
const held = vi.hoisted(() => ({ codes: null as string[] | null }))
vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({
    hasPermission: (code: string) => held.codes?.includes(code) ?? true,
  }),
}))

const none: UserListFilters = {
  accountType: "",
  includeDeleted: false,
  ...NO_USER_FILTERS,
}
const onChange = vi.fn()

function renderBar(filters: Partial<UserListFilters> = {}) {
  render(
    <QueryClientProvider client={new QueryClient()}>
      <UserFilterBar filters={{ ...none, ...filters }} onChange={onChange} />
    </QueryClientProvider>
  )
  return userEvent.setup()
}
const button = (name: string | RegExp) => screen.queryByRole("button", { name })

beforeEach(() => {
  held.codes = null
  onChange.mockReset()
})

describe("UserFilterBar", () => {
  it("keeps the rarer filters behind one button", async () => {
    const user = renderBar()
    expect(button(en.users.filters.lastLogin)).toBeNull()

    await user.click(button(en.users.filters.more)!)

    expect(button(en.users.filters.lastLogin)).toBeVisible()
    expect(button(en.users.filters.organization)).toBeVisible()
  })

  it("shows a rarer filter that is narrowing the list, and offers no way to hide it", () => {
    renderBar({ lastLogin: "never" })

    expect(button(/Last login.*Never signed in/)).toBeVisible()
    expect(button(en.users.filters.more)).toBeNull()
    expect(button(en.users.filters.fewer)).toBeNull()
  })

  it("clears every filter at once, and leaves the deleted-accounts switch alone", async () => {
    const user = renderBar({
      includeDeleted: true,
      status: ["locked"],
      roleId: "r",
    })
    await user.click(button(en.users.filters.clearAll)!)

    expect(onChange).toHaveBeenCalledWith(NO_USER_FILTERS)
    expect(NO_USER_FILTERS).not.toHaveProperty("includeDeleted")
    expect(NO_USER_FILTERS).not.toHaveProperty("accountType")
    expect(
      Object.values(NO_USER_FILTERS).every((value) => value.length === 0)
    ).toBe(true)
  })

  it("offers only the lists this viewer may read, but keeps one that is narrowing in sight", () => {
    held.codes = ["users:read"]
    renderBar({ roleId: "aaaaaaaa-0000-0000-0000-000000000001" })

    expect(button(en.users.filters.permission)).toBeNull()
    expect(button(en.users.filters.application)).toBeNull()
    expect(button(/^Role/)).toBeVisible()
  })

  it("names what a date range is of, with one end or both", () => {
    renderBar({ createdTo: "2026-12-03" })

    expect(button(/^Created: – /)).toBeVisible()
  })
})

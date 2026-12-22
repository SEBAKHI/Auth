import { describe, expect, it } from "vitest"

import {
  effectiveUserFilters,
  NO_USER_FILTERS,
  hasSecondaryUserFilters,
  hasUserFilters,
  toUserQuery,
  USER_FILTER_SCHEMA,
  type UserListFilters,
} from "./user-filters"

const none: UserListFilters = {
  accountType: "",
  includeDeleted: false,
  ...NO_USER_FILTERS,
}
const today = new Date(2026, 11, 21, 15, 30)
const set = (query: object) =>
  Object.fromEntries(
    Object.entries(query).filter(([, value]) => value !== undefined)
  )
/** What the filters ask for beside the tab, which every request names. */
const asked = (filters: Partial<UserListFilters>, canSeeDeleted = true) => {
  const { accountType, ...rest } = set(
    toUserQuery(
      effectiveUserFilters({ ...none, ...filters }, canSeeDeleted),
      today
    )
  )
  expect(accountType).toBe(filters.accountType === "user" ? 2 : 1)
  return rest
}

describe("toUserQuery", () => {
  it("asks for nothing when nothing is chosen", () => {
    // Not false and not "": the server binds those, and "twoFactorEnabled=false"
    // would list only the accounts without a second factor.
    expect(asked({})).toEqual({})
  })

  it("opens on the team, and always says which of the two it lists", () => {
    // Left out, the API would answer with both and the tab would lie.
    expect(toUserQuery(none, today).accountType).toBe(1)
    expect(
      toUserQuery({ ...none, accountType: "user" }, today).accountType
    ).toBe(2)
  })

  it("sends each filter under the name the API reads", () => {
    const id = "aaaaaaaa-0000-0000-0000-000000000001"
    expect(asked({ status: ["locked", "pending"] })).toEqual({ status: [3, 4] })
    expect(asked({ roleId: id })).toEqual({ roleId: id })
    expect(asked({ permissionId: id })).toEqual({ permissionId: id })
    expect(asked({ applicationId: id })).toEqual({ applicationId: id })
    expect(asked({ organizationId: id })).toEqual({ organizationId: id })
    expect(asked({ twoFactor: "off" })).toEqual({ twoFactorEnabled: false })
    expect(asked({ lastLogin: "never" })).toEqual({ neverSignedIn: true })
    expect(asked({ password: "none" })).toEqual({ hasPassword: false })
    expect(asked({ password: "set" })).toEqual({ hasPassword: true })
  })

  it("counts days from midnight, so the same day asks the same question", () => {
    expect(asked({ lastLogin: "recent" })).toEqual({
      lastLoginFrom: new Date(2026, 10, 21).toISOString(),
    })
    expect(asked({ lastLogin: "stale" })).toEqual({
      lastLoginBefore: new Date(2026, 8, 22).toISOString(),
    })
  })

  it("includes the whole of the last day of a range", () => {
    expect(
      asked({ createdFrom: "2026-12-03", createdTo: "2026-12-03" })
    ).toEqual({
      createdFrom: new Date(2026, 11, 3).toISOString(),
      createdBefore: new Date(2026, 11, 4).toISOString(),
    })
  })

  describe("deleted accounts", () => {
    it("are listed beside the live ones until a status is chosen", () => {
      expect(asked({ includeDeleted: true })).toEqual({ includeDeleted: true })
      expect(asked({ includeDeleted: true, status: ["locked"] })).toEqual({
        status: [3],
      })
    })

    it("can be the only ones listed, or join the chosen statuses", () => {
      expect(asked({ includeDeleted: true, status: ["deleted"] })).toEqual({
        onlyDeleted: true,
      })
      expect(
        asked({ includeDeleted: true, status: ["deleted", "locked"] })
      ).toEqual({
        includeDeleted: true,
        status: [3],
      })
    })

    it("are never asked for by someone the API would refuse", () => {
      expect(
        asked({ includeDeleted: true, status: ["deleted"] }, false)
      ).toEqual({})
    })

    it("are not asked for by a leftover choice once the switch is off", () => {
      expect(asked({ status: ["deleted"] })).toEqual({})
    })
  })
})

describe("effectiveUserFilters", () => {
  // The bar draws these. "Deleted" left in it, over a request that dropped it,
  // is a filter shown as active above a list of everybody.
  it("takes out what this viewer cannot ask for", () => {
    const link: UserListFilters = {
      ...none,
      includeDeleted: true,
      status: ["deleted", "locked"],
    }
    expect(effectiveUserFilters(link, false)).toEqual({
      ...none,
      status: ["locked"],
    })
    expect(effectiveUserFilters(link, true)).toEqual(link)
    expect(
      effectiveUserFilters({ ...link, includeDeleted: false }, true).status
    ).toEqual(["locked"])
  })
})

describe("the filters in the address bar", () => {
  it("drop an id that is not one, which the API would refuse with an error page", () => {
    expect(USER_FILTER_SCHEMA.roleId.parse("not-an-id")).toBe("")
    expect(
      USER_FILTER_SCHEMA.roleId.parse("aaaaaaaa-0000-0000-0000-000000000001")
    ).toBe("aaaaaaaa-0000-0000-0000-000000000001")
  })
})

describe("what is narrowing", () => {
  it("is every filter but the deleted-accounts switch", () => {
    expect(hasUserFilters({ ...none, includeDeleted: true })).toBe(false)
    expect(hasUserFilters({ ...none, status: ["locked"] })).toBe(true)
    expect(hasUserFilters({ ...none, createdTo: "2026-12-03" })).toBe(true)
  })

  it("keeps the folded filters open only for one of their own", () => {
    expect(hasSecondaryUserFilters({ ...none, status: ["locked"] })).toBe(false)
    expect(hasSecondaryUserFilters({ ...none, lastLogin: "never" })).toBe(true)
  })
})

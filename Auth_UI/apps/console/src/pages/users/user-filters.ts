import type { Schemas } from "@authsystem/api/types"
import {
  booleanUrlFilter,
  dateUrlFilter,
  enumArrayUrlFilter,
  enumUrlFilter,
  stringUrlFilter,
  type ListUrlStateOptions,
} from "@authsystem/ui/hooks/use-search-query"

import { DEFAULT_PAGE_SIZE } from "@/lib/constants"
import { SORTABLE_COLUMNS } from "@/lib/sortable-columns"

import { ACCOUNT_TYPE_CODES } from "./account-type"

/**
 * What the users list can be narrowed by, and how that narrowing reaches the API.
 *
 * All of it happens on the server, over every account. {@link toUserQuery} is
 * the one mapping: the list, its export and its cache key are all built from
 * its result, so none of them can hold a different set of people.
 */
export const USER_STATUS_KEYS = [
  "active",
  "inactive",
  "locked",
  "pending",
] as const
export type UserStatusKey = (typeof USER_STATUS_KEYS)[number]

export function isStatusKey(value: string): value is UserStatusKey {
  return (USER_STATUS_KEYS as readonly string[]).includes(value)
}

/** The domain enum's numbers, which is what the API's query parameter is typed as. */
const STATUS_CODES: Record<UserStatusKey, Schemas["UserStatus"]> = {
  active: 1,
  inactive: 2,
  locked: 3,
  pending: 4,
}

export const LAST_LOGIN_KEYS = ["never", "recent", "stale"] as const
export type LastLoginKey = (typeof LAST_LOGIN_KEYS)[number]
const RECENT_DAYS = 30
const STALE_DAYS = 90

export type UserListFilters = {
  /** Which tab: the team unless the address says otherwise, so the page opens on it. */
  accountType: "" | "user"
  includeDeleted: boolean
  /** "deleted" is no account status; it is offered only while deleted accounts are listed. */
  status: Array<UserStatusKey | "deleted">
  roleId: string
  permissionId: string
  applicationId: string
  organizationId: string
  /** Three states, so a string: "" does not narrow, which is not the same as "off". */
  twoFactor: "" | "on" | "off"
  /** "none": no password (added with the welcome message, from Google or Apple, or removed by its owner). */
  password: "" | "none" | "set"
  lastLogin: "" | LastLoginKey
  createdFrom: string
  createdTo: string
}

/** An id from a hand-edited link that is not one would be refused with a 400. */
const idFilter = () =>
  stringUrlFilter({
    maxLength: 36,
    pattern: /^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i,
  })

export const USER_FILTER_SCHEMA = {
  accountType: enumUrlFilter(["user"]),
  includeDeleted: booleanUrlFilter(),
  status: enumArrayUrlFilter([...USER_STATUS_KEYS, "deleted"]),
  roleId: idFilter(),
  permissionId: idFilter(),
  applicationId: idFilter(),
  organizationId: idFilter(),
  twoFactor: enumUrlFilter(["on", "off"]),
  password: enumUrlFilter(["none", "set"]),
  lastLogin: enumUrlFilter(LAST_LOGIN_KEYS),
  createdFrom: dateUrlFilter(),
  createdTo: dateUrlFilter(),
}

/** The page's address: what it reads from it, and so what a saved view can hold. */
export const USERS_LIST_URL_OPTIONS = {
  defaultPageSize: DEFAULT_PAGE_SIZE,
  sortableColumns: SORTABLE_COLUMNS.users,
  defaultSorting: [{ id: "createdAt", desc: true }],
  filters: USER_FILTER_SCHEMA,
} satisfies ListUrlStateOptions<UserListFilters>

/** Every filter off. The tab and the deleted-accounts switch are views of their own and stay as they are. */
export const NO_USER_FILTERS: Omit<
  UserListFilters,
  "accountType" | "includeDeleted"
> = {
  status: [],
  roleId: "",
  permissionId: "",
  applicationId: "",
  organizationId: "",
  twoFactor: "",
  password: "",
  lastLogin: "",
  createdFrom: "",
  createdTo: "",
}

export function hasUserFilters(filters: UserListFilters): boolean {
  return (
    Object.keys(NO_USER_FILTERS) as (keyof typeof NO_USER_FILTERS)[]
  ).some((key) => filters[key].length > 0)
}

/** The filters kept behind "More filters", which stays open while one of them narrows. */
export function hasSecondaryUserFilters(filters: UserListFilters): boolean {
  return Boolean(
    filters.organizationId ||
    filters.twoFactor ||
    filters.password ||
    filters.lastLogin ||
    filters.createdFrom ||
    filters.createdTo
  )
}

/**
 * The filters as this viewer can have them. "Deleted" is a status only while the
 * deleted accounts are listed, and only for who may list them; a link can carry
 * it past both. Left in, the bar would say "Deleted" over everybody.
 */
export function effectiveUserFilters(
  filters: UserListFilters,
  canSeeDeleted: boolean
): UserListFilters {
  const includeDeleted = canSeeDeleted && filters.includeDeleted
  return {
    ...filters,
    includeDeleted,
    status: includeDeleted
      ? filters.status
      : filters.status.filter((key) => key !== "deleted"),
  }
}

/** The status filter of a list that serves live accounts only. */
export function toStatusQuery(status: readonly UserStatusKey[]) {
  return status.length ? status.map((key) => STATUS_CODES[key]) : undefined
}

/**
 * URL state as the API's query parameters. `undefined`, never `""` or `false`,
 * for what is not set: the server would bind those as values.
 *
 * @param filters what the bar shows: {@link effectiveUserFilters}.
 */
export function toUserQuery(
  filters: UserListFilters,
  today: Date = new Date()
) {
  const live = filters.status.filter((key) => key !== "deleted")
  const withDeleted = filters.includeDeleted
  const deletedPicked = withDeleted && filters.status.includes("deleted")

  return {
    // No status chosen lists the deleted beside the live; a choice of statuses
    // lists exactly those, the deleted among them only when "deleted" is one.
    includeDeleted:
      withDeleted &&
      (filters.status.length === 0 || (deletedPicked && live.length > 0))
        ? true
        : undefined,
    onlyDeleted: deletedPicked && live.length === 0 ? true : undefined,
    accountType: ACCOUNT_TYPE_CODES[filters.accountType || "team"],
    status: toStatusQuery(live),
    roleId: filters.roleId || undefined,
    permissionId: filters.permissionId || undefined,
    applicationId: filters.applicationId || undefined,
    organizationId: filters.organizationId || undefined,
    twoFactorEnabled:
      filters.twoFactor === "" ? undefined : filters.twoFactor === "on",
    hasPassword:
      filters.password === "" ? undefined : filters.password === "set",
    neverSignedIn: filters.lastLogin === "never" ? true : undefined,
    lastLoginFrom:
      filters.lastLogin === "recent"
        ? daysBefore(today, RECENT_DAYS)
        : undefined,
    lastLoginBefore:
      filters.lastLogin === "stale" ? daysBefore(today, STALE_DAYS) : undefined,
    // Whole days, and the last one included: its end is the next day's start.
    createdFrom: filters.createdFrom
      ? dayStart(filters.createdFrom, 0)
      : undefined,
    createdBefore: filters.createdTo
      ? dayStart(filters.createdTo, 1)
      : undefined,
  }
}

/** Midnight, so the same day asks the same question and the cached answer is found. */
function daysBefore(today: Date, days: number): string {
  return new Date(
    today.getFullYear(),
    today.getMonth(),
    today.getDate() - days
  ).toISOString()
}

function dayStart(date: string, offset: number): string {
  const [year, month, day] = date.split("-").map(Number)
  return new Date(year, month - 1, day + offset).toISOString()
}

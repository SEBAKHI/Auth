import type { Schemas } from "@authsystem/api/types"

/**
 * Whether an account belongs to the team or to a person who uses the
 * applications. It sorts lists and grants nothing.
 */
export const ACCOUNT_TYPES = ["team", "user"] as const
export type AccountTypeKey = (typeof ACCOUNT_TYPES)[number]

/** The domain enum's numbers: what a query parameter is typed as, and what a body may carry. */
export const ACCOUNT_TYPE_CODES: Record<
  AccountTypeKey,
  Schemas["AccountType"]
> = { team: 1, user: 2 }

/**
 * The type an account came back with. A body carries the enum by name although
 * the schema calls it a number; undefined is an API from before it existed.
 */
export function accountTypeOf(
  user: { accountType?: unknown } | undefined
): AccountTypeKey | undefined {
  switch (user?.accountType) {
    case "Team":
    case 1:
      return "team"
    case "User":
    case 2:
      return "user"
    default:
      return undefined
  }
}

export function otherAccountType(type: AccountTypeKey): AccountTypeKey {
  return type === "team" ? "user" : "team"
}

/**
 * Which allowed action the move to `type` is. Whoever holds a permission on the platform stays
 * with the team, so leaving it has an answer of its own.
 */
export function moveAction(type: AccountTypeKey): "update" | "leaveTeam" {
  return type === "user" ? "leaveTeam" : "update"
}

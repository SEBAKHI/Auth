import type { Schemas } from "@authsystem/api/types"

import { ACCOUNT_TYPE_CODES, type AccountTypeKey } from "./account-type"

/** The most people one request adds each way; the server's own numbers win when it sends them. */
export const MOST_WITH_WELCOME = 100
export const MOST_BY_HAND = 20

/**
 * What one address is to a new account. "duplicate" is the page's own: the same
 * address twice in one list, the second of which would be refused.
 */
export type AddressState =
  | "unchecked"
  | "available"
  | "taken"
  | "invalid"
  | "duplicate"

/** What one person may change from what everyone gets. Undefined: as everyone. */
export interface PersonChoices {
  /** "" gives this person no role, whatever everyone gets. */
  roleId?: string
  accountType?: AccountTypeKey
  preferredLanguage?: string
}

export interface WelcomePerson extends PersonChoices {
  key: string
  email: string
  firstName: string
  lastName: string
  state: AddressState
  /** Why saving refused this person, in the request's language. */
  refusal?: string
}

export interface ManualPerson extends PersonChoices {
  key: string
  email: string
  firstName: string
  lastName: string
  password: string
  phoneNumber: string
  timeZone: string
  refusal?: string
}

/** What everyone of the request gets unless a person says otherwise. */
export interface SharedChoices {
  roleId: string
  accountType: AccountTypeKey
  preferredLanguage: string
}

let next = 0
export const newKey = (): string => `p${++next}`

/** Angle brackets, quotes and the separators people paste between fields. */
const SEPARATORS = /[\s,;]+/

const tokensOf = (text: string) =>
  text
    .split(SEPARATORS)
    .map((token) => token.replace(/^[<"'(]+|[>"')]+$/g, ""))
    .filter((token) => token.length > 0)

/**
 * One person per address: the token with an "@" is the address, wherever it is,
 * and the words around it the name, the first of them the first name. "Rana
 * Haddad <rana@example.com>" and "rana@example.com, Rana, Haddad" read the same.
 * A line with several addresses, as a mail program copies them ("Rana
 * <rana@x.com>; Sami <sami@x.com>"), is one person per address: split at the
 * semicolons and commas, and an address left beside another stands alone. A line
 * with no "@" keeps the line as its address, which the check then calls invalid:
 * dropped silently, a person would go missing from the list.
 */
export function parseAddresses(
  text: string
): Array<Pick<WelcomePerson, "email" | "firstName" | "lastName">> {
  return text
    .split(/\r?\n/)
    .map((line) => line.trim())
    .filter((line) => line.length > 0)
    .flatMap((line) => {
      const several = tokensOf(line).filter((token) => token.includes("@")).length > 1
      const pieces = several ? line.split(/[;,]+/) : [line]
      return pieces.flatMap((piece) => {
        const tokens = tokensOf(piece)
        const addresses = tokens.filter((token) => token.includes("@"))
        if (tokens.length === 0) return []
        if (addresses.length === 0)
          return several ? [] : [{ email: line, firstName: "", lastName: "" }]
        // Two addresses with nothing between them but spaces: each alone, no name to share.
        if (addresses.length > 1)
          return addresses.map((email) => ({ email, firstName: "", lastName: "" }))
        const names = tokens.filter((token) => !token.includes("@"))
        return [
          {
            email: addresses[0],
            firstName: names[0] ?? "",
            lastName: names.slice(1).join(" "),
          },
        ]
      })
    })
}

/** The second of two equal addresses, by the rule the server compares them with: case does not count. */
export function markDuplicates<T extends { email: string; state: AddressState }>(
  people: T[]
): T[] {
  const seen = new Set<string>()
  return people.map((person) => {
    const address = person.email.trim().toLowerCase()
    if (seen.has(address)) return { ...person, state: "duplicate" }
    seen.add(address)
    return person
  })
}

/** The server's answer for each address, on the people of the page. */
export function applyChecks(
  people: WelcomePerson[],
  checks: Schemas["AddressCheck"][]
): WelcomePerson[] {
  return markDuplicates(
    people.map((person, index) => ({
      ...person,
      state: addressStateOf(checks[index]?.state),
      refusal: undefined,
    }))
  )
}

function addressStateOf(state: unknown): AddressState {
  switch (state) {
    case "Available":
    case 1:
      return "available"
    case "Taken":
    case 2:
      return "taken"
    case "Invalid":
    case 3:
      return "invalid"
    default:
      return "unchecked"
  }
}

/** The request member for one person, everyone's choices filled in where the person made none. */
export function toNewAccount(
  person: PersonChoices & {
    email: string
    firstName: string
    lastName: string
    password?: string
    phoneNumber?: string
    timeZone?: string
  },
  shared: SharedChoices
): Schemas["NewAccountRequest"] {
  const roleId = person.roleId ?? shared.roleId
  return {
    email: person.email.trim(),
    firstName: person.firstName.trim() || null,
    lastName: person.lastName.trim() || null,
    password: person.password || null,
    phoneNumber: person.phoneNumber?.trim() || null,
    preferredLanguage:
      person.preferredLanguage || shared.preferredLanguage || null,
    timeZone: person.timeZone || null,
    accountType:
      ACCOUNT_TYPE_CODES[person.accountType ?? shared.accountType],
    roleId: roleId || null,
  }
}

/** What saving did to the people sent, by their place in the request. */
export interface BulkOutcome<T> {
  created: Array<{ person: T; roleProblem: string | null }>
  /** The people not added, each with why; the ones to keep on the page. */
  refused: T[]
}

export function readOutcome<T extends { refusal?: string }>(
  sent: T[],
  response: Schemas["BulkCreationResponse"] | undefined
): BulkOutcome<T> {
  const created = (response?.created ?? []).flatMap((account) => {
    const person = sent[Number(account.index)]
    return person
      ? [{ person, roleProblem: account.roleError?.detail ?? null }]
      : []
  })
  const refused = (response?.refused ?? []).flatMap((account) => {
    const person = sent[Number(account.index)]
    return person
      ? [{ ...person, refusal: account.error.detail ?? account.error.code }]
      : []
  })
  return { created, refused }
}

/**
 * A role reaches the platform and carries something: the one a person added
 * without a password never gets, since the mailbox alone would then hold that
 * authority. The server refuses it too.
 */
export function givesPlatformAuthority(
  role: Pick<Schemas["RoleDto"], "applicationId" | "permissions">
): boolean {
  return !role.applicationId && (role.permissions?.length ?? 0) > 0
}

import { describe, expect, it } from "vitest"

import {
  applyChecks,
  givesPlatformAuthority,
  markDuplicates,
  parseAddresses,
  readOutcome,
  toNewAccount,
  type WelcomePerson,
} from "./bulk-people"
import { awaitsWelcome } from "./use-user-actions"

/**
 * What the page that adds several people does with what it is given: the lines
 * pasted, the server's checks and its answer. Deliberate breaks, each verified
 * red: a line without "@" dropped; a second address on a line read as a name; duplicates compared with case; a person's
 * "no role" read as "as everyone"; an answer read by order instead of index.
 */

const person = (email: string, extra: Partial<WelcomePerson> = {}): WelcomePerson => ({
  key: email,
  email,
  firstName: "",
  lastName: "",
  state: "unchecked",
  ...extra,
})

describe("parseAddresses", () => {
  it("reads the address wherever it is on the line, and the words around it as the name", () => {
    expect(
      parseAddresses(
        "rana@example.com Rana Haddad\nSami Nasser <sami@example.com>\n\n  lina@example.com, Lina , Al Khoury ; \nyara@example.com"
      )
    ).toEqual([
      { email: "rana@example.com", firstName: "Rana", lastName: "Haddad" },
      { email: "sami@example.com", firstName: "Sami", lastName: "Nasser" },
      { email: "lina@example.com", firstName: "Lina", lastName: "Al Khoury" },
      { email: "yara@example.com", firstName: "", lastName: "" },
    ])
  })

  it("reads one person per address on a line a mail program copied, never the next address as a name", () => {
    expect(parseAddresses("Rana Haddad <rana@x.com>; Sami Ali <sami@x.com>\na@x.com, b@x.com; c@x.com\nd@x.com e@x.com")).toEqual([
      { email: "rana@x.com", firstName: "Rana", lastName: "Haddad" },
      { email: "sami@x.com", firstName: "Sami", lastName: "Ali" },
      { email: "a@x.com", firstName: "", lastName: "" },
      { email: "b@x.com", firstName: "", lastName: "" },
      { email: "c@x.com", firstName: "", lastName: "" },
      { email: "d@x.com", firstName: "", lastName: "" },
      { email: "e@x.com", firstName: "", lastName: "" },
    ])
  })

  it("keeps a line with no address, for the check to call it invalid: dropped, a person would go missing", () => {
    expect(parseAddresses("Rana Haddad")).toEqual([
      { email: "Rana Haddad", firstName: "", lastName: "" },
    ])
  })
})

describe("the checks", () => {
  it("marks the second of two equal addresses, whatever their case", () => {
    expect(
      markDuplicates([person("a@example.com"), person("A@Example.com ")]).map((p) => p.state)
    ).toEqual(["unchecked", "duplicate"])
  })

  it("reads the server's states by name or by number, and clears an older refusal", () => {
    const people = [
      person("a@example.com", { refusal: "earlier" }),
      person("b@example.com"),
      person("c"),
      person("a@example.com"),
    ]
    const checked = applyChecks(people, [
      { email: "a@example.com", state: "Available" as never },
      { email: "b@example.com", state: 2 },
      { email: "c", state: "Invalid" as never },
      { email: "a@example.com", state: 1 },
    ])
    expect(checked.map((p) => p.state)).toEqual(["available", "taken", "invalid", "duplicate"])
    expect(checked[0].refusal).toBeUndefined()
  })
})

describe("toNewAccount", () => {
  const shared = { roleId: "role-all", accountType: "team" as const, preferredLanguage: "ar" }

  it("gives each person what everyone gets, unless the person says otherwise", () => {
    expect(toNewAccount(person(" a@example.com "), shared)).toEqual({
      email: "a@example.com",
      firstName: null,
      lastName: null,
      password: null,
      phoneNumber: null,
      preferredLanguage: "ar",
      timeZone: null,
      accountType: 1,
      roleId: "role-all",
    })
    expect(
      toNewAccount(
        person("b@example.com", { roleId: "", accountType: "user", preferredLanguage: "fr", firstName: "Lina" }),
        shared
      )
    ).toMatchObject({ roleId: null, accountType: 2, preferredLanguage: "fr", firstName: "Lina" })
  })
})

describe("readOutcome", () => {
  it("finds each person by the place the server names, and keeps the refused with their reason", () => {
    const sent = [person("a@example.com"), person("b@example.com"), person("c@example.com")]
    const outcome = readOutcome(sent, {
      created: [
        { index: "2", userId: "u-c", roleError: { code: "User.RoleAlreadyAssigned", detail: "Has it already." } },
        { index: 0, userId: "u-a", roleError: null },
      ],
      refused: [{ index: 1, error: { code: "User.DuplicateEmail", detail: "Taken." } }],
    })
    expect(outcome.created.map(({ person: p, roleProblem }) => [p.email, roleProblem])).toEqual([
      ["c@example.com", "Has it already."],
      ["a@example.com", null],
    ])
    expect(outcome.refused).toEqual([{ ...sent[1], refusal: "Taken." }])
  })
})

describe("awaitsWelcome", () => {
  it("is an active account with no password whose owner never signed in", () => {
    const waiting = { hasPassword: false, lastLoginAt: null, status: "Active" as never, isDeleted: false }
    expect(awaitsWelcome(waiting)).toBe(true)
    expect(awaitsWelcome({ ...waiting, hasPassword: true })).toBe(false)
    expect(awaitsWelcome({ ...waiting, lastLoginAt: "2026-12-22T08:00:00Z" })).toBe(false)
    expect(awaitsWelcome({ ...waiting, status: "Locked" as never })).toBe(false)
    expect(awaitsWelcome({ ...waiting, isDeleted: true })).toBe(false)
    // An older API that sends no hasPassword offers nothing it cannot judge.
    expect(awaitsWelcome({ ...waiting, hasPassword: undefined })).toBe(false)
  })
})

describe("givesPlatformAuthority", () => {
  it("is a platform role that carries something, never one of an application", () => {
    expect(givesPlatformAuthority({ applicationId: null, permissions: ["users:read"] })).toBe(true)
    expect(givesPlatformAuthority({ applicationId: null, permissions: [] })).toBe(false)
    expect(givesPlatformAuthority({ applicationId: "app", permissions: ["shop:read"] })).toBe(false)
  })
})

import { afterEach, beforeEach, describe, expect, it } from "vitest"

import { setAccessToken } from "@authsystem/api/token-store"

import {
  accountName,
  forgetAccount,
  MAX_REMEMBERED_ACCOUNTS,
  readRememberedAccounts,
  refreshRememberedAccount,
  rememberAccount,
  rememberSignedInAccount,
  dropSignedInAccountPassword,
  startSignedInAccountWithPasskey,
  REMEMBERED_ACCOUNTS_KEY,
  type RememberedAccount,
  type SignInWay,
} from "./remembered-accounts"

/**
 * The browser's list of accounts that signed in here (owner, 2026-11-22,
 * reversing D-215-4): newest first, each account once, five at most; removed
 * locally; refreshed from the profile, never added by it.
 */

/** A token the client can decode: the signature is never checked here. */
function tokenFor(claims: Record<string, unknown>): string {
  const encode = (value: unknown) =>
    btoa(JSON.stringify(value))
      .replace(/\+/g, "-")
      .replace(/\//g, "_")
      .replace(/=+$/, "")
  return `${encode({ alg: "none" })}.${encode(claims)}.sig`
}

function account(
  n: number,
  name: string | null = `Person ${n}`
): RememberedAccount {
  return { id: `id-${n}`, email: `person${n}@example.com`, name }
}

function emails(): string[] {
  return readRememberedAccounts().map((entry) => entry.email)
}

/** Makes the storage accessor throw; returns the undo. */
function blockLocalStorage(): () => void {
  const own = Object.getOwnPropertyDescriptor(window, "localStorage")
  Object.defineProperty(window, "localStorage", {
    configurable: true,
    get() {
      throw new DOMException("blocked", "SecurityError")
    },
  })
  return () => {
    if (own) Object.defineProperty(window, "localStorage", own)
  }
}

beforeEach(() => {
  window.localStorage.clear()
  setAccessToken(null)
})

afterEach(() => {
  setAccessToken(null)
})

describe("the remembered accounts", () => {
  it("puts the latest sign-in first, and an account signing in again moves up", () => {
    rememberAccount(account(1), "password")
    rememberAccount(account(2), "password")
    rememberAccount(account(1), "password")

    expect(emails()).toEqual(["person1@example.com", "person2@example.com"])
  })

  it("keeps five, and a sixth pushes out the one used longest ago", () => {
    for (let n = 1; n <= MAX_REMEMBERED_ACCOUNTS + 1; n += 1)
      rememberAccount(account(n), "password")

    expect(emails()).toEqual([
      "person6@example.com",
      "person5@example.com",
      "person4@example.com",
      "person3@example.com",
      "person2@example.com",
    ])
  })

  it("keeps one entry per address: a new account with an old address replaces its entry", () => {
    rememberAccount(account(1), "password")
    rememberAccount(
      { id: "id-new", email: "PERSON1@example.com", name: null },
      "code"
    )

    expect(readRememberedAccounts()).toEqual([
      {
        id: "id-new",
        email: "PERSON1@example.com",
        name: null,
        ways: ["code"],
      },
    ])
  })

  it("remembers the account of the token just stored: its id, address and name", () => {
    setAccessToken(
      tokenFor({ sub: "id-9", email: "nine@example.com", name: "Nine Person" })
    )

    rememberSignedInAccount("password")

    expect(readRememberedAccounts()).toEqual([
      {
        id: "id-9",
        email: "nine@example.com",
        name: "Nine Person",
        ways: ["password"],
      },
    ])
  })

  it("remembers an account without a name by its address alone", () => {
    setAccessToken(tokenFor({ sub: "id-9", email: "nine@example.com" }))

    rememberSignedInAccount("password")

    expect(readRememberedAccounts()).toEqual([
      {
        id: "id-9",
        email: "nine@example.com",
        name: null,
        ways: ["password"],
      },
    ])
  })

  it("remembers nothing without a token, or from one without an id or an address", () => {
    rememberSignedInAccount("password")
    setAccessToken(tokenFor({ email: "nine@example.com" }))
    rememberSignedInAccount("password")
    setAccessToken(tokenFor({ sub: "id-9" }))
    rememberSignedInAccount("password")

    expect(window.localStorage.getItem(REMEMBERED_ACCOUNTS_KEY)).toBeNull()
  })

  it("forgets one account without touching the others, and leaves no key once empty", () => {
    rememberAccount(account(1), "password")
    rememberAccount(account(2), "password")

    expect(forgetAccount("id-2").map((entry) => entry.id)).toEqual(["id-1"])
    expect(emails()).toEqual(["person1@example.com"])

    expect(forgetAccount("id-1")).toEqual([])
    expect(window.localStorage.getItem(REMEMBERED_ACCOUNTS_KEY)).toBeNull()
  })

  it("takes a changed address and name from the profile, where the entry stands", () => {
    rememberAccount(account(1), "password")
    rememberAccount(account(2), "password")

    refreshRememberedAccount({
      id: "ID-1",
      email: "renamed@example.com",
      name: "Renamed",
    })

    expect(readRememberedAccounts()).toEqual([
      { ...account(2), ways: ["password"] },
      // The kept id and its ways stay; the profile knows nothing of the ways.
      {
        id: "id-1",
        email: "renamed@example.com",
        name: "Renamed",
        ways: ["password"],
      },
    ])
  })

  it("never adds an account from the profile: a removed one does not come back", () => {
    rememberAccount(account(1), "password")
    forgetAccount("id-1")

    refreshRememberedAccount(account(1))

    expect(readRememberedAccounts()).toEqual([])
  })

  it("reads anything but a list of entries as no list, and drops entries that are not ones", () => {
    window.localStorage.setItem(REMEMBERED_ACCOUNTS_KEY, "{not json")
    expect(readRememberedAccounts()).toEqual([])

    window.localStorage.setItem(
      REMEMBERED_ACCOUNTS_KEY,
      JSON.stringify({ id: "x" })
    )
    expect(readRememberedAccounts()).toEqual([])

    window.localStorage.setItem(
      REMEMBERED_ACCOUNTS_KEY,
      JSON.stringify([
        "person@example.com",
        { id: "", email: "a@example.com" },
        { id: "id-1", email: "not an address" },
        { id: "id-2", email: `${"a".repeat(400)}@example.com` },
        { id: "id-3", email: "ok@example.com", name: 42 },
      ])
    )
    expect(readRememberedAccounts()).toEqual([
      { id: "id-3", email: "ok@example.com", name: null },
    ])
  })

  it("keeps no list and throws nothing where storage cannot be reached", () => {
    const undo = blockLocalStorage()
    try {
      setAccessToken(tokenFor({ sub: "id-9", email: "nine@example.com" }))
      expect(() => rememberSignedInAccount("password")).not.toThrow()
      expect(() => forgetAccount("id-9")).not.toThrow()
      expect(() => refreshRememberedAccount(account(9))).not.toThrow()
      expect(readRememberedAccounts()).toEqual([])
    } finally {
      undo()
    }
  })

  it("forms the name as the server does: the parts that are not blank, joined by a space", () => {
    expect(accountName(" Ada ", " Lovelace ")).toBe("Ada Lovelace")
    expect(accountName("Ada", "  ")).toBe("Ada")
    expect(accountName("", null)).toBeNull()
  })
})

describe("the ways that worked here, with their account (OI-358)", () => {
  function waysOf(id: string) {
    return readRememberedAccounts().find((entry) => entry.id === id)?.ways
  }

  it("puts the newest way first, each once, and leaves the other accounts theirs", () => {
    rememberAccount(account(1), "password")
    rememberAccount(account(1), "passkey")
    rememberAccount(account(2), "code")
    rememberAccount(account(1), "password")

    expect(waysOf("id-1")).toEqual(["password", "passkey"])
    expect(waysOf("id-2")).toEqual(["code"])
  })

  it("starts an account made again with the same address with none of the old one's (T3)", () => {
    rememberAccount(account(1), "passkey")
    rememberAccount({ ...account(1), id: "id-new" }, "code")

    expect(readRememberedAccounts()).toEqual([
      { ...account(1), id: "id-new", ways: ["code"] },
    ])
  })

  it("goes with the account when it is removed from the list", () => {
    rememberAccount(account(1), "passkey")
    forgetAccount("id-1")
    rememberAccount(account(1), "password")

    expect(waysOf("id-1")).toEqual(["password"])
  })

  it("keeps the ways when the profile brings a new name or address (T2)", () => {
    rememberAccount(account(1), "passkey")

    refreshRememberedAccount({ ...account(1), name: "Renamed" })

    expect(readRememberedAccounts()).toEqual([
      { ...account(1), name: "Renamed", ways: ["passkey"] },
    ])
  })

  it("reads the ways word by word: an unknown one is dropped, and the entry stays", () => {
    window.localStorage.setItem(
      REMEMBERED_ACCOUNTS_KEY,
      JSON.stringify([
        { ...account(1), ways: ["telepathy", "code", 7, "code", "passkey"] },
        { ...account(2), ways: "passkey" },
        account(3),
      ])
    )

    expect(readRememberedAccounts()).toEqual([
      { ...account(1), ways: ["code", "passkey"] },
      { ...account(2), ways: [] },
      account(3),
    ])
  })

  describe("the signed-in account's way, changed without a sign-in (G7)", () => {
    beforeEach(() => {
      rememberAccount(account(1), "password")
      rememberAccount(account(2), "password")
      setAccessToken(tokenFor({ sub: "ID-1", email: "person1@example.com" }))
    })

    it("puts an added passkey first, where the entry stands, and touches no other account", () => {
      startSignedInAccountWithPasskey()

      expect(readRememberedAccounts()).toEqual([
        { ...account(2), ways: ["password"] },
        { ...account(1), ways: ["passkey", "password"] },
      ])
    })

    it.each<[SignInWay[] | undefined, SignInWay[]]>([
      [["password"], ["code"]],
      [["password", "code"], ["code"]],
      [["code", "password"], ["code"]],
      [["passkey", "password"], ["passkey", "code"]],
      // Kept before the ways were: nothing is known but that the password is gone.
      [undefined, ["code"]],
    ])("takes a removed password out of %j: %j leads, and the others keep theirs (T11)", (ways, left) => {
      window.localStorage.setItem(
        REMEMBERED_ACCOUNTS_KEY,
        JSON.stringify([{ ...account(1), ways }, { ...account(2), ways: ["password"] }])
      )

      dropSignedInAccountPassword()

      expect(waysOf("id-1")).toEqual(left)
      expect(waysOf("id-2")).toEqual(["password"])
    })

    it("never adds: an account removed from the list stays out of it", () => {
      forgetAccount("id-1")

      startSignedInAccountWithPasskey()
      dropSignedInAccountPassword()

      expect(readRememberedAccounts().map((entry) => entry.id)).toEqual(["id-2"])
    })

    it("writes nothing without a session, and throws nothing where storage is blocked", () => {
      setAccessToken(null)
      startSignedInAccountWithPasskey()
      expect(waysOf("id-1")).toEqual(["password"])

      setAccessToken(tokenFor({ sub: "id-1" }))
      const undo = blockLocalStorage()
      try {
        expect(() => startSignedInAccountWithPasskey()).not.toThrow()
      } finally {
        undo()
      }
    })
  })
})

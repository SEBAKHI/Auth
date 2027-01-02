import { existsSync, readFileSync } from "node:fs"
import { dirname, join } from "node:path"

import { describe, expect, it, vi } from "vitest"

vi.mock("../auth-context", () => ({ useAuth: () => ({ permissions: [], mfaRequirement: "none" }) }))

import type { SignInWay } from "../remembered-accounts"
import {
  additionNeedsPasskey,
  MAX_PASSKEYS_PER_ACCOUNT,
  mayAddPasskeyForThisBrowser,
} from "./another-passkey"

/**
 * OI-358 B: what the browser says beforehand about a passkey beside another. The rule itself is the
 * server's, held by the table of RegisterPasskeyCommandHandlerTests.
 *
 * Deliberate breaks, each verified red: the administrator's half dropped, and the email's; the ways
 * of this browser not read; an account this browser does not keep offered one; the limit not read.
 */
describe("whether the addition needs the passkey the account holds (D4)", () => {
  const FACTORS = {
    none: { qualifyingMfa: false, totpEnabled: false },
    passkey: { qualifyingMfa: true, totpEnabled: false },
    app: { qualifyingMfa: true, totpEnabled: true },
  }

  it.each([
    ["none", false, true, false],
    ["none", true, true, false],
    ["none", false, false, false],
    ["passkey", false, true, false],
    ["passkey", true, true, true],
    ["passkey", false, false, true],
    ["passkey", true, false, true],
    ["app", false, true, false],
    ["app", true, true, false],
    ["app", false, false, false],
  ] as const)("factor %s, administers %s, email %s: %s", (factor, administers, emailCodeAvailable, needs) => {
    expect(additionNeedsPasskey({ ...FACTORS[factor], emailCodeAvailable }, administers)).toBe(needs)
  })
})

describe("whether the offer suggests one to an account that holds one (D5)", () => {
  const ID = "0000aaaa-0000-0000-0000-000000000001"
  const ACCOUNT = { id: ID, passkeyCount: 1, qualifyingMfa: true, totpEnabled: false, emailCodeAvailable: true }
  const entry = (id: string, ways?: SignInWay[]) => ({ id, email: "person@example.test", name: null, ways })
  const offered = (
    account: Partial<typeof ACCOUNT> = {},
    { administers = false, here = [entry(ID, ["code"])] } = {}
  ) => mayAddPasskeyForThisBrowser({ ...ACCOUNT, ...account }, administers, here)

  it("does, where it came in by other ways, or has an entry from before the ways were kept", () => {
    expect(offered()).toBe(true)
    expect(offered({}, { here: [entry(ID)] })).toBe(true)
  })

  it("does not where this browser does not keep the account: it cannot know, nor learn, that its passkey is here", () => {
    expect(offered({}, { here: [] })).toBe(false)
    expect(offered({}, { here: [entry("another", ["code"])] })).toBe(false)
  })

  it("does not once its passkey worked here, whatever else did, and however the id is written", () => {
    expect(offered({}, { here: [entry(ID, ["password", "passkey"])] })).toBe(false)
    expect(offered({}, { here: [entry(ID.toUpperCase(), ["passkey"])] })).toBe(false)
  })

  it("reads the ways of this account alone", () => {
    expect(offered({}, { here: [entry("another", ["passkey"]), entry(ID, ["code"])] })).toBe(true)
  })

  it("does not for an account that holds none, or as many as it may", () => {
    expect(offered({ passkeyCount: 0 })).toBe(false)
    expect(offered({ passkeyCount: undefined })).toBe(false)
    expect(offered({ passkeyCount: MAX_PASSKEYS_PER_ACCOUNT - 1 })).toBe(true)
    expect(offered({ passkeyCount: MAX_PASSKEYS_PER_ACCOUNT })).toBe(false)
  })

  it("does not where the addition needs the passkey itself", () => {
    expect(offered({}, { administers: true })).toBe(false)
    expect(offered({ emailCodeAvailable: false })).toBe(false)
  })

  it("takes the server's limit", () => {
    const file = "Auth/Auth.Domain/Entities/UserPasskey.cs"
    let root = process.cwd()
    while (!existsSync(join(root, file)) && dirname(root) !== root) root = dirname(root)
    const limit = /MaxLivePerAccount = (\d+);/.exec(readFileSync(join(root, file), "utf8"))?.[1]
    expect(Number(limit)).toBe(MAX_PASSKEYS_PER_ACCOUNT)
  })
})

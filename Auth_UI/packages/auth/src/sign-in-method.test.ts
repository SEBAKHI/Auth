import { beforeEach, describe, expect, it } from "vitest"

import type { SignInOptions } from "@authsystem/ui/branding"

import type { RememberedAccount, SignInWay } from "./remembered-accounts"
import {
  challengeEnded,
  FULL_PROOF_KEY,
  isFullProofRequested,
  LAST_SIGN_IN_METHOD_KEY,
  readLastSignInMethod,
  rememberMethodForChallenge,
  requestFullProof,
  signInEnded,
  startingWay,
  type StartingWayFacts,
} from "./sign-in-method"

/**
 * OI-358: one rule for the way an address starts with, and the "sign in again"
 * dialog's add-only reason, which rides through the sign-out in this tab only.
 * The browser-wide word of D-215-4 is read for entries kept before the rule and
 * written by nothing.
 */

const OPTIONS: SignInOptions = {
  codeSignInOffered: true,
  passkeySignInOffered: false,
  primaryMethod: "code",
  selfRegistrationOpen: true,
  passwordAtSignUp: false,
  nameAtSignUp: false,
}

/** Makes both storage accessors throw; returns the undo. */
function blockStorage(): () => void {
  const names = ["localStorage", "sessionStorage"] as const
  const own = names.map((name) => Object.getOwnPropertyDescriptor(window, name))
  for (const name of names) {
    Object.defineProperty(window, name, {
      configurable: true,
      get() {
        throw new DOMException("blocked", "SecurityError")
      },
    })
  }
  return () => {
    names.forEach((name, index) => {
      const descriptor = own[index]
      if (descriptor) Object.defineProperty(window, name, descriptor)
      else delete (window as unknown as Record<string, unknown>)[name]
    })
  }
}

const PASSWORD_FIRST: SignInOptions = { ...OPTIONS, primaryMethod: "password" }
const EMAIL_OFF: SignInOptions = { ...OPTIONS, codeSignInOffered: false }

/** An account this browser does not know, without a passkey, in a code deployment. */
const UNKNOWN: StartingWayFacts = {
  options: OPTIONS,
  account: undefined,
  chosen: null,
  passkeyAsked: false,
  serverNamed: null,
  lookup: "none",
  lastMethod: null,
}

function known(...ways: SignInWay[]): RememberedAccount {
  return { id: "id-1", email: "ada@example.com", name: null, ways }
}

/** Listed before the ways were kept. */
const OLD_ENTRY: RememberedAccount = { id: "id-1", email: "ada@example.com", name: null }

describe("the way an address starts with (OI-358, G1)", () => {
  it.each<[string, Partial<StartingWayFacts>, SignInWay]>([
    // Each source alone.
    ["the deployment's code", {}, "code"],
    ["the deployment's password", { options: PASSWORD_FIRST }, "password"],
    ["no branding yet", { options: null }, "password"],
    ["a passkey that worked here", { account: known("passkey"), lookup: "passkey" }, "passkey"],
    ["a password that worked here", { account: known("password") }, "password"],
    ["a code that worked here", { options: PASSWORD_FIRST, account: known("code") }, "code"],
    ["the server's word", { serverNamed: "password" }, "password"],
    ["the passkey asked for", { passkeyAsked: true, lookup: "passkey" }, "passkey"],
    ["the person's choice", { chosen: "password" }, "password"],
    // Each against the next.
    [
      "the way that worked here before the deployment's",
      { options: PASSWORD_FIRST, account: known("code", "password") },
      "code",
    ],
    [
      "the server's word before the way that worked here",
      { account: known("passkey", "password"), lookup: "passkey", serverNamed: "code" },
      "code",
    ],
    [
      "the passkey asked for before the way that worked here (T7)",
      { account: known("password"), passkeyAsked: true, lookup: "passkey" },
      "passkey",
    ],
    [
      "the passkey asked for before the server's word",
      { passkeyAsked: true, lookup: "passkey", serverNamed: "code" },
      "passkey",
    ],
    [
      "the person's choice before everything",
      {
        chosen: "code",
        account: known("passkey"),
        passkeyAsked: true,
        lookup: "passkey",
        serverNamed: "password",
      },
      "code",
    ],
    // A passkey this browser did not sign in with starts nothing (G4, G5).
    ["a passkey elsewhere, unknown here", { lookup: "passkey" }, "code"],
    ["a passkey elsewhere, password here", { account: known("password"), lookup: "passkey" }, "password"],
    // Only what can run.
    ["a code while email is off (T10)", { options: EMAIL_OFF, account: known("code") }, "password"],
    [
      "a code while email is off, then the next way (T10)",
      { options: EMAIL_OFF, account: known("code", "passkey"), lookup: "passkey" },
      "passkey",
    ],
    ["the server's code while email is off", { options: EMAIL_OFF, serverNamed: "code" }, "password"],
    ["a passkey the account has no more", { account: known("passkey", "password") }, "password"],
    ["a passkey while passkeys are off", { account: known("passkey"), lookup: "off" }, "code"],
    ["a passkey, and a lookup with no answer", { account: known("passkey"), lookup: "unknown" }, "passkey"],
    ["the passkey asked for, of an account with none", { passkeyAsked: true }, "code"],
    ["an entry whose ways were damaged", { account: known(), lookup: "passkey" }, "code"],
    // Listed before the ways were kept: as it started then (G8).
    ["an old entry with a passkey", { account: OLD_ENTRY, lookup: "passkey", lastMethod: "password" }, "passkey"],
    ["an old entry and the browser's word", { account: OLD_ENTRY, lastMethod: "password" }, "password"],
    ["an old entry and no word", { account: OLD_ENTRY }, "code"],
    // The browser-wide word belongs to no one else (G2).
    ["the browser's word, for an unknown address", { lastMethod: "password" }, "code"],
    ["the browser's word, for an entry with its ways", { account: known("code"), lastMethod: "password" }, "code"],
  ])("%s", (_, facts, way) => {
    expect(startingWay({ ...UNKNOWN, ...facts })).toBe(way)
  })
})

describe("the browser-wide word (D-215-4), read and never written", () => {
  beforeEach(() => {
    window.localStorage.clear()
    window.sessionStorage.clear()
  })

  it("reads anything but the two words as nothing remembered", () => {
    window.localStorage.setItem(LAST_SIGN_IN_METHOD_KEY, "jane@one.example")

    expect(readLastSignInMethod()).toBeNull()
  })

  it("is written by no sign-in, challenged or not", () => {
    signInEnded()
    rememberMethodForChallenge("challenge-1", "code")
    challengeEnded("challenge-1")

    expect(window.localStorage.length).toBe(0)
  })

  it("falls back to the deployment's setting when storage cannot be reached", () => {
    // A browser that blocks site data throws on the accessor itself.
    const restore = blockStorage()
    try {
      expect(() => signInEnded()).not.toThrow()
      expect(() => requestFullProof()).not.toThrow()
      expect(readLastSignInMethod()).toBeNull()
      expect(isFullProofRequested()).toBe(false)
    } finally {
      restore()
    }
  })

  it("answers the reason of a challenged sign-in only once its challenge ends", () => {
    requestFullProof()
    rememberMethodForChallenge("challenge-1", "code")

    challengeEnded("another-challenge")
    expect(isFullProofRequested()).toBe(true)

    challengeEnded("challenge-1")
    expect(isFullProofRequested()).toBe(false)
  })
})

describe("the full-proof reason", () => {
  beforeEach(() => {
    window.localStorage.clear()
    window.sessionStorage.clear()
  })

  it("lives in this tab's session storage until a sign-in ends", () => {
    expect(isFullProofRequested()).toBe(false)

    requestFullProof()
    expect(window.sessionStorage.getItem(FULL_PROOF_KEY)).toBe("1")
    expect(isFullProofRequested()).toBe(true)

    signInEnded()
    expect(isFullProofRequested()).toBe(false)
  })
})

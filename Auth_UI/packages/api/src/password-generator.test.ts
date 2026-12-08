import { afterEach, describe, expect, it, vi } from "vitest"

import {
  GENERATED_PASSWORD_LENGTH,
  GENERATOR_ALPHABET,
  PASSWORD_LENGTH_CEILING,
  generatePassword,
} from "./password-generator"
import {
  FALLBACK_PASSWORD_POLICY,
  PASSWORD_CHARACTER_CLASSES,
  evaluatePassword,
  type PasswordPolicy,
} from "./password-policy"

const EVERYTHING: PasswordPolicy = {
  minimumLength: 8,
  requireUppercase: true,
  requireLowercase: true,
  requireDigit: true,
  requireSpecialCharacter: true,
}

const ALPHABET = Object.values(GENERATOR_ALPHABET).join("")

afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

/** Feeds `getRandomValues` these bytes first, then zeros. */
function feedBytes(bytes: number[]) {
  const queue = [...bytes]
  return vi
    .spyOn(globalThis.crypto, "getRandomValues")
    .mockImplementation(<T extends ArrayBufferView | null>(array: T): T => {
      const view = array as unknown as Uint8Array
      for (let index = 0; index < view.length; index += 1) {
        view[index] = queue.shift() ?? 0
      }
      return array
    })
}

describe("generatePassword", () => {
  it("is 20 characters, longer only when the policy asks for more", () => {
    expect(generatePassword()).toHaveLength(GENERATED_PASSWORD_LENGTH)
    expect(generatePassword(EVERYTHING)).toHaveLength(20)
    expect(generatePassword({ ...EVERYTHING, minimumLength: 32 })).toHaveLength(
      32
    )
    expect(
      generatePassword({ ...EVERYTHING, minimumLength: 500 })
    ).toHaveLength(PASSWORD_LENGTH_CEILING)
  })

  it("satisfies every rule the server can enable, whatever policy it was given", () => {
    for (const policy of [undefined, FALLBACK_PASSWORD_POLICY, EVERYTHING]) {
      for (let run = 0; run < 200; run += 1) {
        const rules = evaluatePassword(generatePassword(policy), {
          ...EVERYTHING,
          minimumLength: 20,
        })
        expect(rules.filter((rule) => !rule.met)).toEqual([])
      }
    }
  })

  it("draws only from the alphabet, and never twice the same password", () => {
    const seen = new Set<string>()
    for (let run = 0; run < 500; run += 1) {
      const password = generatePassword(EVERYTHING)
      expect(
        [...password].every((character) => ALPHABET.includes(character))
      ).toBe(true)
      seen.add(password)
    }
    expect(seen.size).toBe(500)
  })

  it("keeps each alphabet group inside the server class it stands for", () => {
    for (const [group, characters] of Object.entries(GENERATOR_ALPHABET)) {
      const serverClass = new RegExp(
        PASSWORD_CHARACTER_CLASSES[
          group as keyof typeof PASSWORD_CHARACTER_CLASSES
        ]
      )
      for (const character of characters) {
        expect(serverClass.test(character), `${character} in ${group}`).toBe(
          true
        )
      }
    }
    for (const confusable of "IlO01") {
      expect(ALPHABET).not.toContain(confusable)
    }
    expect(new Set(ALPHABET).size).toBe(ALPHABET.length)
  })

  it("carries at least 112 bits, the strength NIST SP 800-63B-4 §3.2.12 asks of random values", () => {
    expect(ALPHABET).toHaveLength(69)
    expect(
      GENERATED_PASSWORD_LENGTH * Math.log2(ALPHABET.length)
    ).toBeGreaterThan(112)
  })

  it("comes from the cryptographic source, not Math.random", () => {
    const random = vi.spyOn(globalThis.crypto, "getRandomValues")
    vi.spyOn(Math, "random").mockImplementation(() => {
      throw new Error("Math.random must not be used")
    })

    expect(generatePassword()).toHaveLength(20)
    expect(random).toHaveBeenCalled()
  })

  it("skips the bytes that would favour the first characters", () => {
    // 255 and 207 lie past the last whole multiple of 69 in a byte; taken
    // modulo 69 they would read as "2" and "A".
    feedBytes([255, 0, 207, 24, 48, 56])

    expect(generatePassword()).toBe("Aa2!AAAAAAAAAAAAAAAA")
  })

  it("throws, never returns a weaker password, when the source is broken", () => {
    feedBytes([])
    expect(() => generatePassword()).toThrow()

    vi.stubGlobal("crypto", undefined)
    expect(() => generatePassword()).toThrow(/cryptographic/)
  })
})

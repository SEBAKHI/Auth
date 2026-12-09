import {
  evaluatePassword,
  type PasswordPolicy,
} from "@authsystem/api/password-policy"

/**
 * The longest password any endpoint accepts, `PasswordLimits.MaxLength` in
 * `Auth/Auth.Domain/Constants/PasswordLimits.cs`. A policy minimum above it
 * cannot be saved, so a generated password never needs to be longer.
 */
export const PASSWORD_LENGTH_CEILING = 128

/**
 * How long a generated password is unless the policy asks for more.
 *
 * NIST SP 800-63B-4 §3.2.12 asks random values for at least 112 bits; 20
 * characters from the 69 below give about 122. Nineteen is the shortest that
 * clears 112, and 15, the length §3.1.1.2 sets for a single-factor password,
 * gives only 92.
 */
export const GENERATED_PASSWORD_LENGTH = 20

/**
 * The characters a generated password is drawn from: each of the server's four
 * classes, less the ones a person confuses when reading a password aloud or
 * copying it by hand (I and l, O and 0, 1). Every one sits inside its class in
 * PASSWORD_CHARACTER_CLASSES, the mirror of `PasswordValidator.cs`, so a
 * generated password ticks the same boxes the server checks.
 */
export const GENERATOR_ALPHABET = {
  uppercase: "ABCDEFGHJKLMNPQRSTUVWXYZ",
  lowercase: "abcdefghijkmnpqrstuvwxyz",
  digit: "23456789",
  special: "!@#$%^&*-_=+?",
} as const

const ALPHABET = Object.values(GENERATOR_ALPHABET).join("")

/**
 * A random byte is used only below the largest multiple of the alphabet's size
 * that fits in a byte (207 for 69). Taking `byte % 69` from every byte would
 * make the first 49 characters more likely than the other 20.
 */
const UNBIASED_BYTE_LIMIT = 256 - (256 % ALPHABET.length)

/**
 * All four classes, whatever the live policy enables: a password that has all
 * of them meets every class and length rule the server can be configured to,
 * and costs nothing under a policy that requires none (NIST forbids imposing
 * them on a person, not a generator containing them). The server may still
 * refuse one that happens to contain a common word it blocks (about 2 in 10
 * million draws); pressing Generate again gives another.
 */
const EVERY_CLASS = {
  requireUppercase: true,
  requireLowercase: true,
  requireDigit: true,
  requireSpecialCharacter: true,
} as const

/** Draws past this many show a broken random source, never bad luck (0.1^100). */
const MAX_ATTEMPTS = 100

function randomCharacters(source: Crypto, count: number): string {
  const characters: string[] = []
  const bytes = new Uint8Array(64)
  while (characters.length < count) {
    source.getRandomValues(bytes)
    for (const byte of bytes) {
      if (byte >= UNBIASED_BYTE_LIMIT) continue
      characters.push(ALPHABET.charAt(byte % ALPHABET.length))
      if (characters.length === count) break
    }
  }
  return characters.join("")
}

/**
 * A random password for a person to use: the server assigns nothing, so this
 * is the "assigned randomly" of NIST SP 800-63B-4 §3.1.1.1, and the server
 * judges it like any typed password.
 *
 * The only source is the browser's cryptographic generator. Without one it
 * throws rather than fall back to anything predictable: a weak generator would
 * weaken every account created with it, silently.
 *
 * `policy` only lengthens the result past {@link GENERATED_PASSWORD_LENGTH}
 * when its minimum is higher; it may be undefined while the policy loads.
 */
export function generatePassword(policy?: PasswordPolicy): string {
  const source = globalThis.crypto
  if (typeof source?.getRandomValues !== "function") {
    throw new Error("No cryptographic random source to generate a password.")
  }

  const length = Math.min(
    PASSWORD_LENGTH_CEILING,
    Math.max(GENERATED_PASSWORD_LENGTH, policy?.minimumLength ?? 0)
  )
  const rules = { ...EVERY_CLASS, minimumLength: length }

  for (let attempt = 0; attempt < MAX_ATTEMPTS; attempt += 1) {
    const candidate = randomCharacters(source, length)
    if (evaluatePassword(candidate, rules).every((rule) => rule.met)) {
      return candidate
    }
  }
  throw new Error("The random source never produced every character class.")
}

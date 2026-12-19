import { afterEach, describe, expect, it } from "vitest"

import { applyLanguage } from "@authsystem/i18n"

import { passkeyFailureMessage, withRetryAfter } from "./passkey-errors"

/**
 * OI-329 F7: the wait a 429 asked for, in the language's own plural forms. The
 * Argon2id gate answers `Retry-After: 1`, so "Try again in 1 seconds" was the
 * sentence people met most. Deliberate break, verified red: the wait passed as
 * `seconds`, not `count`, so no plural form is chosen.
 */
function refusedFor(seconds: number): unknown {
  const response = new Response(null, { status: 429, headers: { "Retry-After": String(seconds) } })
  return withRetryAfter({ status: 429, code: "Http.RateLimited" }, response)
}

describe("the wait of a refused passkey request", () => {
  afterEach(async () => {
    await applyLanguage("en")
  })

  it.each([
    [1, "Too many attempts. Try again in 1 second."],
    [2, "Too many attempts. Try again in 2 seconds."],
    [30, "Too many attempts. Try again in 30 seconds."],
  ])("reads %i second(s) in English", async (seconds, sentence) => {
    await applyLanguage("en")
    expect(passkeyFailureMessage(refusedFor(seconds))).toBe(sentence)
  })

  it.each([
    [1, "Trop de tentatives. Réessayez dans 1 seconde."],
    [2, "Trop de tentatives. Réessayez dans 2 secondes."],
  ])("reads %i second(s) in French", async (seconds, sentence) => {
    await applyLanguage("fr")
    expect(passkeyFailureMessage(refusedFor(seconds))).toBe(sentence)
  })

  it.each([
    [1, "محاولات كثيرة جدًا. حاول مجددًا بعد ثانية واحدة."],
    [2, "محاولات كثيرة جدًا. حاول مجددًا بعد ثانيتين."],
    [3, "محاولات كثيرة جدًا. حاول مجددًا بعد 3 ثوانٍ."],
    [11, "محاولات كثيرة جدًا. حاول مجددًا بعد 11 ثانية."],
    [100, "محاولات كثيرة جدًا. حاول مجددًا بعد 100 ثانية."],
  ])("reads %i second(s) in Arabic, each in its own form", async (seconds, sentence) => {
    await applyLanguage("ar")
    expect(passkeyFailureMessage(refusedFor(seconds))).toBe(sentence)
  })
})

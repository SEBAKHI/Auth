import AxeBuilder from "@axe-core/playwright"
import { expect, test, type Page } from "@playwright/test"

import { ar } from "../../packages/i18n/src/locales/ar"
import { en } from "../../packages/i18n/src/locales/en"
import { WCAG_TAGS, actionable, describeViolations } from "./axe-known-gaps"
import { expectWholeOnScreen } from "./layout-overflow"
import { fulfillJson, installAuthenticatedApi } from "./mock-authenticated-api"

/**
 * OI-184: "You have been signed out." is the server's word. The menu opens the
 * sign-in page at once, and until the server confirmed the sign-out that page says
 * that it is not finished; the message comes when it is, with nothing pressed.
 */

const SIGN_OUT_PATHS = ["/api/v1/auth/logout", "/api/v1/auth/logout/cookie"]

async function signOutUnanswered(
  page: Page,
  language: "en" | "ar",
  words: typeof ar
) {
  const server = { up: false, asked: 0 }
  // The page's own turns, without waiting for them.
  await page.clock.install()
  await page.addInitScript(
    (value) => localStorage.setItem("auth.language", value),
    language
  )
  await installAuthenticatedApi(
    page,
    [],
    async (route, url) => {
      if (!SIGN_OUT_PATHS.includes(url.pathname.toLowerCase())) return false
      server.asked += 1
      if (server.up) await fulfillJson(route, { ended: true })
      else await fulfillJson(route, { code: "Http.Unavailable" }, 503)
      return true
    },
    { cookieSession: true, preferredLanguage: language }
  )
  await page.goto("/my-applications")
  await page.getByRole("button", { name: "Isolated Operator" }).click()
  await page.getByRole("menuitem", { name: words.common.signOut }).click()
  await expect(page).toHaveURL(/\/login(\?|$)/)
  return server
}

for (const width of [1440, 390]) {
  for (const [language, words] of [
    ["en", en],
    ["ar", ar],
  ] as const) {
    test(`a sign-out the server has not confirmed is said on the sign-in page until it is, at ${width} in ${language}`, async ({
      page,
    }) => {
      await page.setViewportSize({ width, height: 844 })
      const server = await signOutUnanswered(page, language, words)

      const note = page.getByTestId("sign-out-unfinished-note")
      const signedOut = page.getByText(words.auth.signedOut)
      await expect(note).toBeVisible()
      await expect(signedOut).toHaveCount(0)
      // The page is ready for the next person all the same.
      await expect(page.getByLabel(words.auth.email)).toBeVisible()
      await expectWholeOnScreen(
        page,
        [
          note,
          note.getByText(words.auth.signOutUnfinishedTitle),
          note.getByText(words.auth.signOutUnfinishedBody),
        ],
        `${language} at ${width}px`
      )
      const results = await new AxeBuilder({ page })
        .withTags(WCAG_TAGS)
        .analyze()
      expect(actionable(results), describeViolations(results)).toEqual([])

      const asked = server.asked
      server.up = true
      await page.clock.fastForward(15_000)

      await expect(signedOut).toBeVisible()
      await expect(note).toHaveCount(0)
      expect(server.asked).toBe(asked + 1)
    })
  }
}

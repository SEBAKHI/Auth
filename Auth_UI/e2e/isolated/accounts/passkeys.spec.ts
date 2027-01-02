import AxeBuilder from "@axe-core/playwright"
import { expect, test, type Page } from "@playwright/test"

import { WCAG_TAGS, actionable, describeViolations } from "../axe-known-gaps"
import { fulfillJson, installAnonymousApi } from "./mock-anonymous-api"

/**
 * S20 PR C on the accounts app, the page relying parties send people to, as
 * OI-280 PR A changed it: no passkey button for every visitor while passkeys
 * run (D-S20-11) — the address first, and the passkey screen for an address that
 * has one (scanned below, and walked by the console's accessibility spec and the
 * harness) — nothing
 * while their options answer 404 (as shipped), and the recovery page's passkey
 * choice. The browser part of the ceremony is the harness's
 * (`e2e/harness/s20-passkeys.spec.ts`); here, what a stranger sees, in both
 * themes and both directions.
 *
 * Deliberate break, verified red: the button for every visitor brought back.
 */

const OPTIONS_PATH = "/api/v1/auth/passkeys/assertion/options"
const LOOKUP_PATH = "/api/v1/auth/passkeys/lookup"

const PASSKEY_OPTIONS = {
  options: {
    challenge: "c2lnbi1pbi1jaGFsbGVuZ2U",
    rpId: "localhost",
    allowCredentials: [],
    userVerification: "required",
    timeout: 300_000,
  },
  expiresAt: "2099-01-01T00:00:00Z",
}

async function install(
  page: Page,
  { passkeys, theme = "light", language = "en", primaryMethod = "password" }:
    { passkeys: boolean; theme?: "light" | "dark"; language?: string; primaryMethod?: "password" | "code" }
) {
  await page.addInitScript(
    ([themeValue, languageValue]) => {
      localStorage.setItem("theme", themeValue)
      localStorage.setItem("auth.language", languageValue)
    },
    [theme, language] as const
  )
  await installAnonymousApi(
    page,
    async (route, url) => {
      const path = url.pathname.toLowerCase()
      if (path === OPTIONS_PATH) {
        if (passkeys) await fulfillJson(route, PASSKEY_OPTIONS)
        else await fulfillJson(route, { title: "Not Found" }, 404)
        return true
      }
      if (path === LOOKUP_PATH) {
        // Every address has one here: the passkey screen is what a holder meets.
        if (passkeys) await fulfillJson(route, { passkey: true })
        else await fulfillJson(route, { title: "Not Found" }, 404)
        return true
      }
      if (path === "/api/v1/auth/email-code/start") {
        await fulfillJson(route, { pendingId: "p", maskedEmail: "h***@example.com", expiresAt: "2099-01-01T00:00:00Z" })
        return true
      }
      return false
    },
    // OI-280: the deployment's hint, as the API sends it while passkeys run, with
    // the code offered and the password first, so the passkey screen's list holds
    // both other ways.
    {
      branding: passkeys
        ? { passkeySignInOffered: true, codeSignInOffered: true, primaryMethod }
        : undefined,
    }
  )
}

/**
 * This browser last signed the holder in with its passkey, and starts it with it
 * (OI-358); the device's window closes at once, as the person would close it.
 */
async function passkeyWorkedHere(page: Page) {
  await page.addInitScript(() => {
    localStorage.setItem(
      "auth.signIn.accounts",
      JSON.stringify([{ id: "holder", email: "holder@example.com", name: null, ways: ["passkey"] }])
    )
    navigator.credentials.get = () =>
      Promise.reject(Object.assign(new Error("cancelled"), { name: "NotAllowedError" }))
  })
}

test("the sign-in page shows no passkey control while passkeys do not run", async ({ page }) => {
  await install(page, { passkeys: false })
  const answered = page.waitForResponse((response) => response.url().endsWith(OPTIONS_PATH))

  await page.goto("/login")
  await answered

  await expect(page.getByRole("button", { name: "Sign in", exact: true })).toBeVisible()
  await expect(page.getByTestId("passkey-sign-in")).toHaveCount(0)
  await expect(page.getByLabel("Email")).toHaveAttribute("autocomplete", "username")
})

test("the sign-in page shows no passkey button to every visitor while passkeys run: the address first", async ({
  page,
}) => {
  await install(page, { passkeys: true })
  const answered = page.waitForResponse((response) =>
    response.url().endsWith(OPTIONS_PATH)
  )

  await page.goto("/login")
  await answered
  // Ready: the options answered 200 and the passkey helper came, so the address
  // field offers the passkeys. A passkey button for every visitor would be on the
  // screen by now (the same render), so the absence checks below can fail.
  await expect(page.getByLabel("Email")).toHaveAttribute(
    "autocomplete",
    "username webauthn"
  )

  // The address and "Continue", the password on the next step (D-S20-11, T-A5).
  await expect(
    page.getByRole("button", { name: "Continue", exact: true })
  ).toBeVisible()
  await expect(page.getByLabel("Password")).toHaveCount(0)
  await expect(page.getByTestId("passkey-sign-in")).toHaveCount(0)
  await expect(page.getByRole("button", { name: /passkey/i })).toHaveCount(0)
})

// A browser takes the focus from a disabled button; jsdom does not. Deliberate break, verified red: the button does not take it back.
for (const method of ["password", "code"] as const) {
  test(`a closed window gives the focus back to the passkey button of the ${method} step`, async ({ page }) => {
    await install(page, { passkeys: true, primaryMethod: method })
    // Open long enough for the browser to drop the focus, as a real window is.
    await page.addInitScript(() => {
      navigator.credentials.get = (request) =>
        new Promise((_, reject) => {
          if (request?.mediation === "conditional") return
          setTimeout(() => {
            document.body.dataset.focusLost = String(document.activeElement === document.body)
            reject(Object.assign(new Error("cancelled"), { name: "NotAllowedError" }))
          }, 500)
        })
    })
    await page.goto("/login")
    await page.getByLabel("Email").fill("holder@example.com")
    await page.getByRole("button", { name: /^Continue( with email)?$/ }).click()

    const passkey = page.getByRole("button", { name: "Sign in with a passkey" })
    await passkey.click()
    await expect(page.locator("body")).toHaveAttribute("data-focus-lost", "true")
    await expect(passkey).toBeEnabled()
    await expect(passkey).toBeFocused()
  })
}

test("the recovery page offers to cancel the deletion with a passkey while passkeys run", async ({ page }) => {
  await install(page, { passkeys: true })

  await page.goto("/account-recovery")

  await expect(
    page.getByTestId("passkey-sign-in").getByRole("button", { name: /cancel the deletion with your passkey/i })
  ).toBeEnabled()
})

for (const theme of ["light", "dark"] as const) {
  for (const language of ["en", "ar"] as const) {
    // REVIEW 159 F7: the first screen as passkeys shape it, then a holder's passkey
    // screen and its open list, as the console's accessibility spec scans them.
    // Deliberate break, verified red: the list's password item left without its
    // words (axe: a button with no name).
    test(`the sign-in page with passkeys, and its passkey screen with the other ways, pass WCAG AA in ${theme} ${language}`, async ({
      page,
    }) => {
      await install(page, { passkeys: true, theme, language })
      await passkeyWorkedHere(page)
      // The first screen's shape comes with the branding answer. Before it the
      // page is the one-screen form, where Enter would submit an empty password
      // and nothing would ask about the address.
      const branded = page.waitForResponse((response) =>
        new URL(response.url()).pathname.toLowerCase().endsWith("/platform/branding")
      )
      const answered = page.waitForResponse((response) =>
        response.url().endsWith(OPTIONS_PATH)
      )
      await page.goto("/login")
      await branded
      await answered
      await page.getByTestId("use-another-account").click()
      // Ready: the address field offers the passkeys, and the page asks for the
      // address first, with no password field ("Continue", in either language).
      const address = page.getByRole("textbox").first()
      await expect(address).toHaveAttribute("autocomplete", "username webauthn")
      await expect(page.locator('input[type="password"]')).toHaveCount(0)

      const first = await new AxeBuilder({ page }).withTags(WCAG_TAGS).analyze()
      expect(actionable(first), describeViolations(first)).toEqual([])

      await address.fill("holder@example.com")
      // "Continue": the form's own submit.
      await address.press("Enter")
      const passkey = page.getByTestId("passkey-sign-in").getByRole("button")
      await expect(passkey).toBeEnabled()
      await expect(passkey).toBeFocused()

      await expect(page.getByTestId("other-ways")).toBeVisible()
      await expect(page.getByTestId("other-ways").getByRole("button")).toHaveCount(2)

      const list = await new AxeBuilder({ page }).withTags(WCAG_TAGS).analyze()
      expect(actionable(list), describeViolations(list)).toEqual([])
    })

    test(`the recovery page with its passkey choice passes WCAG AA in ${theme} ${language}`, async ({ page }) => {
      await install(page, { passkeys: true, theme, language })
      await page.goto("/account-recovery")
      await expect(page.getByTestId("passkey-sign-in").getByRole("button")).toBeEnabled()

      const results = await new AxeBuilder({ page }).withTags(WCAG_TAGS).analyze()

      expect(actionable(results), describeViolations(results)).toEqual([])
    })
  }
}

// REVIEW 185 F3: a right password refused because the account signs in with its
// passkey alone leaves the only-way screen, whose hint makes no promise a phone
// without a passkey for this account cannot keep, and which offers no refused way.
test("a refused password leaves the only-way screen, whose hint asks for a passkey on the phone or key", async ({
  page,
}) => {
  // The person cancels the device's window, as on a computer without the passkey.
  await passkeyWorkedHere(page)
  await installAnonymousApi(
    page,
    async (route, url) => {
      const path = url.pathname.toLowerCase()
      if (path === OPTIONS_PATH) {
        await fulfillJson(route, PASSKEY_OPTIONS)
        return true
      }
      if (path === LOOKUP_PATH) {
        await fulfillJson(route, { passkey: true })
        return true
      }
      if (path === "/api/v1/auth/login") {
        await route.fulfill({
          status: 403,
          contentType: "application/problem+json",
          body: JSON.stringify({
            status: 403,
            title: "Forbidden",
            code: "Auth.PasskeyRequired",
            detail: "This account signs in with its passkey. Use your passkey to continue.",
          }),
        })
        return true
      }
      return false
    },
    { branding: { passkeySignInOffered: true, codeSignInOffered: true, primaryMethod: "password" } }
  )
  const answered = page.waitForResponse((response) => response.url().endsWith(OPTIONS_PATH))
  await page.goto("/login")
  await answered
  await page.locator("[data-account=holder]").click()
  await page.getByRole("button", { name: "Sign in with a password instead" }).click()
  await page.getByLabel("Password").fill("correct-password")
  await page.getByRole("button", { name: "Sign in", exact: true }).click()

  const note = page.getByTestId("passkey-required-note")
  await expect(note).toContainText("This account signs in with its passkey.")
  await expect(note).toContainText(
    "if your phone or a security key holds a passkey for this account, choose it in the window your device opens"
  )
  await expect(page.getByTestId("try-another-way")).toHaveCount(0)
  await expect(page.getByTestId("other-ways")).toHaveCount(0)
  await expect(page.getByTestId("passkey-sign-in").getByRole("button")).toBeEnabled()
})

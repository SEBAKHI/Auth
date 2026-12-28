import { expect, test, type Page } from "@playwright/test"

import { fulfillJson, installAnonymousApi, type SeenRequest } from "./mock-anonymous-api"

/**
 * ADR 0010 on the built accounts app, on a phone's screen: a phone app's
 * request (`sign_in_only=true`) finds no way to an account and no provider,
 * after a wrong address, after «forgot password» and back, and after a reload of
 * the second step, whose address holds neither the request nor the word.
 */

test.use({ viewport: { width: 390, height: 844 }, isMobile: true, hasTouch: true })

const REQUEST = `?client_id=shop&auth_request=${"a".repeat(64)}`
const ARRIVAL = `${REQUEST}&sign_in_only=true`
const inFiveMinutes = () => new Date(Date.now() + 5 * 60_000).toISOString()

async function installApi(page: Page): Promise<SeenRequest[]> {
  const seen: SeenRequest[] = []
  await installAnonymousApi(
    page,
    async (route, url) => {
      switch (url.pathname.toLowerCase()) {
        case "/api/v1/auth/email-code/start":
          await fulfillJson(route, { pendingId: "pending-1", maskedEmail: "n***@one.example", expiresAt: inFiveMinutes() })
          return true
        case "/api/v1/auth/email-code/verify":
          await fulfillJson(route, { step: "completeAccount", passwordRequired: false, nameRequired: false })
          return true
        case "/api/v1/auth/login":
          await fulfillJson(route, {
            token: null,
            user: null,
            requiresTwoFactor: true,
            twoFactorChallengeToken: "challenge-1",
            twoFactorMethods: ["totp", "recovery"],
          })
          return true
        default:
          return false
      }
    },
    {
      seen,
      branding: {
        staySignedInOffered: false,
        codeSignInOffered: true,
        passkeySignInOffered: false,
        primaryMethod: "code",
        selfRegistrationOpen: true,
        passwordAtSignUp: false,
        nameAtSignUp: false,
      },
    }
  )
  return seen
}

const heading = (page: Page, name: string) => page.getByRole("heading", { level: 1, name, exact: true })
const signUpLinks = (page: Page) => page.locator('a[href^="/register"]')

test("an address without an account is told so and nothing is created", async ({ page }) => {
  const seen = await installApi(page)
  await page.goto(`/login${ARRIVAL}`)
  await expect(heading(page, "Sign in")).toBeVisible()
  await expect(signUpLinks(page)).toHaveCount(0)

  await page.getByRole("textbox", { name: "Email" }).fill("nobody@one.example")
  await page.getByRole("button", { name: "Continue with email" }).click()
  await expect(heading(page, "Check your email")).toBeVisible()
  await page.locator("input").first().pressSequentially("123456")

  await expect(heading(page, "No account with this address")).toBeVisible()
  await expect(page.getByTestId("no-account-here")).toContainText("nobody@one.example")
  expect(seen.map((request) => request.path)).toEqual([
    "/api/v1/auth/email-code/start",
    "/api/v1/auth/email-code/verify",
  ])

  await page.getByRole("button", { name: "Use a different email address" }).click()
  await expect(heading(page, "Sign in")).toBeVisible()
})

test("the word survives «forgot password» and a reload of the second step", async ({ page }) => {
  await installApi(page)
  await page.goto(`/login${ARRIVAL}`)
  await page.getByRole("button", { name: "Sign in with a password instead" }).click()
  await page.getByRole("link", { name: "Forgot password?" }).click()
  await expect(heading(page, "Reset your password")).toBeVisible()
  await page.reload()
  await page.getByRole("link", { name: "Back to sign in" }).click()
  await expect(page).toHaveURL(new RegExp("/login\\" + ARRIVAL + "$"))
  await expect(heading(page, "Sign in")).toBeVisible()

  await page.getByRole("button", { name: "Sign in with a password instead" }).click()
  await expect(signUpLinks(page)).toHaveCount(0)
  await page.getByRole("textbox", { name: "Email" }).fill("jane@one.example")
  await page.getByLabel("Password", { exact: true }).fill("Given-by-hand-7!")
  await page.getByRole("button", { name: "Sign in", exact: true }).click()
  await expect(page).toHaveURL(/\/two-factor$/)
  await expect(signUpLinks(page)).toHaveCount(0)

  await page.reload()
  await expect(page).toHaveURL(/\/two-factor$/)
  await expect(signUpLinks(page)).toHaveCount(0)
  await page.locator('a[href^="/login"]').first().click()
  await expect(page).toHaveURL(new RegExp("/login\\" + ARRIVAL + "$"))
  await expect(heading(page, "Sign in")).toBeVisible()
})

test("the same address without the word offers the account, as before", async ({ page }) => {
  await installApi(page)
  await page.goto(`/login${REQUEST}`)
  await expect(heading(page, "Sign in or create an account")).toBeVisible()

  await page.getByRole("button", { name: "Sign in with a password instead" }).click()

  await expect(signUpLinks(page)).toHaveCount(1)
})

import { expect, test, type Page } from "@playwright/test"

import {
  fulfillJson,
  installAnonymousApi,
  loginResponse,
  type SeenRequest,
} from "./mock-anonymous-api"

/**
 * OI-318 on the built accounts app: an account that owes a new password signs
 * in, is asked for that password on one page with two fields, and only then has
 * a session. The page stands between the sign-in and wherever it was going.
 */

const person = (id: string, email: string, firstName: string) => ({
  id: `${id}${id}${id}${id}${id}${id}${id}${id}-0000-0000-0000-000000000000`,
  email,
  firstName,
  lastName: "Example",
  preferredLanguage: "en",
  timeZone: "UTC",
  roles: [],
  permissions: [],
})
const ADA = person("a", "ada@example.test", "Ada")
const GRACE = person("b", "grace@example.test", "Grace")

const TICKET = "held-sign-in-ticket"
const PAGE = /\/force-password-change$/

/** Ada owes a new password; Grace does not. */
async function installApi(page: Page): Promise<SeenRequest[]> {
  const seen: SeenRequest[] = []
  let signedIn = ADA
  await installAnonymousApi(
    page,
    async (route, url, body) => {
      const path = url.pathname.toLowerCase()
      if (path === "/api/v1/auth/login") {
        if ((body as { email: string }).email === ADA.email) {
          await fulfillJson(route, {
            token: null,
            user: null,
            requiresPasswordChange: true,
            passwordChangeTicket: TICKET,
          })
          return true
        }
        signedIn = GRACE
        await fulfillJson(route, loginResponse(GRACE))
        return true
      }
      if (path === "/api/v1/auth/change-password/sign-in") {
        signedIn = ADA
        await fulfillJson(route, loginResponse(ADA))
        return true
      }
      if (path === "/api/v1/auth/me" || path === "/api/v1/users/me") {
        await ((await route.request().headerValue("authorization"))
          ? fulfillJson(route, signedIn)
          : fulfillJson(route, { status: 401, code: "Http.Unauthorized" }, 401))
        return true
      }
      if (path === "/api/v1/users/me/applications") {
        await fulfillJson(route, [])
        return true
      }
      return false
    },
    { seen }
  )
  return seen
}

async function signInAs(page: Page, email: string) {
  await page.getByRole("textbox", { name: "Email" }).fill(email)
  await page.getByLabel("Password", { exact: true }).fill("Given-by-hand-7!")
  await page.getByRole("button", { name: "Sign in", exact: true }).click()
}

const newPassword = (page: Page) =>
  page.getByLabel("New password", { exact: true })

/**
 * What the browser stores for this site, and the address it shows. The history entry is not here:
 * that is where the ticket stands, so that a refresh keeps the page.
 */
function kept(page: Page): Promise<string> {
  return page.evaluate(() =>
    JSON.stringify([
      { ...window.localStorage },
      { ...window.sessionStorage },
      document.cookie,
      window.location.href,
    ])
  )
}

test("a held sign-in opens the page, a refresh keeps it, and the new password goes on to where the sign-in was going", async ({
  page,
}) => {
  const seen = await installApi(page)
  // The page's own file is still on its way when the answer lands.
  let release = () => {}
  const held = new Promise<void>((resolve) => {
    release = resolve
  })
  let asked = false
  await page.route("**/assets/force-password-change-*.js", async (route) => {
    asked = true
    await held
    await route.continue()
  })

  await page.goto("/profile")
  await expect(page).toHaveURL(/\/login$/)
  expect(asked, "the page's file is not loaded with the sign-in page").toBe(
    false
  )
  await signInAs(page, ADA.email)
  await expect.poll(() => asked).toBe(true)
  release()

  await expect(page).toHaveURL(PAGE)
  await expect(newPassword(page)).toBeVisible()
  await expect(page.locator("form input")).toHaveCount(2)

  await page.reload()
  await expect(newPassword(page)).toBeVisible()
  const before = await kept(page)
  expect(before).not.toContain("auth.refreshToken")
  expect(before).not.toContain(TICKET)
  expect(before).not.toContain(ADA.email)

  // One press fills both fields, with a password on screen that meets the rules.
  await page.getByRole("button", { name: "Generate a password" }).click()
  await expect(newPassword(page)).toHaveAttribute("type", "text")
  const generated = await newPassword(page).inputValue()
  expect(generated).toHaveLength(20)
  await expect(page.getByLabel("Confirm password")).toHaveValue(generated)
  await page.getByRole("button", { name: "Change password" }).click()

  await expect(page).toHaveURL(/\/profile$/)
  expect(seen.map((request) => request.path)).toEqual([
    "/api/v1/auth/login",
    "/api/v1/auth/change-password/sign-in",
  ])
  expect(seen[1].body).toEqual({
    ticket: TICKET,
    newPassword: generated,
    confirmNewPassword: generated,
  })
  // The session starts here, not before.
  expect(await kept(page)).toContain("auth.refreshToken")
})

test("a typed address leads to the sign-in page", async ({ page }) => {
  await installApi(page)

  await page.goto("/force-password-change")

  await expect(page).toHaveURL(/\/login$/)
  await expect(page.getByRole("textbox", { name: "Email" })).toBeVisible()
})

test("after Back to sign in, another person lands on their own page", async ({
  page,
}) => {
  const seen = await installApi(page)
  await page.goto("/profile")
  await expect(page).toHaveURL(/\/login$/)
  await signInAs(page, ADA.email)
  await expect(page).toHaveURL(PAGE)

  await page.getByRole("link", { name: "Back to sign in" }).click()
  await expect(page).toHaveURL(/\/login$/)
  await signInAs(page, GRACE.email)

  await expect(
    page.getByRole("heading", { level: 1, name: "My applications" })
  ).toBeVisible()
  await expect(page).toHaveURL((url) => url.pathname === "/")
  expect(seen.map((request) => request.path)).toEqual([
    "/api/v1/auth/login",
    "/api/v1/auth/login",
  ])
})

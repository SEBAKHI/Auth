import { expect, test, type Page } from "@playwright/test"

import { ar } from "../../../packages/i18n/src/locales/ar"
import { fulfillJson, installAnonymousApi, loginResponse } from "./mock-anonymous-api"

/**
 * OI-353 part B on the built accounts app: the browser tab carries the name and the icon of the
 * application whose page it is, and the platform's on every other page (G9), its logo of the
 * current mode standing in for a missing icon (G10), and no other name first (G11).
 *
 * Every state the tab is given is recorded from the first parse on, so a name written for one
 * moment is seen too. Arabic, in both modes: the tab holds no words of the page's language.
 */

const API = "https://auth.example.com"
const HANDLE = "0123456789abcdef".repeat(4)
const SIGN_IN = `/login?client_id=crm&auth_request=${HANDLE}`
const signedOut = (clientId: string) => `/signed-out?client_id=${clientId}`

const PLATFORM = { name: "AuthSystem", icon: `${API}/uploads/images/acme-tab.webp` }
/** What the HTML itself says, until the page knows whose it is. */
const OPENED = { name: "Accounts", icon: `${API}/uploads/images/platform-favicon.png` }
const CRM = { name: "CRM", icon: `${API}/uploads/images/crm-tab.webp` }
/** Two logos and no icon of its own. */
const DESK = { light: `${API}/uploads/images/desk-light.webp`, dark: `${API}/uploads/images/desk-dark.webp` }

type Tab = { name: string; icon: string }

const person = {
  id: "99999999-9999-9999-9999-999999999999",
  email: "person@example.test",
  firstName: "Jane",
  lastName: "Doe",
  preferredLanguage: "ar",
  timeZone: "UTC",
  roles: [],
  permissions: [],
}

/** `held`: the applications whose answer waits for `release`. */
async function open(page: Page, scheme: "light" | "dark") {
  let release!: () => void
  const waiting = new Promise<void>((resolve) => (release = resolve))
  const answers = { held: new Set<string>(), release, secondFactor: false }

  await page.emulateMedia({ colorScheme: scheme })
  await page.addInitScript(() => {
    localStorage.setItem("auth.language", "ar")
    const states: { name: string; icon: string }[] = []
    Object.assign(window, { __tab: states })
    new MutationObserver(() => {
      const icon = document.querySelector<HTMLLinkElement>("link[rel=icon]")?.href
      if (!icon || !document.title) return
      const last = states.at(-1)
      if (last?.name !== document.title || last.icon !== icon) states.push({ name: document.title, icon })
    }).observe(document, { childList: true, subtree: true, characterData: true, attributes: true })
  })
  await installAnonymousApi(
    page,
    async (route, url) => {
      const path = url.pathname.toLowerCase()
      const clientId = /^\/api\/v1\/applications\/([^/]+)\/public-branding$/.exec(path)?.[1]
      if (clientId) {
        if (answers.held.has(clientId)) await waiting
        if (clientId === "crm") await fulfillJson(route, { name: CRM.name, faviconUrl: CRM.icon, logoUrl: DESK.light })
        else if (clientId === "desk") await fulfillJson(route, { name: "Desk", logoUrl: DESK.light, logoUrlDark: DESK.dark })
        else await fulfillJson(route, { title: "Not Found", code: "Application.NotFound" }, 404)
        return true
      }
      if (path === "/api/v1/auth/login") {
        await fulfillJson(
          route,
          answers.secondFactor
            ? { twoFactorChallengeToken: "isolated-challenge" }
            : loginResponse(person)
        )
        return true
      }
      if (path === "/api/v1/auth/me" || path === "/api/v1/users/me") {
        const bearer = await route.request().headerValue("authorization")
        await (bearer ? fulfillJson(route, person) : fulfillJson(route, { status: 401, code: "Http.Unauthorized" }, 401))
        return true
      }
      if (path === "/api/v1/users/me/applications") {
        await fulfillJson(route, [])
        return true
      }
      return false
    },
    { branding: { faviconUrl: PLATFORM.icon } }
  )
  return answers
}

const tab = (page: Page) =>
  page.evaluate(() => ({ name: document.title, icon: document.querySelector<HTMLLinkElement>("link[rel=icon]")!.href }))
const shows = (page: Page, expected: Tab) => expect.poll(() => tab(page)).toEqual(expected)
/** Every state since this document was opened. */
const states = (page: Page) => page.evaluate(() => (window as unknown as { __tab: Tab[] }).__tab)

async function signIn(page: Page) {
  await page.getByLabel(ar.auth.email, { exact: true }).fill(person.email)
  await page.getByLabel(ar.auth.password, { exact: true }).fill("Passw0rd!")
  await page.getByRole("button", { name: ar.auth.signIn, exact: true }).click()
}

for (const scheme of ["light", "dark"] as const) {
  test.describe(`Arabic, ${scheme}`, () => {
    test("the tab is the application's through sign-in, a reload of the second step too, and nothing else is written first", async ({
      page,
    }) => {
      const answers = await open(page, scheme)
      answers.secondFactor = true
      await page.goto(SIGN_IN)
      await shows(page, CRM)

      await signIn(page)
      await page.waitForURL("**/two-factor")
      await expect(page.getByRole("heading", { level: 1 })).toBeVisible()
      await shows(page, CRM)
      expect(await states(page)).toEqual([OPENED, CRM])

      // The step's address names nobody: the request is in the history entry.
      await page.reload()
      await shows(page, CRM)
      expect(await states(page)).toEqual([OPENED, CRM])
    })

    test("one document: an application's page, the platform's sign-in, the account's own pages, and back", async ({ page }) => {
      await open(page, scheme)
      await page.goto(signedOut("crm"))
      await shows(page, CRM)

      await page.getByRole("link", { name: ar.auth.backToSignIn }).click()
      await page.waitForURL("**/login")
      await shows(page, PLATFORM)
      await signIn(page)
      await page.waitForURL((url) => url.pathname === "/")
      await expect(page.getByRole("heading", { level: 1 })).toBeVisible()
      await shows(page, PLATFORM)

      await page.evaluate(() => history.back())
      await page.waitForURL("**/signed-out**")
      await shows(page, CRM)
      const written = (await states(page)).map((state) => state.name)
      expect(written.filter((name) => name !== OPENED.name)).toEqual(["CRM", "AuthSystem", "CRM"])
    })

    test("one document: the next application's page, whose answer is late, never carries the last one's name or icon", async ({
      page,
    }) => {
      const answers = await open(page, scheme)
      answers.held.add("desk")
      await page.goto(signedOut("crm"))
      await shows(page, CRM)

      const asked = page.waitForRequest((request) => request.url().includes("/desk/public-branding"))
      await page.evaluate((path) => {
        history.pushState({ idx: 1, key: "next", usr: null }, "", path)
        dispatchEvent(new PopStateEvent("popstate", { state: history.state }))
      }, signedOut("desk"))
      await asked
      await shows(page, OPENED)

      answers.release()
      await shows(page, { name: "Desk", icon: DESK[scheme] })
      expect(await states(page)).toEqual([OPENED, CRM, OPENED, { name: "Desk", icon: DESK[scheme] }])
    })

    test("the logo that stands in for the icon follows a change of mode", async ({ page }) => {
      await open(page, scheme)
      await page.goto(signedOut("desk"))
      await shows(page, { name: "Desk", icon: DESK[scheme] })

      const other = scheme === "light" ? "dark" : "light"
      await page.emulateMedia({ colorScheme: other })
      await shows(page, { name: "Desk", icon: DESK[other] })
      // Uploads are WebP, and the HTML's link says PNG.
      await expect(page.locator("link[rel=icon]")).not.toHaveAttribute("type")
    })

    test("the tab is the platform's on a page of an application that is unknown or switched off, and on one that names none", async ({
      page,
    }) => {
      await open(page, scheme)
      for (const path of [signedOut("gone"), "/login"]) {
        await page.goto(path)
        await shows(page, PLATFORM)
        expect(await states(page), path).toEqual([OPENED, PLATFORM])
      }
    })
  })
}

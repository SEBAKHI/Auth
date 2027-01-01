import { expect, test, type Page } from "@playwright/test"

import {
  BORDER,
  DARK,
  MENU,
  PALE,
  SELECTED,
  SHIPPED,
  appearance,
  custom,
  expectReadable,
  onScreen,
  outline,
  primaryOf,
  seen,
} from "../appearance-colours"
import { fulfillJson, installAnonymousApi, loginResponse } from "./mock-anonymous-api"

/**
 * OI-348 (B), OI-352 on the accounts pages, in the production build: the card of
 * the sign-in form and its border in the platform's colours and in an application's
 * own, the menu that opens over it, and the side menu of the account pages, which is
 * the platform's for everybody.
 */

const HANDLE = "0123456789abcdef".repeat(4)
const MODES = ["light", "dark"] as const
const LANGUAGES = ["en", "ar"] as const
type Mode = (typeof MODES)[number]
type Language = (typeof LANGUAGES)[number]

const TEXTS = {
  en: { email: "Email", password: "Password", signIn: "Sign in", google: "Continue with Google", or: "or", nav: "Account" },
  ar: {
    email: "البريد الإلكتروني",
    password: "كلمة المرور",
    signIn: "تسجيل الدخول",
    google: "المتابعة باستخدام Google",
    or: "أو",
    nav: "الحساب",
  },
} as const

async function install(
  page: Page,
  {
    mode,
    language,
    platform,
    application,
    own,
  }: { mode: Mode; language: Language; platform: object; application?: object; own?: string[] }
) {
  await page.addInitScript(
    ([theme, code]) => {
      localStorage.setItem("theme", theme)
      localStorage.setItem("auth.language", code)
    },
    [mode, language]
  )
  const person = {
    id: "99999999-9999-9999-9999-999999999999",
    email: "person@example.test",
    firstName: "Jane",
    lastName: "Doe",
    preferredLanguage: language,
    timeZone: "UTC",
    roles: [],
    permissions: [],
  }
  await installAnonymousApi(
    page,
    async (route, url) => {
      const path = url.pathname.toLowerCase()
      if (path === "/api/v1/applications/crm/public-branding") {
        await fulfillJson(route, { name: "CRM", theme: application ?? null, themeOwnChoices: own })
        return true
      }
      if (path === "/api/v1/auth/login") {
        await fulfillJson(route, loginResponse(person))
        return true
      }
      const bearer = await route.request().headerValue("authorization")
      if (path === "/api/v1/auth/me" || path === "/api/v1/users/me") {
        await (bearer
          ? fulfillJson(route, person)
          : fulfillJson(route, { status: 401, code: "Http.Unauthorized" }, 401))
        return true
      }
      if (path === "/api/v1/users/me/applications") {
        await fulfillJson(route, [])
        return true
      }
      return false
    },
    { branding: { theme: platform } }
  )
  // Registered after the defaults, so it answers first: a provider with an outline button.
  await page.route(
    (url) => url.pathname.toLowerCase() === "/api/v1/auth/external-providers",
    (route) => fulfillJson(route, [{ code: "google", name: "Google", iconUrl: "", clientId: "isolated-client-id" }])
  )
}

for (const language of LANGUAGES) {
  for (const mode of MODES) {
    for (const [tone, card] of [["pale", PALE], ["dark", DARK]] as const) {
      for (const from of ["platform", "application"] as const) {
        test(`the sign-in form on a ${tone} card of the ${from}'s (${language}, ${mode})`, async ({ page }, testInfo) => {
          const t = TEXTS[language]
          const own = appearance({ card: custom(card), cardBorder: custom(BORDER) })
          // The other card's colours, so a card that wears the wrong appearance shows.
          const platform =
            from === "platform"
              ? own
              : appearance({ card: custom(tone === "pale" ? DARK : PALE), cardBorder: custom(SELECTED) })
          await install(page, { mode, language, platform, application: from === "application" ? own : undefined })
          await page.goto(from === "platform" ? "/login" : `/login?client_id=crm&auth_request=${HANDLE}`)

          const box = page.locator('[data-slot="card"]')
          const google = box.getByRole("button", { name: t.google })
          await expect(google).toBeVisible()
          const label = box.locator('[data-slot="field-label"]').first()
          await expect.poll(async () => (await seen(label)).back).toBe(card[mode])
          const body = await seen(label)
          expect(body.ratio, "label").toBeGreaterThanOrEqual(4.5)
          expect(await outline(box)).toBe(BORDER[mode])

          // Its outline button is the card seen through, with the card's own text.
          await expect.poll(() => seen(google)).toMatchObject({ text: body.text, back: body.back })
          // Its edge is a line on this card: seen, and never as strong as text.
          const { edge } = await seen(google)
          expect(edge, "outline button's edge").toBeGreaterThan(1.1)
          expect(edge, "outline button's edge").toBeLessThan(2)
          expect(await outline(google), "outline button's edge").not.toBe(BORDER[mode])
          await google.hover()
          await expect.poll(async () => (await seen(google)).back).not.toBe(card[mode])
          expect((await seen(google)).ratio, "outline button, hovered").toBeGreaterThanOrEqual(4.5)
          await page.mouse.move(0, 0)

          const or = await seen(box.getByText(t.or, { exact: true }))
          expect(or.back).toBe(card[mode])
          expect(or.ratio, "secondary text").toBeGreaterThanOrEqual(4.5)

          // The page around the card keeps the base colour.
          const around = await page.evaluate(() => getComputedStyle(document.body).backgroundColor)
          expect(await onScreen(page, around)).toBe(await onScreen(page, SHIPPED[mode].background))
          await expectReadable(page)
          await page.screenshot({ path: testInfo.outputPath(`sign-in-${from}-${tone}-${language}-${mode}.png`) })
        })
      }
    }

    test(`the form of an application with a theme of its own takes the platform's card, and its next one (${language}, ${mode})`, async ({
      page,
    }, testInfo) => {
      const platform = appearance({ card: custom(PALE), cardBorder: custom(BORDER) })
      // The card it was last saved with is neither the platform's card of now nor its next one.
      const application = appearance({ theme: custom(SELECTED), card: custom(MENU.dark), cardBorder: custom(SELECTED) })
      await install(page, { mode, language, platform, application, own: ["theme"] })
      const form = page.locator('[data-slot="card"]')
      const looks = async () => ({
        card: (await seen(form)).back,
        line: await outline(form),
        button: (await seen(form.locator('button[type="submit"]'))).back,
      })
      for (const [when, card] of [["before", PALE], ["after", DARK]] as const) {
        platform.card = custom(card)
        await page.goto(`/login?client_id=crm&auth_request=${HANDLE}`)
        await expect.poll(looks).toEqual({ card: card[mode], line: BORDER[mode], button: await primaryOf(page, application, mode) })
        await expectReadable(page)
        await page.screenshot({ path: testInfo.outputPath(`own-theme-${when}-${language}-${mode}.png`) })
      }
    })

    test(`a menu over the sign-in form wears the application's card, not the platform's (${language}, ${mode})`, async ({ page }) => {
      const own = appearance({ card: custom(PALE), cardBorder: custom(BORDER) })
      const platform = appearance({ card: custom(DARK), cardBorder: custom(SELECTED) })
      await page.addInitScript(() =>
        localStorage.setItem(
          "auth.signIn.accounts",
          JSON.stringify([{ id: "22222222-2222-2222-2222-222222222222", email: "grace@example.test", name: null }])
        )
      )
      await install(page, { mode, language, platform, application: own })
      await page.goto(`/login?client_id=crm&auth_request=${HANDLE}`)
      await page.getByTestId("account-options").click()
      const menu = page.getByRole("menu")
      const item = menu.getByRole("menuitem")
      await expect.poll(async () => (await seen(item)).ratio).toBeGreaterThanOrEqual(4.5)
      await expectReadable(page, '[role="menu"]')
      const parent = await seen(menu)
      const body = await seen(page.locator('[data-slot="card"]'))
      expect([parent.back, parent.text, await outline(menu)]).toEqual([PALE[mode], body.text, BORDER[mode]])
    })

    test(`the account pages' side menu is the platform's, also after an application's page (${language}, ${mode})`, async ({
      page,
    }, testInfo) => {
      const t = TEXTS[language]
      await page.setViewportSize({ width: 1440, height: 900 })
      await install(page, {
        mode,
        language,
        platform: appearance({ sidebar: custom(MENU.dark), sidebarActive: custom(SELECTED) }),
        // An application's colours on every surface. The API never sends the menu's two.
        application: appearance({
          base: custom({ light: "#fef9c3", dark: "#422006" }),
          card: custom(PALE),
          sidebar: custom(MENU.pale),
          sidebarActive: custom(DARK),
        }),
      })
      await page.goto(`/login?client_id=crm&auth_request=${HANDLE}`)
      const label = page.locator('[data-slot="card"] [data-slot="field-label"]').first()
      await expect.poll(async () => (await seen(label)).back).toBe(PALE[mode])

      // Within the same page load, so nothing but the page itself takes the application's appearance off.
      await page.evaluate(() => {
        history.pushState(null, "", "/login")
        dispatchEvent(new PopStateEvent("popstate"))
      })
      await expect.poll(async () => (await seen(label)).back).not.toBe(PALE[mode])
      await page.getByLabel(t.email).fill("person@example.test")
      await page.getByLabel(t.password).fill("Passw0rd!")
      await page.getByRole("button", { name: t.signIn, exact: true }).click()
      await page.waitForURL((url) => url.pathname === "/")

      const menu = page.locator('[data-sidebar="sidebar"]')
      const selected = menu.locator('[data-sidebar="menu-button"][data-active="true"]')
      const other = menu.locator('[data-sidebar="menu-button"][data-active="false"]').first()
      await expect.poll(async () => (await seen(other)).back).toBe(MENU.dark[mode])
      expect((await seen(selected)).back).toBe(SELECTED[mode])
      await other.hover()
      expect((await seen(other)).back).not.toBe(SELECTED[mode])
      // The menu alone: the greeting's own green on its pale green is not part of this.
      await expectReadable(page, '[data-sidebar="sidebar"]')
      await page.screenshot({ path: testInfo.outputPath(`account-menu-${language}-${mode}.png`) })
    })
  }
}

import AxeBuilder from "@axe-core/playwright"
import { expect, test, type Locator, type Page } from "@playwright/test"

import { ar } from "../../packages/i18n/src/locales/ar"
import { en } from "../../packages/i18n/src/locales/en"
import { fr } from "../../packages/i18n/src/locales/fr"
import { installAnonymousApi } from "./accounts/mock-anonymous-api"
import { BORDER, DARK, PALE, SELECTED, appearance, custom, outline, primaryOf, seen } from "./appearance-colours"
import { expectNoShellOverflow } from "./layout-overflow"
import { fulfillJson, installAuthenticatedApi } from "./mock-authenticated-api"

/**
 * An application's own appearance (an application › Appearance), in the
 * production build: off by default and taking no edit, switched on it edits
 * the same choices as the platform's, each its own or the platform's (OI-353),
 * its preview tiles are painted by what its pages will show, and the console
 * around it keeps the platform's colours. Saving sends the switch, the whole
 * appearance and the names of its own choices. Arabic and English, light and dark,
 * 1440px and 375px; every case leaves a screenshot of the card.
 */

const catalogs = { en, ar, fr } as const
const APP_ID = "5d1b7f2e-8c4a-4e6b-9f3d-2a7c1e9b4d60"

async function install(
  page: Page,
  {
    mode,
    language,
    onPut,
    saved,
    platform,
  }: {
    mode: "light" | "dark"
    language: keyof typeof catalogs
    onPut?: (body: unknown) => void
    /** The application's appearance, switched on, as the API sends it. */
    saved?: { theme: object; themeOwnChoices: string[] }
    /** The platform's appearance. Read at every answer, so a test may change it. */
    platform?: object
  }
) {
  await page.addInitScript((value) => localStorage.setItem("theme", value), mode)
  const application = {
    id: APP_ID,
    code: "crm",
    name: "Example CRM",
    isActive: true,
    accessMode: "Restricted",
    themeEnabled: Boolean(saved),
    theme: null,
    ...saved,
    redirectUris: [],
    postLogoutRedirectUris: [],
    confidentialRedirectUris: [],
    allowedScopes: [],
    createdAt: "2026-08-01T09:00:00Z",
  }
  await installAuthenticatedApi(
    page,
    ["applications:read", "applications:update"],
    async (route, url) => {
      const path = url.pathname.toLowerCase()
      if (path === `/api/v1/applications/${APP_ID}/appearance` && route.request().method() === "PUT") {
        const body = route.request().postDataJSON() as { enabled: boolean; theme: unknown }
        onPut?.(body)
        await fulfillJson(route, body)
        return true
      }
      if (path === `/api/v1/applications/${APP_ID}`) {
        await fulfillJson(route, application)
        return true
      }
      if (path.endsWith("/roles") || path.endsWith("/permissions")) {
        await fulfillJson(route, [])
        return true
      }
      await fulfillJson(route, { items: [], users: [], organizations: [], totalCount: 0, totalPages: 0 })
      return true
    },
    {
      preferredLanguage: language,
      branding: platform && { platformName: "AuthSystem", staySignedInOffered: true, theme: platform },
    }
  )
}

const cssVar = (page: Page, name: string) =>
  page.evaluate((n) => getComputedStyle(document.documentElement).getPropertyValue(n).trim(), name)

async function openTab(page: Page, language: keyof typeof catalogs) {
  const t = catalogs[language]
  await page.goto(`/applications/${APP_ID}?tab=appearance`)
  const card = page
    .locator('[data-slot="card"]')
    .filter({ has: page.getByText(t.applications.appearance.subtitle, { exact: true }) })
  await expect(card).toBeVisible()
  await expect(page.locator("html")).toHaveAttribute("dir", language === "ar" ? "rtl" : "ltr")
  return { card, t }
}

async function chooseTheme(page: Page, label: string, option: string) {
  await page.getByRole("combobox", { name: label }).click()
  await page.getByRole("option", { name: option, exact: true }).click()
}

for (const language of ["en", "ar"] as const) {
  for (const mode of ["light", "dark"] as const) {
    test(`switched on, the application's appearance paints its preview only (${language}, ${mode})`, async ({
      page,
    }, testInfo) => {
      await page.setViewportSize({ width: 1440, height: 1200 })
      const sent: unknown[] = []
      await install(page, { mode, language, onPut: (body) => sent.push(body) })
      const { card, t } = await openTab(page, language)

      // Off: what would apply, taking no edit.
      const toggle = card.getByRole("switch", { name: t.applications.appearance.enable })
      await expect(toggle).not.toBeChecked()
      await expect(card.getByRole("combobox", { name: t.platformSettings.appearance.theme })).toBeDisabled()
      await expect(card.getByText(t.applications.appearance.disabledHint)).toBeVisible()
      // The corners' six options stand on one line.
      const corners = card.getByRole("radiogroup", { name: t.platformSettings.appearance.radius }).getByRole("radio")
      expect(await corners.evaluateAll((all) => [all.length, new Set(all.map((each) => each.getBoundingClientRect().top)).size])).toEqual([6, 1])
      await card.screenshot({ path: testInfo.outputPath(`tab-off-${language}-${mode}.png`) })

      const consolePrimary = await cssVar(page, "--primary")
      const tile = card.locator(`[data-appearance-scope] [data-mode="${mode}"]`)
      const tileSave = tile.locator('[data-slot="button"][data-size="default"]')
      const tilePrimary = () => tileSave.evaluate((element) => getComputedStyle(element).backgroundColor)
      const before = await tilePrimary()

      await toggle.click()
      await expect(card.getByText(t.applications.appearance.enabledHint)).toBeVisible()
      await chooseTheme(page, t.platformSettings.appearance.theme, "Violet")

      // The preview takes the draft; the console does not.
      await expect.poll(tilePrimary).not.toBe(before)
      expect(await cssVar(page, "--primary")).toBe(consolePrimary)
      // The card's own Save, outside the preview (the logo display size card above has one too).
      const outside = card.getByRole("button", { name: t.common.save, exact: true })
      expect(await outside.evaluate((element) => getComputedStyle(element).backgroundColor)).toBe(before)

      const results = await new AxeBuilder({ page })
        .include('[data-slot="card"]')
        // The preview is the administrator's colours, hidden from assistive technology.
        .exclude("[data-appearance-scope]")
        .withTags(["wcag2a", "wcag2aa", "wcag21a", "wcag21aa", "wcag22aa"])
        .analyze()
      expect(results.violations.map((violation) => `${violation.id}: ${violation.nodes[0]?.target}`)).toEqual([])
      await card.screenshot({ path: testInfo.outputPath(`tab-on-${language}-${mode}.png`) })

      await outside.click()
      await expect.poll(() => sent.length).toBe(1)
      expect(sent[0]).toMatchObject({
        enabled: true,
        ownChoices: ["theme"],
        theme: { base: { preset: "neutral" }, theme: { preset: "violet" }, chart: { preset: "cyan" } },
      })
      await expect(page.getByText(t.applications.appearance.saved)).toBeVisible()
    })

    test(`the tab fits a phone (${language}, ${mode})`, async ({ page }, testInfo) => {
      await page.setViewportSize({ width: 375, height: 900 })
      await install(page, { mode, language })
      const { card, t } = await openTab(page, language)

      await card.getByRole("switch", { name: t.applications.appearance.enable }).click()
      await expectNoShellOverflow(page, `appearance tab, ${language} ${mode}, 375px`)
      await page.screenshot({ path: testInfo.outputPath(`tab-375-${language}-${mode}.png`), fullPage: true })
    })
  }
}

// The card clips what is wider than itself, so the page's own width says nothing of it.
test("on a narrow phone every button of the card can be reached (fr)", async ({ page }) => {
  await page.setViewportSize({ width: 360, height: 900 })
  await install(page, { mode: "light", language: "fr" })
  const { card, t } = await openTab(page, "fr")
  await card.getByRole("switch", { name: t.applications.appearance.enable }).click()
  await card.getByRole("radio", { name: t.applications.appearance.ownHeights }).click()

  const outside = await card.evaluate((element) => {
    const edge = element.getBoundingClientRect()
    const all = [...element.querySelectorAll('[role="radio"]')]
    const cut = all.filter((each) => {
      const box = each.getBoundingClientRect()
      return box.left < edge.left || box.right > edge.right
    })
    return { all: all.length, cut: cut.map((each) => each.textContent) }
  })
  expect(outside.all).toBeGreaterThan(14)
  expect(outside.cut).toEqual([])
})

/** A platform with a value of its own in every choice a tile shows, and an application that follows it. */
const PLATFORM = {
  theme: custom(SELECTED),
  card: custom(PALE),
  cardBorder: custom(BORDER),
  radius: "large",
  controlSize: { preset: "custom", px: 43 },
}

for (const mode of ["light", "dark"] as const) {
  test(`a choice made the application's own moves nothing until something is picked (${mode})`, async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 1200 })
    await install(page, {
      mode,
      language: "ar",
      platform: appearance(PLATFORM),
      saved: { theme: appearance(), themeOwnChoices: [] },
    })
    const { card, t } = await openTab(page, "ar")
    const names = t.platformSettings.appearance
    const tile = card.locator(`[data-appearance-scope] [data-mode="${mode}"]`)
    await expect.poll(async () => (await seen(tile.locator(".bg-card").first())).back).toBe(PALE[mode])
    // Every colour, corner and height the tiles are painted with. Not their picture: a browser
    // does not smooth the same round corner alike twice.
    const painted = () =>
      page.evaluate(() =>
        [...document.adoptedStyleSheets]
          .flatMap((sheet) => [...sheet.cssRules].map((rule) => rule.cssText))
          .filter((text) => text.includes("[data-appearance-scope="))
          .join("")
      )
    const before = await painted()
    expect(before).toContain("--card-outline:")

    for (const name of [names.theme, names.card, names.cardBorder]) await chooseTheme(page, name, names.custom)
    await card.getByRole("radio", { name: t.applications.appearance.ownHeights }).click()

    await expect(card.getByRole("button", { name: t.common.save, exact: true })).toBeEnabled()
    expect(await painted()).toBe(before)
    // One step that does pick something moves it.
    await card.getByRole("radiogroup", { name: names.radius }).getByRole("radio").nth(1).click()
    await expect.poll(painted).not.toBe(before)
  })

  test(`the preview shows what the application's sign-in page shows: its own theme, the rest the platform's (${mode})`, async ({
    page,
    context,
  }) => {
    await page.setViewportSize({ width: 1440, height: 1200 })
    const platform = appearance(PLATFORM)
    // Every value it was last saved with is another than the platform's now.
    const saved = {
      theme: appearance({ theme: custom(BORDER), card: custom(DARK), radius: "none", controlSize: { preset: "compact" } }),
      themeOwnChoices: ["theme"],
    }
    const look = async (ground: Locator, surface: Locator, button: Locator) => ({
      ground: (await seen(ground)).back,
      card: (await seen(surface)).back,
      text: (await seen(surface)).text,
      line: await outline(surface),
      button: (await seen(button)).back,
      label: (await seen(button)).text,
      shape: await button.evaluate((element) => [getComputedStyle(element).height, getComputedStyle(element).borderRadius]),
    })
    await install(page, { mode, language: "ar", platform, saved })
    const { card } = await openTab(page, "ar")
    const tile = card.locator(`[data-appearance-scope] [data-mode="${mode}"]`)
    const preview = () =>
      look(tile, tile.locator(".bg-card").first(), tile.locator('[data-slot="button"][data-size="default"]'))
    const button = await primaryOf(page, saved.theme, mode)
    await expect
      .poll(preview)
      .toMatchObject({ card: PALE[mode], line: BORDER[mode], button, shape: ["43px", expect.any(String)] })

    // The accounts site's own build, which the same suite serves.
    const pages = await context.newPage()
    await pages.addInitScript((value) => localStorage.setItem("theme", value), mode)
    await installAnonymousApi(
      pages,
      async (route, url) => {
        if (url.pathname.toLowerCase() !== "/api/v1/applications/crm/public-branding") return false
        await fulfillJson(route, { name: "CRM", ...saved })
        return true
      },
      { branding: { theme: platform } }
    )
    await pages.goto(`http://localhost:4176/login?client_id=crm&auth_request=${"0123456789abcdef".repeat(4)}`)
    const form = pages.locator('[data-slot="card"]')
    await expect
      .poll(() => look(pages.locator("body"), form, form.locator('button[type="submit"]')))
      .toEqual(await preview())
  })
}

test("the platform's change shows in the open tab, and is no edit of the administrator's", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1200 })
  const platform = appearance(PLATFORM)
  await install(page, { mode: "light", language: "ar", platform, saved: { theme: appearance(), themeOwnChoices: ["theme"] } })
  const { card, t } = await openTab(page, "ar")
  const shown = async () => (await seen(card.locator('[data-appearance-scope] [data-mode="light"] .bg-card').first())).back
  await expect.poll(shown).toBe(PALE.light)

  platform.card = custom(DARK)
  // Its answer is good for five minutes; after them the connection comes back, and it is asked again.
  await page.clock.setSystemTime(Date.now() + 6 * 60_000)
  await page.evaluate(() => ["offline", "online"].forEach((name) => dispatchEvent(new Event(name))))

  await expect.poll(shown).toBe(DARK.light)
  await expect(card.getByRole("button", { name: t.common.save, exact: true })).toBeDisabled()
})

test("switching tabs keeps an unsaved draft", async ({ page }) => {
  await page.setViewportSize({ width: 1440, height: 1200 })
  await install(page, { mode: "light", language: "en" })
  const { card, t } = await openTab(page, "en")

  await card.getByRole("switch", { name: t.applications.appearance.enable }).click()
  await chooseTheme(page, t.platformSettings.appearance.theme, "Violet")
  await page.getByRole("tab", { name: t.nav.roles }).click()
  await page.getByRole("tab", { name: t.applications.appearance.tab }).click()

  await expect(card.getByRole("switch", { name: t.applications.appearance.enable })).toBeChecked()
  await expect(card.getByRole("combobox", { name: t.platformSettings.appearance.theme })).toHaveText("Violet")
})

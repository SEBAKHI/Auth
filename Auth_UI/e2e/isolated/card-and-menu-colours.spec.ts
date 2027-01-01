import { expect, test, type Locator, type Page } from "@playwright/test"

import { ar } from "../../packages/i18n/src/locales/ar"
import { en } from "../../packages/i18n/src/locales/en"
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
  faint,
  onScreen,
  outline,
  seen,
} from "./appearance-colours"
import { fulfillJson, installAuthenticatedApi } from "./mock-authenticated-api"

/**
 * OI-348 (B) in the console, in the production build: the colours an
 * administrator chose for cards and for the side menu, where they land and
 * where they must not. Every colour is read from the painted element. What opens
 * over the page wears the cards' colour (owner, 2026-12-31, OI-352): the rest of
 * that decision is in raised-surfaces.spec.ts.
 */

const catalogs = { en, ar } as const
type Language = keyof typeof catalogs
type Mode = "light" | "dark"
const LANGUAGES = ["en", "ar"] as const
const MODES = ["light", "dark"] as const
const TONES = { pale: { card: PALE, menu: MENU.dark }, dark: { card: DARK, menu: MENU.pale } } as const

const chosen = (tone: keyof typeof TONES) =>
  appearance({
    card: custom(TONES[tone].card),
    sidebar: custom(TONES[tone].menu),
    sidebarActive: custom(SELECTED),
  })

const LOGO = (name: string) => `https://auth.example.com/uploads/images/${name}.svg`

/** The last 30 days, each with a few sign-ins: a chart with dates under it. */
const DAYS = Array.from({ length: 30 }, (_, index) =>
  new Date(Date.now() - index * 86_400_000).toISOString().slice(0, 10)
)

const field = (path: string) => ({
  path,
  kind: "bool",
  effectiveValue: true,
  baselineValue: true,
  defaultValue: true,
  source: "file",
  restartRequired: false,
  isPendingRestart: false,
  readOnly: false,
  sensitive: false,
})

async function install(
  page: Page,
  { mode, language, theme, sent = [] }: { mode: Mode; language: Language; theme: object; sent?: object[] }
) {
  await page.addInitScript((value) => localStorage.setItem("theme", value), mode)
  const settings = {
    platformName: "Isolated Platform",
    logoUrl: LOGO("on-light"),
    logoUrlDark: LOGO("on-dark"),
    faviconUrl: null,
    theme,
  }
  const branding = { ...settings, staySignedInOffered: true }
  await page.route("https://auth.example.com/uploads/images/**", (route) =>
    route.fulfill({
      contentType: "image/svg+xml",
      body: '<svg xmlns="http://www.w3.org/2000/svg" width="96" height="36"><rect width="96" height="36" fill="#888"/></svg>',
    })
  )
  await installAuthenticatedApi(
    page,
    ["platform-settings:manage", "system-settings:manage", "auditlogs:read", "applications:read"],
    async (route, url) => {
      const path = url.pathname.toLowerCase()
      if (path === "/api/v1/admin/platform-settings/theme" && route.request().method() === "PUT") {
        const body = route.request().postDataJSON() as object
        sent.push(body)
        settings.theme = branding.theme = body
        await fulfillJson(route, settings)
        return true
      }
      if (path === "/api/v1/admin/platform-settings") {
        await fulfillJson(route, settings)
        return true
      }
      if (path === "/api/v1/admin/system-settings") {
        await fulfillJson(route, {
          // Both banners: the plain alert and the destructive one, on the page itself.
          restartPending: true,
          dbOverridesUnavailable: true,
          sections: [
            {
              key: "Session",
              group: "security",
              editable: true,
              version: 0,
              rowVersion: "AAAAAAAAB9E=",
              fields: [field("TerminateOldestOnMax"), field("TerminateSessionsOnPasswordChange")],
            },
          ],
        })
        return true
      }
      if (path === "/api/v1/dashboard/auth-stats") {
        await fulfillJson(route, {
          days: 30,
          loginsPerDay: DAYS.map((date) => ({ date, successCount: 8, failureCount: 2 })),
          activeUsersPerDay: DAYS.map((date) => ({ date, count: 5 })),
          windowSuccessCount: 240,
          windowFailureCount: 60,
        })
        return true
      }
      await fulfillJson(route, { items: [], users: [], series: [], totalCount: 0, totalPages: 0 })
      return true
    },
    { preferredLanguage: language, branding }
  )
}

const cardOf = (page: Page, subtitle: string) =>
  page.locator('[data-slot="card"]').filter({ has: page.getByText(subtitle, { exact: true }) })

/** The page's own colours in a mode, as they are on the screen. */
async function shipped(page: Page, mode: Mode, ...names: string[]) {
  const vars = { ...SHIPPED.light, ...SHIPPED[mode] }
  return Promise.all(names.map((name) => onScreen(page, vars[name])))
}

for (const language of LANGUAGES) {
  for (const mode of MODES) {
    for (const tone of ["pale", "dark"] as const) {
      const colours = TONES[tone]

      test(`a ${tone} card and the side menu (${language}, ${mode})`, async ({ page }, testInfo) => {
        const t = catalogs[language]
        await page.setViewportSize({ width: 1440, height: 1000 })
        await install(page, { mode, language, theme: chosen(tone) })
        await page.goto("/admin/platform-settings?tab=appearance")
        const card = cardOf(page, t.platformSettings.appearance.subtitle)
        const around = await shipped(page, mode, "background", "foreground")

        // The card is the chosen colour exactly, and its texts read on it.
        const title = card.locator('[data-slot="card-title"]')
        await expect.poll(async () => (await seen(title)).back).toBe(colours.card[mode])
        const secondary = await seen(card.locator('[data-slot="card-description"]').first())
        expect((await seen(title)).ratio, "body text").toBeGreaterThanOrEqual(4.5)
        expect(secondary.ratio, "secondary text").toBeGreaterThanOrEqual(4.5)

        // The page around it keeps the base colour.
        const heading = await seen(page.getByRole("heading", { level: 1 }))
        expect([heading.back, heading.text]).toEqual(around)

        // The preview shows what the page wears.
        const tile = card.locator(`[data-mode="${mode}"]`)
        const previewed = await seen(tile.getByText(t.platformSettings.appearance.previewText, { exact: true }))
        expect(previewed).toEqual(secondary)
        const button = '[data-slot="button"][data-variant="default"]'
        const painted = (locator: Locator) =>
          locator.evaluate((element) => [getComputedStyle(element).backgroundColor, getComputedStyle(element).color])
        expect(await painted(tile.locator(button)), "a button on the card").toEqual(
          await painted(card.locator(`[data-slot="card-footer"] ${button}`))
        )
        // The side menu in both modes: the page shows only its own.
        for (const own of MODES) {
          const strip = card.locator(`[data-mode="${own}"]`)
          const plain = await seen(strip.getByText(t.nav.dashboard, { exact: true }))
          const active = await seen(strip.getByText(t.nav.users, { exact: true }))
          expect([plain.back, active.back], `the ${own} tile's side menu`).toEqual([colours.menu[own], SELECTED[own]])
          expect(Math.min(plain.ratio, active.ratio)).toBeGreaterThanOrEqual(4.5)
        }

        // An outline button stands on the card, not on a hole of the page's colour.
        const outline = await seen(card.getByRole("button", { name: t.platformSettings.appearance.revert }))
        expect([outline.back, outline.text]).toEqual([colours.card[mode], (await seen(title)).text])

        // A list opened from the card is the card's.
        await card.getByRole("combobox", { name: t.platformSettings.appearance.theme }).click()
        const option = await seen(page.getByRole("option", { name: "Violet", exact: true }))
        expect([option.back, option.text]).toEqual([colours.card[mode], (await seen(title)).text])
        const current = await seen(page.getByRole("option", { selected: true }))
        expect(current.back, "the option chosen now").not.toBe(colours.card[mode])
        expect(current.ratio, "the option chosen now").toBeGreaterThanOrEqual(4.5)
        await page.keyboard.press("Escape")

        // The side menu, its selected item, and the item under the pointer.
        const menu = page.locator('[data-sidebar="sidebar"]')
        const selected = menu.locator('[data-sidebar="menu-button"][data-active="true"]')
        const other = menu.locator('[data-sidebar="menu-button"][data-active="false"]').first()
        expect((await seen(other)).back).toBe(colours.menu[mode])
        expect((await seen(selected)).back).toBe(SELECTED[mode])
        expect((await seen(selected)).ratio, "selected item").toBeGreaterThanOrEqual(4.5)
        await selected.hover()
        expect((await seen(selected)).back, "selected and hovered").toBe(SELECTED[mode])
        await other.hover()
        const hovered = await seen(other)
        expect(hovered.back, "hover is a colour of its own").not.toBe(SELECTED[mode])
        expect(hovered.back).not.toBe(colours.menu[mode])
        expect(hovered.ratio, "hovered item").toBeGreaterThanOrEqual(4.5)
        // The button that folds the menu, under the pointer: the menu's colours too.
        const fold = menu.locator('[data-sidebar="trigger"]')
        await fold.hover()
        await expect.poll(async () => (await seen(fold)).back).not.toBe(colours.menu[mode])
        const folding = await seen(fold)
        expect(folding.text).toBe(hovered.text)
        expect(folding.ratio, "the fold button").toBeGreaterThanOrEqual(4.5)

        await expectReadable(page)
        await page.screenshot({ path: testInfo.outputPath(`card-${tone}-${language}-${mode}.png`) })

        // The two tiles of the logo's size show the page of their own mode.
        await page.getByRole("tab", { name: t.platformSettings.tabIdentity }).click()
        for (const own of MODES) {
          const label = page.locator(`[data-slot="logo-display-size-preview"][data-mode="${own}"] > p`)
          const { back, text } = await seen(label)
          expect([back, text], `${own} tile`).toEqual(await shipped(page, own, "background", "muted-foreground"))
        }
        await expectReadable(page)
      })

      test(`${tone} alerts and the save bar (${language}, ${mode})`, async ({ page }, testInfo) => {
        await page.setViewportSize({ width: 1440, height: 1000 })
        await install(page, { mode, language, theme: { ...chosen(tone), cardBorder: custom(BORDER) } })
        await page.goto("/admin/system-settings/Session")
        const alerts = page.locator('[data-slot="alert"]')
        await expect(alerts).toHaveCount(2)
        for (const alert of await alerts.all()) {
          for (const slot of ["alert-title", "alert-description"]) {
            const text = alert.locator(`[data-slot="${slot}"]`)
            await expect.poll(async () => (await seen(text)).back).toBe(colours.card[mode])
            expect((await seen(text)).ratio, slot).toBeGreaterThanOrEqual(4.5)
          }
          expect(await outline(alert)).toBe(BORDER[mode])
        }

        await page.getByRole("switch").first().click()
        const bar = page.locator('[data-slot="settings-unsaved-bar"]')
        await expect(bar).toBeVisible()
        const count = bar.getByRole("button").first()
        const shownCount = await seen(count)
        expect(shownCount.back).toBe(colours.card[mode])
        expect(shownCount.ratio, "the bar's count").toBeGreaterThanOrEqual(4.5)
        expect(await outline(bar)).toBe(BORDER[mode])
        await expectReadable(page)

        // The window it opens is the bar's colour, as a list is.
        await count.click()
        const changes = page.getByRole("dialog")
        await expect(changes).toBeVisible()
        const name = await seen(changes.locator("p, h2, [id$=changes-title]").first())
        expect([name.back, name.text]).toEqual([shownCount.back, (await seen(bar)).text])
        await expectReadable(page, '[role="dialog"]')
        await page.screenshot({ path: testInfo.outputPath(`alerts-${tone}-${language}-${mode}.png`) })
      })
    }

    test(`alerts and the save bar with no colour chosen (${language}, ${mode})`, async ({ page }) => {
      await install(page, { mode, language, theme: appearance() })
      await page.goto("/admin/system-settings/Session")
      await page.getByRole("switch").first().click()
      const { card, border } = { ...SHIPPED.light, ...SHIPPED[mode] }
      const line = await onScreen(page, card, border)
      const painted = page.locator('[data-slot="alert"], [data-slot="settings-unsaved-bar"]')
      await expect(painted).toHaveCount(3)
      for (const each of await painted.all()) expect(await outline(each)).toBe(line)
    })

    test(`the dates under a chart (${language}, ${mode})`, async ({ page }, testInfo) => {
      await page.setViewportSize({ width: 1440, height: 1000 })
      await install(page, { mode, language, theme: { ...chosen("dark"), cardBorder: custom(BORDER) } })
      await page.goto("/")
      const card = page
        .locator('[data-slot="card"]')
        .filter({ has: page.locator(".recharts-cartesian-axis-tick-value") })
        .first()
      // The letters themselves: the library gives the text a fill of its own, under a layer that has another.
      const date = card.locator(".recharts-cartesian-axis-tick-value tspan").first()
      await expect(date).toBeVisible()
      const secondary = await seen(card.locator('[data-slot="card-description"]').first())
      expect(await seen(date)).toEqual(secondary)
      expect(secondary.back).toBe(DARK[mode])
      expect(secondary.ratio).toBeGreaterThanOrEqual(4.5)
      await expectReadable(page)
      await page.screenshot({ path: testInfo.outputPath(`dashboard-${language}-${mode}.png`) })

      // Its tooltip is a popover drawn inside the card, in the card's colour and with its texts.
      await card.locator("svg.recharts-surface").first().hover()
      const tooltip = card.locator(".recharts-tooltip-wrapper")
      const number = tooltip.locator("span.font-mono").first()
      await expect(number).toBeVisible()
      const [name, value] = [await seen(tooltip.locator("span.text-muted-foreground").first()), await seen(number)]
      const body = await seen(card.locator('[data-slot="card-title"]').first())
      expect([value.back, value.text, name.text]).toEqual([DARK[mode], body.text, secondary.text])
      expect(await outline(tooltip.locator(".bg-popover"))).toBe(BORDER[mode])
    })

    test(`the tabs in a card (${language}, ${mode})`, async ({ page }, testInfo) => {
      await page.setViewportSize({ width: 1440, height: 1000 })
      // In light mode the page's mix, 60% of the text, reads 2.91:1 on this green.
      await install(page, { mode, language, theme: appearance({ card: custom(MENU.dark) }) })
      await page.goto("/?tab=apps")
      const card = cardOf(page, catalogs[language].dashboard.whereSignIns)
      const other = await seen(card.getByRole("tab", { selected: false }))
      expect(other.ratio, "a tab that is not selected").toBeGreaterThanOrEqual(4.5)
      expect(other.text).toBe((await seen(card.locator('[data-slot="card-description"]').first())).text)
      await expectReadable(page)
      await page.screenshot({ path: testInfo.outputPath(`tabs-${language}-${mode}.png`) })
    })

    // The menu against the page: a pale menu in dark mode, a dark one in light mode.
    test(`the logo in the phone's drawer is picked by the menu (${language}, ${mode})`, async ({ page }, testInfo) => {
      const against = mode === "light" ? MENU.dark : MENU.pale
      await page.setViewportSize({ width: 390, height: 844 })
      await install(page, { mode, language, theme: appearance({ sidebar: custom(against) }) })
      await page.goto("/admin/platform-settings")
      await page.locator('[data-slot="sidebar-trigger"]').click()
      const drawer = page.getByRole("dialog")
      const logo = drawer.locator("img")
      // Off the logo's link, which takes the hover's colour under the pointer.
      await page.mouse.move(380, 800)
      await expect(logo).toHaveAttribute("src", LOGO(mode === "light" ? "on-dark" : "on-light"))
      // Polled: the drawer slides in, and its veil fades.
      await expect.poll(async () => (await seen(logo)).back).toBe(against[mode])
      await expectReadable(page, '[role="dialog"]')
      await page.screenshot({ path: testInfo.outputPath(`drawer-${language}-${mode}.png`) })
    })
  }
}

for (const mode of MODES) {
  test(`with nothing chosen, everything keeps its colour (${mode})`, async ({ page }) => {
    await page.setViewportSize({ width: 1440, height: 1000 })
    await install(page, { mode, language: "en", theme: appearance() })
    await page.goto("/admin/platform-settings?tab=appearance")
    const card = cardOf(page, en.platformSettings.appearance.subtitle)
    const title = await seen(card.locator('[data-slot="card-title"]'))
    expect([title.back, title.text]).toEqual(await shipped(page, mode, "card", "card-foreground"))
    const secondary = await seen(card.locator('[data-slot="card-description"]').first())
    expect(secondary.text).toBe((await shipped(page, mode, "muted-foreground"))[0])
    const menu = page.locator('[data-sidebar="sidebar"]')
    const other = menu.locator('[data-sidebar="menu-button"][data-active="false"]').first()
    expect((await seen(other)).back).toBe((await shipped(page, mode, "sidebar"))[0])
    await other.hover()
    const hover = (await shipped(page, mode, "sidebar-accent"))[0]
    expect((await seen(other)).back).toBe(hover)
    expect((await seen(menu.locator('[data-active="true"]').first())).back).toBe(hover)

    // The fold button hovered, and a tab that is not selected, as they were
    // before either had a token of its own: written here in the page's tokens.
    const { muted, foreground, sidebar, "muted-foreground": faded } = { ...SHIPPED.light, ...SHIPPED[mode] }
    const fold = menu.locator('[data-sidebar="trigger"]')
    await fold.hover()
    const folding = await onScreen(page, sidebar, mode === "light" ? muted : faint(muted, 50))
    await expect.poll(async () => (await seen(fold)).back).toBe(folding)
    expect((await seen(fold)).text).toBe(await onScreen(page, foreground))
    await page.goto("/?tab=apps")
    const tab = cardOf(page, en.dashboard.whereSignIns).getByRole("tab", { selected: false })
    expect((await seen(tab)).text).toBe(await onScreen(page, muted, mode === "light" ? faint(foreground, 60) : faded))
  })

  // Nothing in the console nests a card in a mode of its own today; the sign-in
  // page designs' preview and the logo tiles are one card away from it.
  test(`a card inside an element of the other mode takes that mode's colours (${mode})`, async ({ page }) => {
    const nested = mode === "light" ? "dark" : "light"
    await install(page, { mode, language: "en", theme: chosen("pale") })
    await page.goto("/admin/platform-settings")
    await expect(cardOf(page, en.platformSettings.subtitle).or(page.locator('[data-slot="card"]')).first()).toBeVisible()
    await page.evaluate((className) => {
      document.body.insertAdjacentHTML(
        "beforeend",
        `<div class="${className}"><div class="bg-card text-card-foreground"><p id="probe" class="text-muted-foreground">x</p></div></div>`
      )
    }, nested)
    const probe = page.locator("#probe")
    await expect.poll(async () => (await seen(probe)).back).toBe(PALE[nested])
    const inside = await seen(probe)
    expect(inside.ratio).toBeGreaterThanOrEqual(4.5)
    // The same card in a page of that mode has the same text.
    await page.evaluate((className) => {
      document.documentElement.classList.remove("light", "dark")
      document.documentElement.classList.add(className)
    }, nested)
    expect(await seen(page.locator('[data-slot="card-description"]').first())).toEqual(inside)
  })
}

for (const height of [900, 768]) {
  test(`a phone's height is chosen with its preview in view (${height}px tall)`, async ({ page }) => {
    const a = en.platformSettings.appearance
    await page.setViewportSize({ width: height === 900 ? 1440 : 1366, height })
    await install(page, { mode: "light", language: "en", theme: appearance() })
    await page.goto("/admin/platform-settings?tab=appearance")
    const card = cardOf(page, a.subtitle)
    await card.getByRole("radiogroup", { name: a.device }).getByRole("radio", { name: a.devices.phone }).click()
    await card.getByRole("radiogroup", { name: a.controlSize }).getByRole("radio", { name: a.sizes.comfortable }).click()
    for (const mode of MODES) await expect(card.locator(`[data-mode="${mode}"]`)).toBeInViewport({ ratio: 1 })
  })
}

test("a colour and a phone's height chosen in the editor are sent in their own places, and worn at once", async ({ page }) => {
  const a = en.platformSettings.appearance
  const sent: Record<string, unknown>[] = []
  await page.setViewportSize({ width: 1440, height: 1000 })
  await install(page, { mode: "light", language: "en", theme: appearance(), sent })
  await page.goto("/admin/platform-settings?tab=appearance")
  const card = cardOf(page, a.subtitle)
  await card.getByRole("combobox", { name: a.card, exact: true }).click()
  await page.getByRole("option", { name: a.custom, exact: true }).click()
  // Seeded with what was on the screen: the card itself does not change until a colour is picked.
  const title = card.locator('[data-slot="card-title"]')
  expect((await seen(title)).back).toBe("#ffffff")
  await card.locator("#appearance-card-light").fill("#0f172a")
  await expect.poll(async () => (await seen(title)).back).toBe("#0f172a")

  await card.getByRole("radiogroup", { name: a.device }).getByRole("radio", { name: a.devices.phone }).click()
  await card.getByRole("radiogroup", { name: a.controlSize }).getByRole("radio", { name: a.sizes.comfortable }).click()
  // The preview is the phone's, the window stays a computer's.
  const save = card.getByRole("button", { name: en.common.save, exact: true })
  await expect.poll(async () => (await save.boundingBox())!.height).toBeCloseTo(36, 0)
  const previewed = card.locator('[data-mode="light"] [data-slot="button"][data-size="default"]')
  await expect.poll(async () => (await previewed.boundingBox())!.height).toBeCloseTo(40, 0)

  await save.click()
  await expect(page.getByText(en.platformSettings.updated)).toBeVisible()
  expect(sent).toEqual([
    {
      ...appearance(),
      base: { preset: "neutral", light: null, dark: null },
      theme: { preset: "neutral", light: null, dark: null },
      chart: { preset: "cyan", light: null, dark: null },
      controlSize: { preset: "default", px: null },
      tableRowHeight: { preset: "default", px: null },
      card: { preset: "custom", light: "#0f172a", dark: "#171717" },
      cardBorder: null,
      sidebar: null,
      sidebarActive: null,
      controlSizeTablet: null,
      controlSizePhone: { preset: "comfortable", px: null },
      tableRowHeightTablet: null,
      tableRowHeightPhone: null,
    },
  ])
  await page.reload()
  await expect.poll(async () => (await seen(title)).back).toBe("#0f172a")
  await page.setViewportSize({ width: 390, height: 844 })
  await expect.poll(async () => (await save.boundingBox())!.height).toBeCloseTo(40, 0)
})

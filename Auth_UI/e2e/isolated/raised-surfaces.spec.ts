import { expect, test, type Locator, type Page } from "@playwright/test"

import { buildThemeVars } from "../../packages/ui/src/theme/build-theme"
import { toThemeConfig } from "../../packages/ui/src/theme/theme-config"
import { ar } from "../../packages/i18n/src/locales/ar"
import {
  BORDER,
  DARK,
  PALE,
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
 * OI-352 in the console, in the production build: tables, the selected tab and
 * whatever opens over the page wear the cards' colour, the cards' border is a
 * choice, and a chart is drawn in the colour that was chosen. Read from the
 * painted element, in Arabic, over a table (painted as a card) and over the page.
 */

type Mode = "light" | "dark"
const MODES = ["light", "dark"] as const
const TONES = { pale: PALE, dark: DARK } as const
const chosen = (tone: keyof typeof TONES) => appearance({ card: custom(TONES[tone]), cardBorder: custom(BORDER) })

const AT = "2026-10-23T16:35:00Z"
const ID = (n: number) => `${n}`.repeat(8) + "-1111-1111-1111-111111111111"
const person = (n: number, name: string, more: object = {}) => ({
  id: ID(n),
  email: `person${n}@example.test`,
  displayName: name,
  status: "Active",
  accountType: "Team",
  emailConfirmed: true,
  createdAt: AT,
  isDeleted: false,
  roleNames: ["Agent", "Editor", "Reader"],
  allowedActions: Object.fromEntries(
    ["update", "lock", "unlock", "activate", "deactivate", "delete", "permanentDelete"].map((name) => [name, true])
  ),
  ...more,
})
const PEOPLE = [
  person(1, "Ada Lovelace"),
  person(2, "Alan Turing", { status: "Locked" }),
  person(3, "Grace Hopper", { status: "Inactive" }),
  person(4, "Joan Clarke", { isDeleted: true }),
]
const DAYS = Array.from({ length: 30 }, (_, index) =>
  new Date(Date.now() - index * 86_400_000).toISOString().slice(0, 10)
)

async function install(
  page: Page,
  mode: Mode,
  theme: object,
  {
    users = "all",
    application,
    language = "ar",
    permissions = ["*"],
  }: {
    users?: "all" | "none" | "fail" | "wait"
    application?: object
    language?: "ar" | "en"
    permissions?: string[]
  } = {}
) {
  await page.setViewportSize({ width: 1440, height: 1000 })
  await page.addInitScript((value) => localStorage.setItem("theme", value), mode)
  const branding = { platformName: "Isolated Platform", theme, staySignedInOffered: true }
  await installAuthenticatedApi(
    page,
    permissions,
    async (route, url) => {
      const path = url.pathname.toLowerCase()
      if (path === "/api/v1/users") {
        if (users === "wait") return new Promise(() => {})
        if (users === "fail") await route.fulfill({ status: 500, json: {} })
        else {
          const rows = users === "all" ? PEOPLE : []
          await fulfillJson(route, { users: rows, totalCount: rows.length, totalPages: 1 })
        }
      } else if (path === "/api/v1/dashboard/user-stats") {
        await fulfillJson(route, {
          totalUsers: 100,
          byStatus: [
            { status: "Active", count: 40 },
            { status: "Pending", count: 30 },
            { status: "Locked", count: 20 },
            { status: "Inactive", count: 10 },
          ],
          signupsPerDay: DAYS.map((date, index) => ({ date, count: 3 + (index % 5) })),
          usersByOrganization: [{ organizationName: "Example", count: 12 }],
          totalActiveMemberships: 12,
          cohortCreated: 30,
          cohortEmailConfirmed: 20,
          cohortLoggedIn: 10,
        })
      } else if (path === `/api/v1/applications/${ID(5)}`) {
        await fulfillJson(route, {
          id: ID(5),
          name: "Example CRM",
          code: "crm",
          isActive: true,
          themeEnabled: Boolean(application),
          theme: application ?? null,
        })
      } else if (path === "/api/v1/dashboard/auth-stats") {
        await fulfillJson(route, {
          days: 30,
          loginsPerDay: DAYS.map((date) => ({ date, successCount: 8, failureCount: 4 })),
          activeUsersPerDay: DAYS.map((date, index) => ({ date, count: 3 + (index % 5) })),
          windowSuccessCount: 240,
          windowFailureCount: 120,
        })
      } else if (path === "/api/v1/webhookkeys") {
        await fulfillJson(route, [{ id: ID(6), name: "Example hook", isActive: true, createdAt: AT }])
      } else if (path === "/api/v1/notification-types" || path === "/api/v1/roles") {
        await fulfillJson(route, [])
      } else if (path === "/api/v1/admin/platform-settings") {
        await fulfillJson(route, branding)
      } else {
        await fulfillJson(route, { items: [], users: [], series: [], totalCount: 0, totalPages: 0 })
      }
      return true
    },
    { preferredLanguage: language, branding }
  )
}

/** The appearance's own tokens in a mode, as they are on the screen. */
async function tokens(page: Page, theme: object, mode: Mode, ...names: string[]) {
  const vars = buildThemeVars(toThemeConfig(theme))
  return Promise.all(names.map((name) => onScreen(page, { ...vars.light, ...vars[mode] }[name])))
}

const table = (page: Page) => page.locator('[data-slot="table-container"]')
/** The frame around the table that scrolls. */
const frame = (page: Page) => table(page).locator("xpath=..")
const rowOf = (page: Page, name: string) => page.getByRole("row").filter({ hasText: name })
/** The colour of an element's lower line, on white. */
const lineUnder = (page: Page, locator: Locator) =>
  locator
    .evaluate((element) => getComputedStyle(element).borderBottomColor)
    .then((colour) => onScreen(page, "#ffffff", colour))
/** Until nothing moves: an animation that is cut off rejects, and is over as well. */
const settled = (page: Page) =>
  page.evaluate(() => Promise.allSettled(document.getAnimations().map((animation) => animation.finished)))

/** The colour of a side panel's one line, which stands on the edge that meets the page. */
async function lineAtThePage(panel: Locator, side: "left" | "right") {
  const drawn = await panel.evaluate((element) => {
    const { left, right } = element.getBoundingClientRect()
    const style = getComputedStyle(element)
    return {
      gaps: [Math.round(left), Math.round(document.documentElement.clientWidth - right)],
      widths: [style.borderLeftWidth, style.borderRightWidth],
      colours: [style.borderLeftColor, style.borderRightColor],
    }
  })
  // The edge with no room beside it is the window's; the other meets the page.
  const [outer, inner] = side === "left" ? [0, 1] : [1, 0]
  expect(drawn.gaps[outer]).toBe(0)
  expect(drawn.gaps[inner]).toBeGreaterThan(400)
  expect([drawn.widths[outer], drawn.widths[inner]], `the edges of a panel on the ${side}`).toEqual(["0px", "1px"])
  return drawn.colours[inner]
}

for (const language of ["ar", "en"] as const) {
  test(`the side menu's line stands where it meets the page, open and collapsed: ${language}`, async ({ page }) => {
    await install(page, "light", appearance(), { language })
    await page.goto("/users")
    const menu = page.locator('[data-slot="sidebar-container"]')
    const side = language === "ar" ? "right" : "left"
    await expect(menu).toHaveAttribute("data-side", side)
    for (const width of [256, 56]) {
      await expect.poll(async () => Math.round((await menu.boundingBox())?.width ?? 0)).toBe(width)
      await lineAtThePage(menu, side)
      await page.locator('[data-slot="sidebar-trigger"]').click()
    }
  })
}

for (const mode of MODES) {
  for (const tone of ["pale", "dark"] as const) {
    const theme = chosen(tone)
    const card = TONES[tone][mode]

    test(`a table and its tabs on a ${tone} card (${mode})`, async ({ page }, testInfo) => {
      await install(page, mode, theme)
      await page.goto("/users?includeDeleted=1")
      const row = rowOf(page, "Alan Turing")
      const [text, secondary] = await tokens(page, theme, mode, "card-foreground", "card-muted-foreground")

      const parts = {
        "a header": page.getByRole("columnheader").nth(1).locator("button, div").first(),
        "a link": page.getByRole("link", { name: "Ada Lovelace" }).locator("p"),
        "a text": page.getByRole("cell", { name: "person2@example.test" }),
        "a date": row.getByText("—", { exact: true }),
        "a line badge": page.locator('[data-slot="badge"][data-variant="outline"]').first(),
      }
      for (const [name, part] of Object.entries(parts)) {
        await expect.poll(async () => (await seen(part)).back, name).toBe(card)
        const { ratio, text: ink } = await seen(part)
        expect(ratio, name).toBeGreaterThanOrEqual(4.5)
        expect([text, secondary], name).toContain(ink)
      }
      for (const variant of ["default", "secondary", "destructive"]) {
        const badge = page.locator(`table [data-slot="badge"][data-variant="${variant}"]`).first()
        expect((await seen(badge)).ratio, `a ${variant} badge`).toBeGreaterThanOrEqual(4.5)
      }

      // The header stays opaque over the rows that pass under it.
      const header = page.locator('[data-slot="table-header"]')
      expect(await header.evaluate((element) => getComputedStyle(element).position)).toBe("sticky")
      expect(await onScreen(page, "#ff00ff", await header.evaluate((e) => getComputedStyle(e).backgroundColor))).toBe(card)

      // The border is the frame's, and reaches neither the lines between rows nor the fields.
      expect(await outline(frame(page))).toBe(BORDER[mode])
      const inner = await lineUnder(page, page.locator("tbody tr").first())
      expect(inner).not.toBe(BORDER[mode])
      expect(await lineUnder(page, page.getByPlaceholder(ar.users.searchPlaceholder))).not.toBe(BORDER[mode])

      // The page around the table keeps the base colour.
      const heading = await seen(page.getByRole("heading", { level: 1 }))
      expect([heading.back, heading.text]).toEqual(await tokens(page, theme, mode, "background", "foreground"))

      // A row under the pointer, a selected one, and a column another is being dropped on.
      const mail = row.getByRole("cell").nth(2)
      await mail.hover()
      await expect.poll(async () => (await seen(mail)).back, "hovered").not.toBe(card)
      expect((await seen(mail)).ratio, "hovered").toBeGreaterThanOrEqual(4.5)
      await page.mouse.move(0, 0)
      await row.evaluate((element) => element.setAttribute("data-state", "selected"))
      await expect.poll(async () => (await seen(mail)).back, "selected").not.toBe(card)
      expect((await seen(mail)).ratio, "selected").toBeGreaterThanOrEqual(4.5)
      await row.evaluate((element) => element.removeAttribute("data-state"))
      const transfer = await page.evaluateHandle(() => new DataTransfer())
      await page.locator("th [draggable=true]").nth(1).dispatchEvent("dragstart", { dataTransfer: transfer })
      const target = page.locator("th").nth(3)
      await expect.poll(async () => (await seen(target)).back, "a drop target").not.toBe(card)
      expect((await seen(target.locator("button, div").first())).ratio, "a drop target").toBeGreaterThanOrEqual(4.5)
      await page.locator("th [draggable=true]").nth(1).dispatchEvent("dragend")

      // The selected tab: the card's colour and text, and it keeps both under the pointer.
      const selected = page.getByRole("tab", { selected: true })
      for (const act of ["at rest", "under the pointer"]) {
        if (act !== "at rest") await selected.hover()
        await settled(page)
        const tab = await seen(selected)
        expect([tab.back, tab.text], act).toEqual([card, text])
      }
      await page.mouse.move(0, 0)
      await expectReadable(page)
      await page.screenshot({ path: testInfo.outputPath(`table-${tone}-${mode}.png`) })
    })

    test(`a table with no rows to show on a ${tone} card (${mode})`, async ({ page }) => {
      for (const users of ["wait", "none", "fail"] as const) {
        await page.unrouteAll({ behavior: "ignoreErrors" })
        await install(page, mode, theme, { users })
        await page.goto("/users?q=someone")
        if (users === "wait") {
          const bone = table(page).locator('[data-slot="skeleton"]').first()
          await expect(bone).toBeVisible()
          expect((await seen(bone)).back, "a row that loads").not.toBe(card)
          continue
        }
        const title = table(page).locator('[data-slot="empty-title"]')
        await expect(title).toBeVisible()
        expect((await seen(title)).back, users).toBe(card)
        const button = table(page).locator('[data-slot="empty"]').getByRole("button")
        if (users === "fail") expect((await seen(button)).ratio, "the way on").toBeGreaterThanOrEqual(4.5)
        await expectReadable(page, '[data-slot="table-container"]')
      }
    })

    test(`a menu inside a menu wears the ${tone} card too, and so does a group's title (${mode})`, async ({ page }) => {
      // The console's one: a saved view that its reader cannot open, and can still edit or delete.
      const view = { id: ID(7), name: "Example view", query: `applicationId=${ID(5)}`, layout: "{}", isMine: true }
      await install(page, mode, theme, { permissions: ["users:read", "users:manage"] })
      await page.route(/\/api\/v1\/users\/views$/i, (route) => fulfillJson(route, [view]))
      await page.goto("/users")
      await page.getByRole("button", { name: ar.users.views.title }).click()
      await page.getByRole("menuitem", { name: view.name }).click()
      const inner = page.locator('[data-slot="dropdown-menu-sub-content"]')
      await expect(inner).toBeVisible()
      await settled(page)
      const [text] = await tokens(page, theme, mode, "card-foreground")
      const item = await seen(inner.getByRole("menuitem", { name: ar.users.views.edit }))
      expect([item.back, item.text, await outline(inner)]).toEqual([card, text, BORDER[mode]])
      expect((await seen(page.getByText(ar.users.views.mine, { exact: true }))).back, "a group's title").toBe(card)
      await expectReadable(page, '[role="menu"]')
    })

    test(`menus and lists over a ${tone} table and over the page (${mode})`, async ({ page }, testInfo) => {
      await install(page, mode, theme)
      await page.goto("/users?includeDeleted=1&status=active")
      const [text] = await tokens(page, theme, mode, "card-foreground")
      /** An opened surface: the card's colour under each of its parts, the border around it, every text readable. */
      const expectRaised = async (surface: Locator, plain: Locator) => {
        await expect(plain).toBeVisible()
        await settled(page)
        const inside = await seen(plain)
        expect([inside.back, inside.text]).toEqual([card, text])
        expect(await outline(surface)).toBe(BORDER[mode])
      }

      // A row's menu.
      await rowOf(page, "Ada Lovelace").getByRole("button", { name: ar.common.actions }).click()
      const menu = page.getByRole("menu")
      const items = menu.getByRole("menuitem")
      await expectRaised(menu, items.nth(1))
      await expectReadable(page, '[role="menu"]')
      const separator = menu.locator('[role="separator"]').first()
      const line = (await seen(separator)).back
      expect(line, "a line in a menu").not.toBe(card)
      expect(line, "a line in a menu").not.toBe(BORDER[mode])
      await page.screenshot({ path: testInfo.outputPath(`menu-${tone}-${mode}.png`) })
      const remove = menu.getByRole("menuitem", { name: ar.common.delete })
      expect((await seen(remove)).ratio, "delete").toBeGreaterThanOrEqual(4.5)
      for (const item of [items.nth(1), remove]) {
        await item.hover()
        await expect.poll(async () => (await seen(item)).back, "under the pointer").not.toBe(card)
        expect((await seen(item)).ratio, "under the pointer").toBeGreaterThanOrEqual(4.5)
      }
      // One that cannot be pressed keeps the card's text, fainter.
      await items.nth(2).evaluate((element) => element.setAttribute("data-disabled", ""))
      expect((await seen(items.nth(2))).text).toBe(text)
      // The browser's own list of options, as native-select.tsx colours it.
      await page.evaluate(() =>
        document.body.insertAdjacentHTML(
          "beforeend",
          '<select class="[&>option]:bg-popover [&>option]:text-popover-foreground"><option id="option">x</option></select>'
        )
      )
      const option = await seen(page.locator("#option"))
      expect([option.back, option.text]).toEqual([card, text])
      await page.locator("select:has(#option)").evaluate((element) => element.remove())
      await page.keyboard.press("Escape")

      // The columns' menu, over the page, with its ticks.
      await page.getByRole("button", { name: ar.common.columns }).click()
      const columns = page.locator('[data-slot="popover-content"], [role="menu"]').last()
      await expect(columns).toBeVisible()
      await settled(page)
      expect(await outline(columns)).toBe(BORDER[mode])
      await expectReadable(page, '[data-slot="popover-content"], [role="menu"]')
      await page.keyboard.press("Escape")

      // The command list of a filter: its field, its options, the ticked one, the line and the way to clear.
      await page.getByRole("button", { name: ar.common.status }).first().click()
      const list = page.locator('[data-slot="popover-content"]')
      await expectRaised(list, list.getByRole("option", { name: ar.common.inactive }))
      const field = await seen(list.locator("input"))
      expect(field.ratio, "a field in a popover").toBeGreaterThanOrEqual(4.5)
      await list.getByRole("option", { name: ar.common.locked }).hover()
      await expectReadable(page, '[data-slot="popover-content"]')
      await page.keyboard.press("Escape")

      // A list of choices: how many rows a page has.
      await page.getByRole("combobox").last().click()
      const options = page.getByRole("listbox")
      await expectRaised(options, options.getByRole("option", { selected: false }).last())
      await expectReadable(page, '[role="listbox"]')
      await page.keyboard.press("Escape")

      // A date's popover, with a day under the pointer.
      await page.getByRole("button", { name: ar.users.filters.more }).click()
      await page.getByRole("button", { name: ar.users.filters.created }).first().click()
      const dates = page.locator('[data-slot="popover-content"]')
      const day = dates.getByRole("gridcell").filter({ hasText: /./ }).nth(12).getByRole("button")
      await expectRaised(dates, day)
      await day.hover()
      await expect.poll(async () => (await seen(day)).ratio, "a day under the pointer").toBeGreaterThanOrEqual(4.5)
      await expectReadable(page, '[data-slot="popover-content"]')
      await page.screenshot({ path: testInfo.outputPath(`dates-${tone}-${mode}.png`) })
    })

    test(`a dialog, a question, a side sheet and the command list on a ${tone} card (${mode})`, async ({ page }, testInfo) => {
      await install(page, mode, theme)
      await page.goto("/users")
      const [text, secondary] = await tokens(page, theme, mode, "card-foreground", "card-muted-foreground")
      const row = rowOf(page, "Ada Lovelace")
      const act = async (name: string) => {
        await row.getByRole("button", { name: ar.common.actions }).click()
        await page.getByRole("menuitem", { name, exact: true }).click()
      }
      const expectWindow = async (window: Locator, slot: string) => {
        await expect(window).toBeVisible()
        await settled(page)
        const title = await seen(window.locator(`[data-slot="${slot}-title"]`))
        expect([title.back, title.text], slot).toEqual([card, text])
        const role = await window.getAttribute("role")
        await expectReadable(page, `[role="${role}"]`)
        await page.screenshot({ path: testInfo.outputPath(`${slot}-${tone}-${mode}.png`) })
      }

      await page.getByRole("button", { name: ar.users.newUser }).click()
      const dialog = page.getByRole("dialog")
      await expectWindow(dialog, "dialog")
      expect(await outline(dialog)).toBe(BORDER[mode])
      // A field keeps a line of its own, and an error under it reads.
      const field = dialog.getByRole("textbox").first()
      expect(await lineUnder(page, field)).not.toBe(BORDER[mode])
      await dialog.locator('button[type="submit"]').click()
      const error = dialog.locator("p.text-destructive, div.text-destructive").first()
      await expect(error).toBeVisible()
      const { back, ratio } = await seen(error)
      expect([back, ratio >= 4.5], "an error in a dialog").toEqual([card, true])
      await page.keyboard.press("Escape")
      await expect(dialog).toBeHidden()

      await act(ar.common.delete)
      const question = page.getByRole("alertdialog")
      await expectWindow(question, "alert-dialog")
      expect(await outline(question)).toBe(BORDER[mode])
      expect((await seen(question.locator('[data-slot="alert-dialog-description"]'))).text).toBe(secondary)
      await page.keyboard.press("Escape")
      await expect(question).toBeHidden()

      await page.goto("/webhook-keys")
      await rowOf(page, "Example hook").getByRole("cell").first().click()
      const sheet = page.locator('[data-slot="sheet-content"]')
      await expectWindow(sheet, "sheet")
      // One line; the edge it stands on has a test of its own.
      const sides = await sheet.evaluate((element) => {
        const { borderLeftWidth, borderLeftColor, borderRightWidth, borderRightColor } = getComputedStyle(element)
        return [borderLeftWidth !== "0px" ? borderLeftColor : null, borderRightWidth !== "0px" ? borderRightColor : null]
      })
      const lines = sides.filter((colour): colour is string => colour !== null)
      expect(await Promise.all(lines.map((colour) => onScreen(page, colour)))).toEqual([BORDER[mode]])
      await page.keyboard.press("Escape")
      await expect(sheet).toBeHidden()

      await page.keyboard.press("Control+k")
      const palette = page.getByRole("dialog")
      const option = palette.getByRole("option").last()
      await expect(option).toBeVisible()
      await settled(page)
      expect((await seen(option)).back, "the command list").toBe(card)
      await expectReadable(page, '[role="dialog"]')
      await page.screenshot({ path: testInfo.outputPath(`command-${tone}-${mode}.png`) })
    })

    test(`the notifications pages' strip, and tabs in a card, on a ${tone} card (${mode})`, async ({ page }) => {
      await install(page, mode, theme)
      const [text] = await tokens(page, theme, mode, "card-foreground")
      const expectSelected = async (selected: Locator) => {
        await expect(selected).toBeVisible()
        for (const hovered of [false, true]) {
          if (hovered) await selected.hover()
          await settled(page)
          const { back, text: ink } = await seen(selected)
          expect([back, ink], hovered ? "under the pointer" : "at rest").toEqual([card, text])
        }
        await page.mouse.move(0, 0)
      }
      await page.goto("/notifications/templates")
      await expectSelected(page.locator('[data-slot="tabs-list"] a[aria-current="page"]'))
      await expectReadable(page, '[data-slot="tabs-list"]')
      await page.goto("/?tab=apps")
      await expectSelected(page.locator('[data-slot="card"] [data-slot="tabs-list"]').getByRole("tab", { selected: true }))
    })
  }

  test(`a chosen border alone: the outline of all that is painted as a card, and of nothing inside (${mode})`, async ({ page }) => {
    const theme = appearance({ cardBorder: custom(BORDER) })
    await install(page, mode, theme)
    await page.goto("/users")
    await expect(page.getByRole("link", { name: "Ada Lovelace" })).toBeVisible()
    expect(await outline(frame(page))).toBe(BORDER[mode])
    const { border } = { ...SHIPPED.light, ...SHIPPED[mode] }
    const cardColour = { ...SHIPPED.light, ...SHIPPED[mode] }.card
    expect(await lineUnder(page, page.locator("tbody tr").first())).toBe(await onScreen(page, "#ffffff", border))
    expect((await seen(page.locator("tbody td").nth(1))).back).toBe(await onScreen(page, cardColour))
    await page.goto("/")
    const cards = page.locator('[data-slot="card"]')
    await expect(cards.first()).toBeVisible()
    for (const card of await cards.all()) expect(await outline(card)).toBe(BORDER[mode])

    // A card's own lines and fields, and the editor's tiles, each in the border of its own mode.
    await page.goto("/admin/platform-settings?tab=appearance")
    const inner = page.locator('[data-slot="card"] [data-slot="field-separator"] [data-slot="separator"]').first()
    await expect(inner).toBeVisible()
    expect((await seen(inner)).back).toBe(await onScreen(page, cardColour, border))
    for (const own of MODES) {
      const preview = page.locator(`[data-appearance-scope] [data-mode="${own}"], [data-appearance-scope][data-mode="${own}"]`)
      expect(await outline(preview.locator(".bg-card").first()), `${own} tile`).toBe(BORDER[own])
    }
  })

  // Written in the page's tokens, as each line was before either choice existed.
  for (const language of ["ar", "en"] as const) for (const border of ["chosen", "unchosen"] as const) {
    test(`a side sheet's line stands where it meets the page: ${language}, border ${border} (${mode})`, async ({ page }) => {
      await install(page, mode, border === "chosen" ? appearance({ cardBorder: custom(BORDER) }) : appearance(), { language })
      await page.goto("/webhook-keys")
      await rowOf(page, "Example hook").getByRole("cell").first().click()
      const sheet = page.locator('[data-slot="sheet-content"]')
      await expect(sheet).toHaveAttribute("data-side", language === "ar" ? "left" : "right")
      const line = border === "chosen" ? BORDER[mode] : await onScreen(page, { ...SHIPPED.light, ...SHIPPED[mode] }.border)
      // A row's sheet opens on the end side and the others on the right, in every language: both sides.
      for (const side of ["left", "right"] as const) {
        await sheet.evaluate((element, value) => element.setAttribute("data-side", value), side)
        await settled(page)
        expect(await onScreen(page, await lineAtThePage(sheet, side))).toBe(line)
      }
    })
  }

  test(`with nothing chosen, every outline and colour is what it was (${mode})`, async ({ page }) => {
    await install(page, mode, appearance())
    const { background, foreground, border, card, popover, "popover-foreground": popoverText } = {
      ...SHIPPED.light,
      ...SHIPPED[mode],
    }
    const ring = await onScreen(page, background, faint(foreground, mode === "light" ? 5 : 10))
    await page.goto("/users")
    await expect(page.getByRole("link", { name: "Ada Lovelace" })).toBeVisible()
    expect(await outline(frame(page)), "a table's frame").toBe(await onScreen(page, background, border))
    // The table alone is new: in dark mode it is as light as the cards are.
    for (const part of [page.locator("th").nth(1), page.locator("tbody td").nth(1)]) {
      expect((await seen(part)).back).toBe(await onScreen(page, card))
    }
    const selected = page.getByRole("tab", { selected: true })
    const pill = await seen(selected)
    expect([pill.back, pill.text]).toEqual(await tokens(page, appearance(), mode, "card", "card-foreground"))

    const row = rowOf(page, "Ada Lovelace")
    await row.getByRole("button", { name: ar.common.actions }).click()
    const menu = page.getByRole("menu")
    await settled(page)
    const item = await seen(menu.getByRole("menuitem").nth(1))
    expect([item.back, item.text]).toEqual([await onScreen(page, popover), await onScreen(page, popoverText)])
    expect(await outline(menu), "a menu").toBe(ring)
    await menu.getByRole("menuitem", { name: ar.common.delete }).click()
    const question = page.getByRole("alertdialog")
    await expect(question).toBeVisible()
    await settled(page)
    expect(await outline(question), "a question").toBe(ring)
    await page.goto("/")
    const cards = page.locator('[data-slot="card"]')
    await expect(cards.first()).toBeVisible()
    expect(await outline(cards.first()), "a card").toBe(ring)
  })

  // The preview is drawn inside the console's own card, whose border is chosen.
  for (const look of ["a chosen card", "nothing chosen"] as const) {
    test(`the editor's table, menu and chart stand on the card's colour, as the pages' do: ${look} (${mode})`, async ({ page }) => {
      const theme = look === "a chosen card" ? chosen("dark") : appearance()
      await install(page, mode, theme)
      await page.goto("/admin/platform-settings?tab=appearance")
      for (const own of MODES) {
        const tile = page.locator(`[data-appearance-scope] [data-mode="${own}"]`)
        const item = tile.getByText(ar.platformSettings.appearance.previewMenuItem, { exact: true })
        await expect(item).toBeVisible()
        const [ground, line] = await tokens(page, theme, own, "card", "border")
        const samples = {
          table: [tile.locator('[data-slot="table-container"]'), frame(page).and(tile.locator("*"))],
          menu: [item.locator("xpath=.."), item.locator("xpath=..")],
          chart: [tile.locator(".bg-chart-2").locator("xpath=.."), tile.locator(".bg-chart-2").locator("xpath=..")],
        }
        for (const [name, [painted, outlined]] of Object.entries(samples)) {
          expect((await seen(painted)).back, `${own}: the ${name}'s ground`).toBe(ground)
          if (look === "a chosen card") expect(await outline(outlined), `${own}: the ${name}'s outline`).toBe(BORDER[own])
        }
        if (look === "nothing chosen" && own === "light") expect(await outline(samples.table[1]), "the table's frame").toBe(line)
      }
    })
  }

  test(`an application's preview wears its own border, and none of the platform's (${mode})`, async ({ page }) => {
    const a = ar.platformSettings.appearance
    await install(page, mode, chosen("pale"), { application: appearance() })
    await page.goto(`/applications/${ID(5)}?tab=appearance`)
    const tile = (own: Mode) => page.locator(`[data-appearance-scope] [data-mode="${own}"], [data-appearance-scope][data-mode="${own}"]`)
    const inner = (own: Mode) => tile(own).locator(".bg-card").first()
    await expect(inner(mode)).toBeVisible()
    for (const own of MODES) {
      const { background, foreground } = { ...SHIPPED.light, ...SHIPPED[own] }
      expect(await outline(inner(own)), `${own}, automatic`).toBe(await onScreen(page, background, faint(foreground, 10)))
    }
    // A colour of one's own starts from what was on the screen, and only the edited mode moves from it.
    const before = await outline(inner("dark"))
    await page.getByRole("combobox", { name: a.cardBorder }).click()
    await page.getByRole("option", { name: a.custom, exact: true }).click()
    await page.locator("#appearance-cardBorder-light").fill("#7e22ce")
    await expect.poll(() => outline(inner("light"))).toBe("#7e22ce")
    // To one step of 255: the browser lays the veil, the picker holds the colour it makes.
    const channels = (hex: string) => [1, 3, 5].map((at) => parseInt(hex.slice(at, at + 2), 16))
    const [was, is] = [before, await outline(inner("dark"))].map(channels)
    expect(Math.max(...was.map((value, index) => Math.abs(value - is[index]))), `${was}, then ${is}`).toBeLessThanOrEqual(1)
  })
}

/** What each of these marks is filled or drawn with, as painted, in their order: read at once, a chart redraws as it grows. */
const paints = async (page: Page, marks: Locator, property: "fill" | "stroke" | "backgroundColor") => {
  const colours = await marks.evaluateAll((all, name) => all.map((mark) => getComputedStyle(mark)[name]), property)
  const drawn = [...new Set(colours)]
  const screen = await Promise.all(drawn.map((colour) => onScreen(page, colour)))
  return colours.map((colour) => screen[drawn.indexOf(colour)])
}

for (const mode of MODES) {
  for (const [tone, colours] of [
    ["dark", { light: "#312e81", dark: "#1e40af" }],
    ["pale", { light: "#fbcfe8", dark: "#fef9c3" }],
  ] as const) {
    test(`charts are drawn in the ${tone} colour that was chosen (${mode})`, async ({ page }, testInfo) => {
      const theme = appearance({ chart: custom(colours) })
      await install(page, mode, theme)
      await page.goto("/?tab=people")
      // One measure: every bar is the chosen colour itself.
      const share = page.locator('[data-slot="card"]').filter({ hasText: ar.dashboard.usersByStatus }).first()
      const single = page.locator('[data-slot="card"]').filter({ hasNotText: ar.dashboard.usersByStatus })
      const bars = single.locator(".recharts-bar-rectangle path")
      await expect.poll(() => bars.count(), "bars to look at").toBeGreaterThan(20)
      await expect.poll(async () => new Set(await paints(page, bars, "fill"))).toEqual(new Set([colours[mode]]))

      // Ordered classes: the chosen colour first, then steps from it, the legend's dots the same.
      const steps = await tokens(page, theme, mode, "chart-2", "chart-3", "chart-4", "chart-5")
      expect(steps[0]).toBe(colours[mode])
      expect(new Set(steps).size).toBe(4)
      await expect.poll(() => paints(page, share.locator(".recharts-bar-rectangle path"), "fill")).toEqual(steps)
      expect(await paints(page, share.locator("li > span[aria-hidden]"), "backgroundColor")).toEqual(steps)
      for (const pill of await share.locator('li [data-slot="badge"]').all()) {
        expect((await seen(pill)).ratio, "a pill of the legend").toBeGreaterThanOrEqual(4.5)
      }
      await page.screenshot({ path: testInfo.outputPath(`charts-${tone}-${mode}.png`), fullPage: true })

      // The overview's lines too; refused sign-ins stay the error red beside the chosen colour.
      await page.goto("/")
      const [red] = await tokens(page, theme, mode, "destructive")
      const curves = page.locator(".recharts-area-curve")
      await expect.poll(async () => new Set(await paints(page, curves, "stroke"))).toEqual(new Set([colours[mode]]))
      const marks = page.locator(".recharts-bar-rectangle path")
      await expect.poll(async () => new Set(await paints(page, marks, "fill"))).toEqual(new Set([colours[mode], red]))

      // The dot beside the choice is the colour its charts are drawn in, a shipped one's too.
      await page.goto("/admin/platform-settings?tab=appearance")
      const picker = page.getByRole("combobox", { name: ar.platformSettings.appearance.chart })
      await picker.click()
      const rose = buildThemeVars(toThemeConfig(appearance({ chart: { preset: "rose" } })))[mode]["chart-2"]
      const dot = page.getByRole("option", { name: "Rose", exact: true }).locator("span[aria-hidden]").first()
      expect(await paints(page, dot, "backgroundColor")).toEqual([await onScreen(page, rose)])
    })
  }

  // A base of one's own: the red of errors and the gray of fills come from it.
  for (const [tone, colour] of [["mid-blue", "#27496d"], ["cream", "#fdf4dc"]] as const) {
    test(`errors and badges read on a ${tone} page (${mode})`, async ({ page }) => {
      const base = { light: colour, dark: colour }
      await install(page, mode, appearance({ base: custom(base), theme: { preset: "blue" } }))
      await page.goto("/users?includeDeleted=1")
      const badge = page.locator('table [data-slot="badge"][data-variant="secondary"]').first()
      await expect(badge).toBeVisible()
      expect((await seen(badge)).ratio, "a secondary badge").toBeGreaterThanOrEqual(4.5)
      // The gray of the page, not a theme's: it is as light or dark as the page is.
      const [muted, secondary] = await tokens(page, appearance({ base: custom(base) }), mode, "muted", "secondary")
      expect([secondary, (await seen(badge)).back]).toEqual([muted, muted])
      // Error text on the page itself: a refused sign-out, a field, a failed load all write it in this token.
      await page.locator("h1").evaluate((element) => {
        element.insertAdjacentHTML(
          "afterend",
          '<p id="error" class="text-destructive">x</p><p id="tint" class="bg-destructive/10 text-destructive dark:bg-destructive/20">x</p>'
        )
      })
      const error = await seen(page.locator("#error"))
      expect(error.back).toBe(colour)
      expect(error.ratio, "error text on the page").toBeGreaterThanOrEqual(4.5)
      expect((await seen(page.locator("#tint"))).ratio, "a destructive button").toBeGreaterThanOrEqual(4.5)
    })
  }
}

import { expect, test, type Locator, type Page } from "@playwright/test"

import { fulfillJson, installAuthenticatedApi } from "./mock-authenticated-api"

/**
 * A table is wider than a phone and scrolls sideways. What it says instead of rows, and the button
 * under it, are read without scrolling: cut at the edge, a way on nobody sees is no way on.
 */

// Headless Chromium hides scrollbars, and one of the faults here is a scrollbar.
test.use({ launchOptions: { ignoreDefaultArgs: ["--hide-scrollbars"] } })

async function openUsers(
  page: Page,
  language: "en" | "ar",
  fails = false,
  viewport = { width: 390, height: 844 }
) {
  await page.setViewportSize(viewport)
  await installAuthenticatedApi(
    page,
    ["users:read"],
    async (route, url) => {
      if (url.pathname.toLowerCase() !== "/api/v1/users") return false
      if (fails) {
        await route.fulfill({ status: 500, json: {} })
        return true
      }
      const team = url.searchParams.get("accountType") === "1"
      await fulfillJson(route, {
        users: [],
        totalCount: team ? 0 : 1,
        totalPages: 1,
      })
      return true
    },
    { preferredLanguage: language }
  )
  await page.goto("/users?q=someone")
}

async function expectInsideTheTable(page: Page, element: Locator) {
  await expect(element).toBeVisible()
  const table = page.locator('[data-slot="table-container"]')
  // The table has to be the wider one, or there is nothing here to get wrong.
  expect(
    await table.evaluate((box) => box.scrollWidth - box.clientWidth)
  ).toBeGreaterThan(50)
  const [outer, inner] = [
    await table.boundingBox(),
    await element.boundingBox(),
  ]
  expect(inner!.x).toBeGreaterThanOrEqual(outer!.x)
  expect(inner!.x + inner!.width).toBeLessThanOrEqual(outer!.x + outer!.width)
}

for (const [language, way, retry] of [
  ["en", /Users/, "Retry"],
  ["ar", /المستخدمون/, "إعادة المحاولة"],
] as const) {
  test(`${language}: an empty table shows its message and its button whole`, async ({
    page,
  }) => {
    await openUsers(page, language)
    const empty = page.locator('[data-slot="empty"]')

    await expectInsideTheTable(page, empty.locator('[data-slot="empty-title"]'))
    await expectInsideTheTable(page, empty.getByRole("button", { name: way }))
  })

  test(`${language}: a table that failed shows its message and its button whole`, async ({
    page,
  }) => {
    await openUsers(page, language, true)
    const empty = page.locator('[data-slot="empty"]')

    await expectInsideTheTable(page, empty.locator('[data-slot="empty-title"]'))
    await expectInsideTheTable(page, empty.getByRole("button", { name: retry }))
  })
}

test("a message taller than its table brings one scrollbar, not two", async ({
  page,
}) => {
  await openUsers(page, "en", false, { width: 1440, height: 560 })
  await expect(page.locator('[data-slot="empty-title"]')).toBeAttached()
  const table = page.locator('[data-slot="table-container"]')

  // The upright one has to be there, or this window is too tall to show the fault.
  expect(
    await table.evaluate((box) => box.scrollHeight - box.clientHeight)
  ).toBeGreaterThan(0)
  expect(
    await table.evaluate(
      (box) => (box as HTMLElement).offsetWidth - box.clientWidth
    )
  ).toBeGreaterThan(5)
  expect(await table.evaluate((box) => box.scrollWidth - box.clientWidth)).toBe(
    0
  )
})

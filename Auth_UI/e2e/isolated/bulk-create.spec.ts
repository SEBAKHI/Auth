import { expect, test, type Page } from "@playwright/test"

import { ar } from "../../packages/i18n/src/locales/ar"
import { expectNoShellOverflow } from "./layout-overflow"
import { fulfillJson, installAuthenticatedApi } from "./mock-authenticated-api"

/**
 * The page that adds several people (owner, 2026-12-21), on the built console, in
 * Arabic, on a computer and a phone. What only a browser decides: the list of
 * people and the passwords dialog fit the screen, the page scrolls only where its
 * content does, and the way from the users page leads here.
 *
 * Deliberate break this file must catch, seen red: an address kept on one line,
 * which the item cuts off on a phone with no scroll bar to say so.
 */

const bc = ar.users.bulkCreate
const ROLES = [
  { id: "r-app", name: "موظف المتجر", applicationId: "shop", applicationName: "المتجر", permissions: ["shop:read"], canGrant: true, isActive: true },
]

async function install(page: Page) {
  const server = { welcome: [] as unknown[], manual: [] as unknown[] }
  await installAuthenticatedApi(
    page,
    ["users:read", "users:create", "users:manage-roles", "roles:read"],
    async (route, url) => {
      const path = url.pathname.toLowerCase()
      const body = route.request().postDataJSON?.() as Record<string, unknown> | undefined
      if (path === "/api/v1/users/creation-options") {
        await fulfillJson(route, { emailSending: true, mostByHand: 20, mostWithWelcome: 100 })
        return true
      }
      if (path === "/api/v1/roles") {
        await fulfillJson(route, ROLES)
        return true
      }
      if (path === "/api/v1/users/bulk/check") {
        await fulfillJson(
          route,
          (body!.emails as string[]).map((email) => ({ email, state: email.startsWith("taken") ? "Taken" : "Available" }))
        )
        return true
      }
      if (path === "/api/v1/users/bulk/welcome" || path === "/api/v1/users/bulk") {
        const people = body!.people as unknown[]
        ;(path.endsWith("welcome") ? server.welcome : server.manual).push(body)
        await fulfillJson(route, {
          created: people.map((_, index) => ({ index, userId: `u-${index}`, roleError: null })),
          refused: [],
        })
        return true
      }
      if (path === "/api/v1/users") {
        await fulfillJson(route, { users: [], totalCount: 0, totalPages: 0 })
        return true
      }
      return false
    },
    { preferredLanguage: "ar" }
  )
  return server
}

const LONG = "a.very.long.address.of.somebody.in.the.finance.department@subsidiary.example.test"

for (const viewport of [
  { width: 1280, height: 800 },
  { width: 375, height: 667 },
]) {
  test.describe(`at ${viewport.width}px`, () => {
    test.use({ viewport })

    test("the users page leads here, and the welcome list fits the screen", async ({ page }) => {
      const server = await install(page)
      await page.goto("/users")
      await page.getByRole("link", { name: bc.open }).click()
      await expect(page).toHaveURL(/\/users\/bulk$/)
      await expect(page.locator("html")).toHaveAttribute("dir", "rtl")

      await page.getByLabel(bc.pasteLabel).fill(`رنا@example.test رنا حداد\ntaken@example.test\n${LONG} Sami Nasser`)
      await page.getByRole("button", { name: bc.check }).click()
      const list = page.getByRole("list", { name: bc.pasteLabel })
      await expect(list.getByRole("listitem")).toHaveCount(3)
      // On a phone too, each person's state is in view, not behind a scroll.
      for (const state of [bc.states.available, bc.states.taken]) {
        const badge = list.getByText(state).first()
        await badge.scrollIntoViewIfNeeded()
        await expect(badge).toBeInViewport()
      }
      await expectNoShellOverflow(page, "the welcome list")
      // Measured at the element that would cut it: a long address is shown whole, on as many lines as it takes.
      const cut = await list.getByRole("listitem").evaluateAll((items) =>
        items.filter((item) => {
          const box = item.getBoundingClientRect()
          const title = item.querySelector('[data-slot="item-title"] span')!.getBoundingClientRect()
          return title.left < box.left - 1 || title.right > box.right + 1
        }).length
      )
      expect(cut, "every address is shown whole").toBe(0)

      await page.getByRole("button", { name: bc.createWelcome.replace("{{count}}", "2") }).click()
      await expect(page.getByText(bc.welcomed.replace("{{count}}", "2"))).toBeVisible()
      expect(server.welcome).toHaveLength(1)
    })

    test("the passwords of the manual entry are shown once, inside the screen", async ({ page }) => {
      const server = await install(page)
      await page.goto("/users/bulk")
      await page.getByRole("tab", { name: bc.manualTab }).click()
      const first = page.getByRole("group", { name: bc.personNumber.replace("{{number}}", "1") })
      await first.getByLabel(ar.common.email).fill(LONG)
      await first.getByLabel(ar.users.firstName).fill("سامي")
      await first.getByLabel(ar.users.lastName).fill("ناصر")
      await expectNoShellOverflow(page, "the manual entry")
      await page.getByRole("button", { name: bc.createManual.replace("{{count}}", "1") }).click()

      const dialog = page.getByRole("dialog", { name: bc.passwordsTitle })
      await expect(dialog).toBeInViewport()
      const box = await dialog.boundingBox()
      expect(box!.x).toBeGreaterThanOrEqual(0)
      expect(box!.x + box!.width).toBeLessThanOrEqual(viewport.width)
      expect(server.manual).toHaveLength(1)
    })
  })
}

import { expect, test, type Page } from "@playwright/test"

import { ar } from "../../packages/i18n/src/locales/ar"
import { fr } from "../../packages/i18n/src/locales/fr"
import { pngOf } from "./image-bytes"
import { fulfillJson, installAuthenticatedApi } from "./mock-authenticated-api"

/**
 * OI-353 part B on the built console: an application's icon for the browser tab is a third circle
 * of its logo's dialog, framed square, saved and removed by itself; and the dialog cuts none of it
 * at a phone's width, in Arabic and in French.
 */

const APP_ID = "11111111-1111-1111-1111-111111111111"
const catalogs = { ar, fr } as const

async function openLogos(page: Page, language: keyof typeof catalogs, theme: "light" | "dark") {
  const t = catalogs[language]
  const writes: Record<string, unknown>[] = []
  const app = {
    id: APP_ID,
    code: "crm",
    name: "Example CRM",
    isActive: true,
    accessMode: "Everyone",
    logoUrl: "/isolated-logos/light.svg",
    logoUrlDark: "/isolated-logos/dark.svg",
    faviconUrl: null as string | null,
  }
  await page.addInitScript((value) => localStorage.setItem("theme", value), theme)
  await page.route("**/isolated-logos/*", (route) =>
    route.fulfill({
      contentType: "image/svg+xml",
      body: `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 80 80"><circle cx="40" cy="40" r="36" fill="#7c3aed"/></svg>`,
    })
  )
  await installAuthenticatedApi(
    page,
    ["applications:read", "applications:update"],
    async (route, url) => {
      const path = url.pathname.toLowerCase()
      if (path === "/api/v1/images") {
        await fulfillJson(route, { key: "images/tab.png", url: "http://localhost:4175/uploads/images/tab.png" })
        return true
      }
      if (path !== `/api/v1/applications/${APP_ID}`) return false
      if (route.request().method() === "PUT") {
        const body = route.request().postDataJSON() as Record<string, unknown>
        writes.push(body)
        if (body.faviconUrl != null) app.faviconUrl = body.faviconUrl ? "/isolated-logos/tab.svg" : null
      }
      await fulfillJson(route, app)
      return true
    },
    { preferredLanguage: language }
  )
  await page.goto(`/applications/${APP_ID}`)
  await page.getByRole("button", { name: t.applications.logoDialogTitle, exact: true }).click()
  await page.getByRole("menuitem", { name: t.common.change, exact: true }).click()
  const dialog = page.getByRole("dialog", { name: t.applications.logoDialogTitle })
  await expect(dialog).toBeVisible()
  return { t, dialog, circle: dialog.getByRole("button", { name: t.platformSettings.favicon, exact: true }), writes }
}

for (const theme of ["light", "dark"] as const) {
  test(`an application's tab icon is framed square, saved and removed by itself (Arabic, ${theme})`, async ({ page }) => {
    const { t, dialog, circle, writes } = await openLogos(page, "ar", theme)
    await expect(circle).toBeVisible()
    // The two logos' circles are as they were, one per mode.
    await expect(dialog.locator("[data-mode]")).toHaveCount(2)

    const picked = { name: "tab.png", mimeType: "image/png", buffer: pngOf(64, 64, () => [124, 58, 237, 255]) }
    await dialog.locator("input[type=file]").last().setInputFiles(picked)
    const frame = page.getByRole("dialog", { name: t.imageFrame.title })
    await expect(frame.getByText(t.imageFrame.description.favicon)).toBeVisible()
    await expect(frame.locator("[data-edge]")).toHaveCount(0)
    await frame.getByRole("button", { name: t.common.save, exact: true }).click()
    await expect.poll(() => writes.length).toBe(1)
    expect(writes[0]).toMatchObject({ faviconUrl: "images/tab.png", logoUrl: "/isolated-logos/light.svg" })
    expect(writes[0]).not.toHaveProperty("logoUrlDark")
    await expect(circle.locator("img")).toHaveAttribute("src", "/isolated-logos/tab.svg")

    await circle.click()
    await page.getByRole("menuitem", { name: t.common.remove, exact: true }).click()
    await expect.poll(() => writes.length).toBe(2)
    expect(writes[1]).toMatchObject({ faviconUrl: "", logoUrl: "/isolated-logos/light.svg" })
    await expect(circle.locator("img")).toHaveCount(0)
  })
}

for (const language of ["fr", "ar"] as const) {
  for (const height of [800, 480]) {
    test(`the three circles are whole in the dialog at 360 by ${height} (${language})`, async ({ page }) => {
      await page.setViewportSize({ width: 360, height })
      const { t, dialog, circle } = await openLogos(page, language, "light")

      await circle.scrollIntoViewIfNeeded()
      const label = dialog.getByText(t.platformSettings.favicon, { exact: true })
      for (const part of [circle, label]) await expect(part).toBeInViewport({ ratio: 1 })
      // Measured against the dialog, which is what would cut them.
      const cut = await dialog.evaluate((element) => {
        const box = element.getBoundingClientRect()
        return [...element.querySelectorAll("button, p")]
          .map((part) => part.getBoundingClientRect())
          .filter((part) => part.width > 0 && (part.left < box.left - 0.5 || part.right > box.right + 0.5)).length
      })
      expect(cut).toBe(0)
      expect(await dialog.evaluate((element) => element.scrollWidth - element.clientWidth)).toBe(0)
      expect(await label.evaluate((element) => element.scrollWidth - element.clientWidth)).toBe(0)
    })
  }
}

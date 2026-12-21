import { expect, test, type Page } from "@playwright/test"

import { fulfillJson, installAuthenticatedApi } from "./mock-authenticated-api"

/**
 * "Add users" on a role's page, in what only a browser decides: a menu opened
 * from the dialog scrolls although the dialog locks scrolling outside itself,
 * and a refusal is seen on a window too short to show the whole dialog.
 */

const ROLE = "11111111-1111-1111-1111-111111111111"
const role = {
  id: ROLE,
  name: "Support",
  code: "support",
  isActive: true,
  canGrant: true,
  permissions: ["users:read"],
}
const applications = Array.from({ length: 30 }, (_, index) => ({
  id: `aaaaaaaa-0000-0000-0000-0000000000${String(index).padStart(2, "0")}`,
  name: `Application ${index}`,
  code: `app-${index}`,
}))
const users = Array.from({ length: 12 }, (_, index) => ({
  id: `bbbbbbbb-0000-0000-0000-0000000000${String(index).padStart(2, "0")}`,
  displayName: `Person ${index}`,
  email: `person${index}@example.test`,
  status: "Active",
}))

async function openAddUsers(page: Page) {
  await installAuthenticatedApi(
    page,
    [
      "roles:read",
      "users:manage-roles",
      "users:read",
      "users:manage",
      "applications:read",
    ],
    async (route, url) => {
      const path = url.pathname.toLowerCase()
      if (path === `/api/v1/roles/${ROLE}/users`) {
        await fulfillJson(
          route,
          route.request().method() === "POST"
            ? {
                succeededCount: 0,
                failures: users.slice(0, 2).map((user) => ({
                  userId: user.id,
                  code: "Role.CannotAssignHigher",
                  detail: "You cannot assign this role.",
                })),
              }
            : { users: [], totalCount: 0, totalPages: 0 }
        )
        return true
      }
      const answers: Record<string, unknown> = {
        [`/api/v1/roles/${ROLE}`]: role,
        "/api/v1/roles": [role],
        "/api/v1/permissions": [],
        "/api/v1/users": { users, totalCount: users.length },
        "/api/v1/applications": {
          applications,
          totalCount: applications.length,
        },
      }
      if (!(path in answers)) return false
      await fulfillJson(route, answers[path])
      return true
    }
  )
  await page.goto(`/roles/${ROLE}`)
  await page.getByRole("button", { name: "Add users" }).click()
  const dialog = page.getByRole("dialog")
  await expect(dialog.getByText("Person 0", { exact: true })).toBeVisible()
  return dialog
}

test("the application menu scrolls with the wheel", async ({ page }) => {
  const dialog = await openAddUsers(page)
  await dialog.getByRole("button", { name: "Application" }).click()
  const list = page.getByRole("listbox")
  await expect(list.getByText("Application 0", { exact: true })).toBeVisible()

  await list.hover()
  await page.mouse.wheel(0, 400)

  await expect
    .poll(() => list.evaluate((element) => element.scrollTop))
    .toBeGreaterThan(200)
})

for (const [name, viewport] of [
  ["a short window", { width: 1280, height: 600 }],
  ["a small phone", { width: 375, height: 700 }],
] as const) {
  test(`a refusal is in view on ${name}`, async ({ page }) => {
    await page.setViewportSize(viewport)
    const dialog = await openAddUsers(page)
    for (const index of [0, 1]) {
      await dialog
        .getByRole("checkbox", { name: `person${index}@example.test` })
        .click()
    }
    await dialog.getByRole("button", { name: "Add (2)" }).click()

    const alert = dialog.getByRole("alert")
    await expect(alert).toContainText("Person 0 (person0@example.test)")
    await expect(alert).toBeInViewport({ ratio: 0.9 })
  })
}

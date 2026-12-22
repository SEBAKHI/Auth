import { expect, test, type Page } from "@playwright/test"

import { fulfillJson, installAuthenticatedApi } from "./mock-authenticated-api"

/**
 * An administrator's act the API refuses until they prove who they are (owner decision,
 * 2026-12-21), on the built console and through the real client. What only a browser decides: the
 * window opens over the dialog the act was asked from, which stays with everything chosen in it,
 * and the act is done after the proof without being asked for again.
 *
 * Deliberate breaks this file must catch, each seen red: the console without its provider; the
 * window staying when the session ends.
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
const people = [0, 1].map((index) => ({
  id: `bbbbbbbb-0000-0000-0000-00000000000${index}`,
  displayName: `Person ${index}`,
  email: `person${index}@example.test`,
  status: "Active",
  accountType: "Team",
}))
const REFUSED = {
  title: "Refused",
  status: 403,
  code: "Auth.ReauthenticationRequired",
  detail: "For your security, this needs you to confirm it's you.",
}

/** The API: it does nothing it asks a proof for until it has one, and keeps what it was sent. */
async function install(page: Page) {
  const server = { proved: false, acts: [] as string[], logouts: 0 }
  await installAuthenticatedApi(
    page,
    ["roles:read", "users:manage-roles", "users:read", "users:delete"],
    async (route, url) => {
      const path = url.pathname.toLowerCase()
      const method = route.request().method()
      const act =
        (method === "DELETE" && path === `/api/v1/users/${people[0].id}`) ||
        (method === "POST" && path === `/api/v1/roles/${ROLE}/users`)
      if (act) {
        server.acts.push(`${method} ${server.proved ? "done" : "refused"}`)
        if (!server.proved) {
          await route.fulfill({
            status: 403,
            contentType: "application/problem+json",
            body: JSON.stringify(REFUSED),
          })
        } else if (method === "DELETE") await route.fulfill({ status: 204 })
        else await fulfillJson(route, { succeededCount: 1, failures: [] })
        return true
      }
      if (path === "/api/v1/auth/reauthentication" && method === "POST") {
        server.proved = true
        await route.fulfill({ status: 204 })
        return true
      }
      if (path === "/api/v1/auth/logout") {
        server.logouts += 1
        await route.fulfill({ status: 204 })
        return true
      }
      const answers: Record<string, unknown> = {
        "/api/v1/users": { users: people, totalCount: 2, totalPages: 1 },
        [`/api/v1/roles/${ROLE}`]: role,
        "/api/v1/roles": [role],
        [`/api/v1/roles/${ROLE}/users`]: {
          users: [],
          totalCount: 0,
          totalPages: 0,
        },
      }
      if (!(path in answers)) return false
      await fulfillJson(route, answers[path])
      return true
    }
  )
  return server
}

const proofWindow = (page: Page) =>
  page.getByRole("dialog", { name: "Confirm it's you" })

async function prove(page: Page) {
  const proof = proofWindow(page)
  await proof.getByLabel("Password", { exact: true }).fill("Isolated1!")
  await proof.getByRole("button", { name: "Confirm", exact: true }).click()
  await expect(proof).toHaveCount(0)
}

for (const viewport of [
  { width: 1280, height: 800 },
  { width: 375, height: 667 },
]) {
  test.describe(`at ${viewport.width}px`, () => {
    test.use({ viewport })

    test("deleting a user goes on from the proof, asked for once", async ({
      page,
    }) => {
      const server = await install(page)
      await page.goto("/users")
      await page.getByRole("button", { name: "Actions" }).first().click()
      await page.getByRole("menuitem", { name: "Delete" }).click()
      const confirm = page.getByRole("alertdialog")
      await confirm.getByRole("button", { name: "Delete" }).click()

      await expect(proofWindow(page)).toBeInViewport()
      await prove(page)

      await expect(page.getByText("User deleted.")).toBeVisible()
      await expect(confirm).toHaveCount(0)
      expect(server.acts).toEqual(["DELETE refused", "DELETE done"])
      expect(server.logouts).toBe(0)
    })

    test("signing in again from the window leaves the sign-in page free", async ({
      page,
    }) => {
      const server = await install(page)
      await page.goto("/users")
      await page.getByRole("button", { name: "Actions" }).first().click()
      await page.getByRole("menuitem", { name: "Delete" }).click()
      await page
        .getByRole("alertdialog")
        .getByRole("button", { name: "Delete" })
        .click()
      await proofWindow(page)
        .getByRole("button", { name: /Can't confirm it here/ })
        .click()
      await page.getByRole("button", { name: "Sign in again" }).click()

      await expect(page).toHaveURL(/\/login/)
      await expect(page.getByRole("dialog")).toHaveCount(0)
      // Reached by a real click: a modal left behind takes them all.
      await page.getByRole("textbox").first().click({ timeout: 5_000 })
      expect(server.acts).toEqual(["DELETE refused"])
      expect(server.logouts).toBe(1)
    })

    test("the people chosen for a role are still chosen under the window, and get it after the proof", async ({
      page,
    }) => {
      const server = await install(page)
      await page.goto(`/roles/${ROLE}`)
      await page.getByRole("button", { name: "Add users" }).click()
      const picker = page.getByRole("dialog", { name: /Support/ })
      await picker.getByRole("checkbox", { name: /Person 0/ }).click()
      await picker.getByRole("button", { name: "Add (1)" }).click()

      // Closed without a proof: nothing was done, and nothing chosen was lost.
      await proofWindow(page).getByRole("button", { name: "Cancel" }).click()
      await expect(proofWindow(page)).toHaveCount(0)
      await expect(
        picker.getByRole("checkbox", { name: /Person 0/ })
      ).toBeChecked()
      expect(server.acts).toEqual(["POST refused"])

      await picker.getByRole("button", { name: "Add (1)" }).click()
      await prove(page)

      await expect(picker).toHaveCount(0)
      expect(server.acts).toEqual(["POST refused", "POST refused", "POST done"])
      expect(server.logouts).toBe(0)
    })
  })
}

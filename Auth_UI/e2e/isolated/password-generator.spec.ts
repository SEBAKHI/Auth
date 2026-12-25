import { expect, test } from "@playwright/test"

import { fulfillJson, installAuthenticatedApi } from "./mock-authenticated-api"

/**
 * The generated password, end to end in the built console: it meets the live
 * policy (the mock enables all five rules), it reaches the API as shown, and
 * the administrator who must hand it over sees it once after the form closes.
 * The page where that person then chooses a password of their own, generator
 * included, is tested in accounts/new-password-first.spec.ts.
 */
test("an administrator creates a user with a generated password and is shown it once", async ({
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 900 })
  let sent: Record<string, unknown> | undefined
  await installAuthenticatedApi(
    page,
    ["users:read", "users:create"],
    async (route, url) => {
      if (url.pathname.toLowerCase() !== "/api/v1/users") return false
      if (route.request().method() === "GET") {
        await fulfillJson(route, {
          users: [],
          totalCount: 0,
          totalPages: 0,
          pageNumber: 1,
          pageSize: 20,
        })
        return true
      }
      sent = route.request().postDataJSON() as Record<string, unknown>
      await fulfillJson(
        route,
        {
          id: "10000000-0000-0000-0000-000000000001",
          email: sent.email,
          firstName: sent.firstName,
          lastName: sent.lastName,
          mustChangePassword: sent.requirePasswordChange,
          roles: [],
          permissions: [],
        },
        201
      )
      return true
    }
  )

  await page.goto("/users")
  await page.getByRole("button", { name: "New user" }).click()
  const dialog = page.getByRole("dialog", { name: "Create user" })
  const password = dialog.getByLabel("Password", { exact: true })
  const metRules = dialog.locator(
    '[data-slot="password-requirement"][data-met="true"]'
  )

  // It opens with a password already there, on screen, meeting every rule.
  await expect(password).toHaveAttribute("type", "text")
  const prefilled = await password.inputValue()
  expect(prefilled).toHaveLength(20)
  await expect(metRules).toHaveCount(5)

  // Generate replaces it with another that meets them too.
  await dialog.getByRole("button", { name: "Generate a password" }).click()
  await expect(password).not.toHaveValue(prefilled)
  const generated = await password.inputValue()
  await expect(metRules).toHaveCount(5)
  await expect(
    dialog.getByRole("checkbox", {
      name: "Ask for a new password at first sign-in",
    })
  ).toBeChecked()

  await dialog.getByRole("textbox", { name: "Email" }).fill("new@example.test")
  await dialog.getByRole("textbox", { name: "First name" }).fill("New")
  await dialog.getByRole("textbox", { name: "Last name" }).fill("Person")
  await dialog.getByRole("button", { name: "Create" }).click()

  const reveal = page.getByRole("dialog", { name: "User created." })
  await expect(reveal).toBeVisible()
  await expect(dialog).toBeHidden()
  await expect(reveal.getByRole("textbox")).toHaveValue(generated)
  // Read out character by character, so a symbol at either end keeps its side
  // in a right-to-left console too.
  await expect(reveal.getByRole("textbox")).toHaveAttribute("dir", "ltr")
  await expect(reveal).toContainText("new@example.test")
  // The API answered mustChangePassword: true, so no warning that the change
  // at first sign-in was not recorded.
  await expect(reveal).not.toContainText("was not recorded")
  expect(sent).toMatchObject({
    email: "new@example.test",
    password: generated,
    requirePasswordChange: true,
  })

  await reveal.getByRole("button", { name: "Close" }).first().click()
  await expect(reveal).toBeHidden()
})

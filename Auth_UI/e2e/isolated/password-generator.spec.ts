import { expect, test } from "@playwright/test"

import { fulfillJson, installAuthenticatedApi } from "./mock-authenticated-api"

/**
 * The generated password, end to end in the built console: it meets the live
 * policy (the mock enables all five rules), it reaches the API as shown, and
 * the administrator who must hand it over sees it once after the form closes.
 * On the page that forces a change, one press fills both new-password fields,
 * so nobody retypes twenty random characters into the confirmation.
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

test("the forced change page fills both new-password fields from one press", async ({
  page,
}) => {
  await page.setViewportSize({ width: 1440, height: 900 })
  let sent: Record<string, unknown> | undefined
  await installAuthenticatedApi(page, [], async (route, url) => {
    const path = url.pathname.toLowerCase()
    if (path === "/api/v1/users/me") {
      await fulfillJson(route, {
        id: "99999999-9999-9999-9999-999999999999",
        email: "isolated@example.test",
        firstName: "Isolated",
        lastName: "Operator",
        hasPassword: true,
        mustChangePassword: true,
      })
      return true
    }
    if (path === "/api/v1/auth/change-password") {
      sent = route.request().postDataJSON() as Record<string, unknown>
      await route.fulfill({ status: 204 })
      return true
    }
    return false
  })

  await page.goto("/force-password-change")
  await page.getByLabel("Current password").fill("Given-by-the-admin-7!")
  await page.getByRole("button", { name: "Generate a password" }).click()

  const fresh = page.getByLabel("New password", { exact: true })
  await expect(fresh).toHaveAttribute("type", "text")
  const generated = await fresh.inputValue()
  expect(generated).toHaveLength(20)
  await expect(page.getByLabel("Confirm password")).toHaveValue(generated)

  await page.getByRole("button", { name: "Change password" }).click()
  await expect
    .poll(() => sent)
    .toMatchObject({
      currentPassword: "Given-by-the-admin-7!",
      newPassword: generated,
      confirmNewPassword: generated,
    })
})

/**
 * The forced change asks for the current password, which a person who signed
 * in with Google, Apple, a passkey or an emailed code may never have had. The
 * page therefore offers two ways out: signing out, and resetting the password
 * (which ends the session first, then opens the reset form with the address
 * filled in, carried in router state, not in the URL).
 */
for (const way of ["forgot", "sign-out"] as const) {
  test(`the forced change page lets the person leave: ${way}`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: 1440, height: 900 })
    let signedOut = false
    await installAuthenticatedApi(page, [], async (route, url) => {
      const path = url.pathname.toLowerCase()
      if (path === "/api/v1/users/me") {
        await fulfillJson(route, {
          id: "99999999-9999-9999-9999-999999999999",
          email: "isolated@example.test",
          firstName: "Isolated",
          lastName: "Operator",
          hasPassword: true,
          mustChangePassword: true,
        })
        return true
      }
      if (path === "/api/v1/auth/logout") {
        signedOut = true
        await route.fulfill({ status: 204 })
        return true
      }
      return false
    })

    await page.goto("/force-password-change")
    await expect(page.getByLabel("Current password")).toBeVisible()

    if (way === "forgot") {
      await page
        .getByRole("button", { name: "Forgot your current password?" })
        .click()
      await expect(page).toHaveURL(/\/forgot-password$/)
      await expect(page.getByRole("textbox", { name: "Email" })).toHaveValue(
        "isolated@example.test"
      )
    } else {
      await page.getByRole("button", { name: "Sign out" }).click()
      await expect(page).toHaveURL(/\/login(\?|$)/)
    }
    expect(signedOut).toBe(true)
  })
}

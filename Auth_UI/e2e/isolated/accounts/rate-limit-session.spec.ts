import { expect, test } from "@playwright/test"

import {
  fulfillJson,
  installAnonymousApi,
  type SeenRequest,
} from "./mock-anonymous-api"

/**
 * S14 on the built accounts app: while the server answers renewals with "too
 * many requests", no tab is signed out. The tab that was open keeps what is
 * typed in it, a tab opened meanwhile says in place that the account cannot be
 * opened now, and both go on as soon as the server answers.
 */

const PERSON = {
  id: "99999999-9999-9999-9999-999999999999",
  email: "person@example.test",
  firstName: "Jane",
  lastName: "Doe",
  preferredLanguage: "en",
  timeZone: "UTC",
  roles: [],
  permissions: [],
}

const HOUR = 3_600_000

test("renewals answered 429 sign out neither the open tab nor a new one, and both go on afterwards", async ({
  context,
  page: first,
}) => {
  let now = Date.now()
  let busy = false
  let renewals = 0
  const seen: SeenRequest[] = []

  const accessToken = () => {
    const encode = (value: object) =>
      Buffer.from(JSON.stringify(value)).toString("base64url")
    return `${encode({ alg: "none", typ: "JWT" })}.${encode({
      sub: PERSON.id,
      exp: Math.floor((now + HOUR) / 1000),
    })}.signature`
  }

  const second = await context.newPage()
  for (const page of [first, second]) {
    await installAnonymousApi(
      page,
      async (route, url) => {
        const path = url.pathname.toLowerCase()
        if (path === "/api/v1/auth/refresh") {
          renewals += 1
          await (busy
            ? fulfillJson(route, { status: 429, code: "Http.RateLimited" }, 429)
            : fulfillJson(route, {
                accessToken: accessToken(),
                refreshToken: "__cookie__",
              }))
          return true
        }
        if (path === "/api/v1/auth/me" || path === "/api/v1/users/me") {
          await (route.request().method() === "GET"
            ? fulfillJson(route, PERSON)
            : route.fulfill({ status: 204 }))
          return true
        }
        return false
      },
      { seen }
    )
  }
  const saves = () => seen.filter(({ method }) => method === "PUT")
  const cannotOpen = (page: typeof first) =>
    page.getByRole("heading", {
      name: "Your account can't be opened right now",
    })

  // Signed in, the page open, something typed in it.
  await first.goto("/login")
  await first.evaluate(() =>
    localStorage.setItem("auth.refreshToken", "__cookie__")
  )
  await first.goto("/profile")
  await first.getByLabel("Last name").fill("Half a name")
  expect(renewals, "the first tab renewed once, at its start").toBe(1)

  // Two hours later its token is over, and the server asks everybody to wait.
  now += 2 * HOUR
  await context.clock.setFixedTime(now)
  busy = true

  await first.getByRole("button", { name: "Update profile" }).click()
  await expect(
    first.getByText("Too many requests were sent", { exact: false })
  ).toBeVisible()
  await second.goto("/profile?tab=sessions")
  await expect(cannotOpen(second)).toBeVisible()
  await expect(second.getByRole("alert")).toContainText(
    "Too many requests were sent"
  )

  await expect(second).toHaveURL(/\/profile\?tab=sessions$/)
  await expect(first).toHaveURL(/\/profile$/)
  await expect(first.getByLabel("Last name")).toHaveValue("Half a name")
  expect(saves(), "a request without a token is not sent").toHaveLength(0)
  expect(
    await first.evaluate(() => localStorage.getItem("auth.refreshToken"))
  ).toBe("__cookie__")

  // The server answers again.
  busy = false
  await second.getByRole("button", { name: "Try again" }).click()
  await expect(
    second.getByRole("tab", { name: "Sessions", selected: true })
  ).toBeVisible()
  await expect(cannotOpen(second)).toHaveCount(0)

  await first.getByRole("button", { name: "Update profile" }).click()
  await expect.poll(() => saves().length).toBe(1)
  expect(saves()[0].body).toMatchObject({ lastName: "Half a name" })
})

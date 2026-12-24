import type { Page } from "@playwright/test"

import type { SeenRequest } from "../isolated/accounts/mock-anonymous-api"
import { HOSTS, ORIGINS, expect, test } from "./fixtures"

/**
 * OI-330 in the consuming medium: the token of an invitation's or a reset's link
 * reaches the API in a request body and no server in an address. What each server
 * received is read from the harness's own log, first load included: the address of
 * every request, and the page it names as its Referer.
 *
 * And a link whose `#` arrives as `%23`, as some mail filters rewrite it, still
 * opens its page, with its `=` escaped or not.
 *
 * And the app's own reload, after a deployment, finds the token again as a refresh does.
 */
const TOKEN = "harness-link-token_-1"

interface LinkPage {
  path: string
  /** The API path the page sends its token to. */
  api: string
  /** What a person does before that request; nothing where the page sends it by itself. */
  act: (page: Page) => Promise<void>
}

/** The bodies the API received at one path. */
const bodiesAt = (seen: SeenRequest[], path: string) =>
  seen.filter((request) => request.path === path).map((request) => request.body)

const PAGES: LinkPage[] = [
  {
    path: "/accept-invitation",
    api: "/api/v1/invitations/preview",
    act: async () => {},
  },
  {
    path: "/reset-password",
    api: "/api/v1/auth/reset-password",
    act: async (page) => {
      await page.locator('input[name="newPassword"]').fill("Harness-pass-1!")
      await page
        .locator('input[name="confirmNewPassword"]')
        .fill("Harness-pass-1!")
      await page.locator('button[type="submit"]').click()
    },
  },
]

for (const { path, api: apiPath, act } of PAGES) {
  for (const mark of ["#token=", "%23token=", "%23token%3D"]) {
    test(`oi-330: ${path}${mark} opens the page and sends its token in the body`, async ({
      page,
      api,
      requests,
      csp,
    }) => {
      const seen: SeenRequest[] = []
      await api.useAnonymous(undefined, { seen })

      await page.goto(`${ORIGINS.accounts}${path}${mark}${TOKEN}`)
      await act(page)

      await expect
        .poll(() => bodiesAt(seen, apiPath))
        .toContainEqual(expect.objectContaining({ token: TOKEN }))
      await expect(page).toHaveURL(ORIGINS.accounts + path)

      const held = requests
        .all()
        .filter((entry) =>
          `${entry.url} ${String(entry.headers.referer ?? "")}`.includes(TOKEN)
        )
      expect(requests.to(HOSTS.accounts).length).toBeGreaterThan(1)
      expect(requests.to(HOSTS.api).length).toBeGreaterThan(0)
      if (mark.startsWith("#")) expect(held).toEqual([])
      // Rewritten, the token was sent with the link itself, before any code of the page ran;
      // the API still never sees it in an address.
      else
        expect(held.filter((entry) => entry.host !== HOSTS.accounts)).toEqual(
          []
        )
      expect(csp.violations()).toEqual([])
    })
  }

  test(`oi-330: ${path} still holds its token after the app reloads itself`, async ({
    page,
    api,
    requests,
  }) => {
    const seen: SeenRequest[] = []
    await api.useAnonymous(undefined, { seen })
    await page.goto(`${ORIGINS.accounts}${path}#token=${TOKEN}`)
    await expect(page).toHaveURL(ORIGINS.accounts + path)
    // What the first load sends by itself has been sent, so what follows is the second one's.
    await page.waitForLoadState("networkidle")
    seen.length = 0

    // What Vite reports when a deployment has taken away a file of the running build.
    await page.evaluate(() =>
      window.dispatchEvent(new Event("vite:preloadError"))
    )
    await expect
      .poll(
        () =>
          requests.to(HOSTS.accounts).filter((entry) => entry.path === path)
            .length
      )
      .toBe(2)
    await act(page)

    await expect
      .poll(() => bodiesAt(seen, apiPath))
      .toContainEqual(expect.objectContaining({ token: TOKEN }))
    await expect(page).toHaveURL(ORIGINS.accounts + path)
    expect(requests.all().filter((entry) => entry.url.includes(TOKEN))).toEqual(
      []
    )
  })
}

import type { Page, Route } from "@playwright/test"

import { loginResponse } from "../isolated/accounts/mock-anonymous-api"
import {
  HOSTS,
  ORIGINS,
  expect,
  test,
  type AppName,
  type HarnessApi,
} from "./fixtures"

/**
 * S10 in the consuming medium: both apps built for production, under their real web.config
 * CSP (the automatic csp fixture fails any test on a violation), in Arabic, right to left,
 * signing in with Google by the code flow against a stand-in for Google's page.
 *
 * Proved for each app:
 * - no nonce from the API (429 twice): the popup closes, nothing is sent to Google, the page
 *   says sign-in with Google is unavailable, and its Retry button starts a sign-in that works;
 * - one refusal of the nonce: the next click fetches a new nonce, and Google and external-login
 *   receive that new one;
 * - two refusals in a row: the page explains that this browser is not keeping the sign-in
 *   cookie, instead of a second identical "try again".
 *
 * What this does not prove: the server side (the guard, the cookie's deletion), which the xUnit
 * suite pins; here the API host is the harness model.
 *
 * Deliberate breaks, each verified red: the nonce's unavailable branch removed from the Google
 * button (the popup reaches Google); the refusal counter dropped (no cookie advice); the nonce
 * fetched again when the button mounts (a nonce request before any click).
 */

const CODE = "harness-one-time-code"
const ID_TOKEN = "harness.id.token"
const CLIENT_ID = "test-client.apps.googleusercontent.com"
const FIRST_LOAD = { timeout: 20_000 }
const GOOGLE_BUTTON = "المتابعة باستخدام Google"
const REFUSAL = "تعذّر التحقّق من تسجيل الدخول. يُرجى المحاولة مرة أخرى."

const USER = {
  id: "44444444-4444-4444-4444-444444444444",
  email: "nora.nonce@example.com",
  firstName: "Nora",
  lastName: "Nonce",
  displayName: "Nora Nonce",
  status: "Active",
  emailConfirmed: true,
  hasPassword: false,
  twoFactorEnabled: false,
}

/** Google's page: back to redirect_uri with a code and the state it was given, as Google does. */
const GOOGLE_PAGE = `<!doctype html><title>Google</title><script>
  const query = new URLSearchParams(location.search)
  const back = new URL(query.get("redirect_uri"))
  back.searchParams.set("code", ${JSON.stringify(CODE)})
  back.searchParams.set("state", query.get("state") || "")
  back.searchParams.set("scope", "openid email profile")
  location.replace(back.toString())
</script>`

interface Script {
  /** The external-nonce answers, in order; the last one repeats. A number is an error status. */
  nonces: Array<string | number>
  /** The external-login answers, in order; the last one repeats. */
  logins: Array<"refuse" | "accept">
}

interface Seen {
  nonceCalls: number
  signIns: Array<{ provider: string; idToken: string; nonce?: string }>
  /** The providers list was answered: the page has done what it does when it opens. */
  providersAnswered?: boolean
}

function problem(route: Route, status: number, code: string, detail: string) {
  return route.fulfill({
    status,
    contentType: "application/problem+json",
    body: JSON.stringify({ status, code, detail, title: "Error" }),
  })
}

async function googleApi(api: HarnessApi, script: Script, seen: Seen) {
  await api.useAnonymous(
    async (route, url, body) => {
      const path = url.pathname.toLowerCase()
      if (path === "/api/v1/auth/external-nonce") {
        const answer =
          script.nonces[Math.min(seen.nonceCalls, script.nonces.length - 1)]
        seen.nonceCalls += 1
        if (typeof answer === "number") {
          await problem(route, answer, "Http.RateLimited", "Too many requests.")
        } else {
          await route.fulfill({
            json: { nonce: answer },
            headers: { "cache-control": "no-store" },
          })
        }
        return true
      }
      if (path === "/api/v1/auth/external/google/code") {
        await route.fulfill({
          json: { idToken: ID_TOKEN },
          headers: { "cache-control": "no-store" },
        })
        return true
      }
      if (path === "/api/v1/auth/external-login") {
        const answer =
          script.logins[Math.min(seen.signIns.length, script.logins.length - 1)]
        seen.signIns.push(body as Seen["signIns"][number])
        if (answer === "refuse") {
          await problem(route, 400, "ExternalAuth.NonceRequired", REFUSAL)
        } else {
          await route.fulfill({ json: loginResponse(USER) })
        }
        return true
      }
      return false
    },
    {
      externalProviders: async () => {
        seen.providersAnswered = true
        return [
          { code: "google", name: "Google", iconUrl: "", clientId: CLIENT_ID },
        ]
      },
    }
  )
}

async function openInArabic(page: Page, app: AppName) {
  await page.addInitScript(() => {
    try {
      localStorage.setItem("auth.language", "ar")
      localStorage.setItem(
        "auth.ui.externalProviders",
        JSON.stringify(["google"])
      )
    } catch {
      // Google's stand-in page has storage too; nothing to do there.
    }
  })
  await page.goto(`${ORIGINS[app]}/login`)
  await expect(page.locator("html")).toHaveAttribute("dir", "rtl", FIRST_LOAD)
}

/** One click through Google's stand-in; resolves once the popup is gone again. */
async function signInOnce(page: Page, click: () => Promise<void>) {
  const popupOpened = page.waitForEvent("popup")
  await click()
  const popup = await popupOpened
  await expect.poll(() => popup.isClosed(), FIRST_LOAD).toBe(true)
}

function authorizeNonces(requests: {
  to(host: string): Array<{ path: string; url: string }>
}) {
  return requests
    .to(HOSTS.google)
    .filter((entry) => entry.path === "/o/oauth2/v2/auth")
    .map((entry) =>
      new URL(entry.url, ORIGINS.google).searchParams.get("nonce")
    )
}

for (const app of [
  "accounts",
  "console",
] as const satisfies readonly AppName[]) {
  test(`s10: ${app}, no nonce from the API: nothing reaches Google, the page says so, and Retry works`, async ({
    page,
    api,
    attacker,
    requests,
  }) => {
    const seen: Seen = { nonceCalls: 0, signIns: [] }
    await googleApi(
      api,
      { nonces: [429, 429, "nonce-after-retry"], logins: ["accept"] },
      seen
    )
    attacker.serve(HOSTS.google, "/o/oauth2/v2/auth", GOOGLE_PAGE)
    await openInArabic(page, app)

    await signInOnce(page, () =>
      page.getByRole("button", { name: GOOGLE_BUTTON }).click()
    )

    const notice = page.getByTestId("external-nonce-unavailable")
    await expect(notice).toBeVisible()
    await expect(notice).toContainText(
      "تسجيل الدخول باستخدام Google غير متاح الآن"
    )
    expect(seen.nonceCalls, "one retry, then unavailable").toBe(2)
    expect(
      authorizeNonces(requests),
      "Google is never opened without a nonce"
    ).toEqual([])
    expect(seen.signIns).toEqual([])

    await signInOnce(page, () => notice.getByRole("button").click())

    await expect.poll(() => seen.signIns.length, FIRST_LOAD).toBe(1)
    expect(seen.signIns[0].nonce).toBe("nonce-after-retry")
    expect(authorizeNonces(requests)).toEqual(["nonce-after-retry"])
  })

  test(`s10: ${app}, a refused nonce: the next click fetches a new one and signs in`, async ({
    page,
    api,
    attacker,
    requests,
  }) => {
    const seen: Seen = { nonceCalls: 0, signIns: [] }
    await googleApi(
      api,
      { nonces: ["nonce-1", "nonce-2"], logins: ["refuse", "accept"] },
      seen
    )
    attacker.serve(HOSTS.google, "/o/oauth2/v2/auth", GOOGLE_PAGE)
    await openInArabic(page, app)
    // Fetched in the click, not when the page opened (OI-82). Counted only once the page has
    // done what opening it does: the button shown, the providers answered, the network quiet.
    const button = page.getByRole("button", { name: GOOGLE_BUTTON })
    await expect(button).toBeVisible(FIRST_LOAD)
    await expect.poll(() => seen.providersAnswered, FIRST_LOAD).toBe(true)
    await page.waitForLoadState("networkidle")
    expect(seen.nonceCalls).toBe(0)

    await signInOnce(page, () => button.click())
    await expect(page.getByText(REFUSAL)).toBeVisible()
    await expect(page.getByTestId("external-nonce-cookie-blocked")).toHaveCount(
      0
    )

    await signInOnce(page, () => button.click())

    await expect.poll(() => seen.signIns.length, FIRST_LOAD).toBe(2)
    expect(seen.signIns.map((signIn) => signIn.nonce)).toEqual([
      "nonce-1",
      "nonce-2",
    ])
    expect(authorizeNonces(requests)).toEqual(["nonce-1", "nonce-2"])
    await expect(page.getByTestId("external-nonce-cookie-blocked")).toHaveCount(
      0
    )
  })

  test(`s10: ${app}, two refusals in a row: the page explains the cookie instead of "try again"`, async ({
    page,
    api,
    attacker,
  }) => {
    const seen: Seen = { nonceCalls: 0, signIns: [] }
    await googleApi(
      api,
      { nonces: ["nonce-1", "nonce-2"], logins: ["refuse"] },
      seen
    )
    attacker.serve(HOSTS.google, "/o/oauth2/v2/auth", GOOGLE_PAGE)
    await openInArabic(page, app)

    const button = page.getByRole("button", { name: GOOGLE_BUTTON })
    await signInOnce(page, () => button.click())
    await expect(page.getByText(REFUSAL)).toBeVisible()
    await signInOnce(page, () => button.click())

    const advice = page.getByTestId("external-nonce-cookie-blocked")
    await expect(advice).toBeVisible()
    await expect(advice).toContainText("ملف تعريف الارتباط")
    // The advice sits in the page's own direction.
    expect(
      await advice.evaluate((element) => getComputedStyle(element).direction)
    ).toBe("rtl")
    await expect.poll(() => seen.signIns.length).toBe(2)
  })
}

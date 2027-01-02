import { expect, test } from "@playwright/test"

import { fulfillJson, installAuthenticatedApi } from "./mock-authenticated-api"

/**
 * What a person downloads before they have signed in.
 *
 * This exists because chunking here has gone wrong before in exactly one
 * direction: an earlier attempt to group vendors swept transitive dependencies
 * in with their parents, and because some of those are also used by eager code
 * the whole group became a static dependency of the entry - so the editor and
 * the charting library ended up preloaded on the login screen, the opposite of
 * the intent. Nothing caught it.
 *
 * So this measures the real thing: the bytes the browser actually fetches for
 * `/login`, with no session and no API. A budget alone would be noisy, so the
 * assertion that carries the meaning is the second one - that the heavy
 * route-only libraries are absent by name.
 */

/** Libraries that belong to one screen each and must never be on this path. */
const ROUTE_ONLY = [
  { name: "the source editor (CodeMirror)", pattern: /\/(lib|codemirror-view)-/ },
  { name: "the charting library (recharts)", pattern: /\/stat-tile-/ },
  // The signed-in interface itself: sidebar, command palette, and the menus
  // that belong to them. Reachable only behind a session, so it has no business
  // on this screen.
  { name: "the authenticated shell", pattern: /\/app-shell-/ },
  // Opened only after someone has chosen an image to upload.
  { name: "the image frame editor", pattern: /\/image-frame-dialog-/ },
]

/**
 * Headroom over the measured payload, not a target. Raise it deliberately and
 * say why; a change that needs it raised is a change worth a second look.
 */
const JS_BUDGET_BYTES = 850_000 // measured 789,175; ~8% headroom

test("the login screen downloads only what it needs", async ({ page }) => {
  // The bodies, not the headers: this preview server sends no content-length,
  // so a header-based total reads about a kilobyte for a megabyte of
  // JavaScript - a budget that could never fail.
  const bodies: Array<Promise<{ url: string; bytes: number }>> = []

  page.on("response", (response) => {
    const url = response.url()
    if (!url.endsWith(".js")) return
    bodies.push(
      response
        .body()
        .then((buffer) => ({ url, bytes: buffer.length }))
        .catch(() => ({ url, bytes: 0 }))
    )
  })

  await page.goto("/login")
  await expect(page.getByRole("button", { name: /sign in/i })).toBeVisible()

  const fetched = await Promise.all(bodies)
  const total = fetched.reduce((sum, item) => sum + item.bytes, 0)
  const names = fetched.map((item) => item.url)

  // A measurement that reads near zero is a broken measurement, not a light page.
  expect(total, "no JavaScript was measured at all").toBeGreaterThan(500_000)

  for (const library of ROUTE_ONLY) {
    const leaked = names.filter((url) => library.pattern.test(url))
    expect(
      leaked,
      `${library.name} was fetched before sign-in: ${leaked.join(", ")}`
    ).toEqual([])
  }

  expect(
    total,
    `login JavaScript grew to ${total} bytes across ${fetched.length} files`
  ).toBeLessThan(JS_BUDGET_BYTES)
})

/**
 * The other two ways a signed-out person arrives - and the reason the case
 * above is not the whole story.
 *
 * The router resolves every matched route's `lazy` before it renders anything,
 * and RequireAuth is a render-time element. So typing the bare origin fetches
 * the shell, the dashboard and recharts, and only then redirects to /login.
 * Making the shell lazy did not change that, and measuring /login alone hid it:
 * that path was already the clean one.
 *
 * These budgets record what actually happens today rather than what should.
 * They are a ratchet - the numbers may fall, never rise - and closing the gap
 * properly means mounting an anonymous router until the session is known,
 * which touches the returnTo contract and is a decision, not a tidy-up.
 */
const SIGNED_OUT_ENTRIES = [
  { path: "/", measured: 959_356, budget: 1_000_000 },
  // Re-measured 2026-09-10 at 1,183,610 bytes: the entry had crept past its
  // 1,180,000 budget on main before the sign-up work touched the accounts app
  // (1,181,232 at that point), and nobody saw it because this tier does not run
  // in CI. The owner chose to re-base the budget rather than carry a red test
  // into an unrelated branch; the rule stands that it only moves this way by
  // an explicit decision, and the way to earn headroom back is to shrink the
  // signed-out chain, not to touch this number again.
  { path: "/users", measured: 1_183_610, budget: 1_200_000 },
]

for (const entry of SIGNED_OUT_ENTRIES) {
  test(`arriving signed out at ${entry.path} costs what we think it does`, async ({
    page,
  }) => {
    const bodies: Array<Promise<number>> = []
    page.on("response", (response) => {
      if (!response.url().endsWith(".js")) return
      bodies.push(
        response
          .body()
          .then((buffer) => buffer.length)
          .catch(() => 0)
      )
    })

    await page.goto(entry.path)
    // Every one of these ends on the sign-in form, whatever was downloaded
    // on the way.
    await expect(page.getByRole("textbox").first()).toBeVisible()

    const total = (await Promise.all(bodies)).reduce((sum, n) => sum + n, 0)
    expect(total, `${entry.path} grew to ${total} bytes`).toBeLessThan(entry.budget)
    expect(total, "no JavaScript was measured at all").toBeGreaterThan(500_000)
  })
}

/**
 * S20 (T-C1): the passkey helper (`@simplewebauthn/browser`). A deployment with
 * passkeys off - their options answer 404, as shipped - never downloads it; one
 * with passkeys on fetches it as a chunk of its own, once the options answered,
 * and never as part of the first load. It is found by its own error codes,
 * which no first-party file carries.
 */
const PASSKEY_HELPER = /ERROR_MALFORMED_PUBKEYCREDPARAMS/

/** Every JavaScript body the page fetched, in the order the responses came. */
function collectScripts(page: import("@playwright/test").Page) {
  const scripts: Array<Promise<{ url: string; text: string }>> = []
  page.on("response", (response) => {
    const url = response.url()
    if (!url.endsWith(".js")) return
    scripts.push(
      response
        .text()
        .then((text) => ({ url, text }))
        .catch(() => ({ url, text: "" }))
    )
  })
  return () => Promise.all(scripts)
}

async function answerPasskeyOptions(page: import("@playwright/test").Page, status: 200 | 404) {
  await page.route("**/api/v1/auth/passkeys/assertion/options", (route) =>
    status === 200
      ? fulfillJson(route, {
          options: {
            challenge: "c2lnbi1pbi1jaGFsbGVuZ2U",
            rpId: "localhost",
            allowCredentials: [],
            userVerification: "required",
            timeout: 300_000,
          },
          expiresAt: new Date(Date.now() + 5 * 60_000).toISOString(),
        })
      : fulfillJson(route, { title: "Not Found" }, 404)
  )
}

test("the passkey helper is never downloaded while passkeys do not run", async ({ page }) => {
  await answerPasskeyOptions(page, 404)
  const scripts = collectScripts(page)
  const answered = page.waitForResponse((response) =>
    response.url().endsWith("/api/v1/auth/passkeys/assertion/options")
  )

  await page.goto("/login")
  await answered
  await expect(page.getByRole("button", { name: "Sign in", exact: true })).toBeVisible()
  await expect(page.getByRole("button", { name: /passkey/i })).toHaveCount(0)
  // Whatever the answer sets off has been fetched by now.
  await page.waitForLoadState("networkidle")

  const fetched = await scripts()
  expect(fetched.length, "no JavaScript was measured at all").toBeGreaterThan(5)
  const carrying = fetched.filter((script) => PASSKEY_HELPER.test(script.text)).map((script) => script.url)
  expect(carrying, "the passkey helper was downloaded with passkeys off").toEqual([])
  // The 404 is the shipped default, not a failure: its body is not read, so a
  // visitor whose every request succeeds never downloads the error codes
  // (published-codes.ts), and no budget here would have seen them.
  expect(
    fetched.map((script) => script.url).filter((url) => /error-codes\.generated/.test(url)),
    "the error codes were downloaded for the options' 404"
  ).toEqual([])
})

test("the passkey helper arrives as its own chunk, only after the options answered", async ({ page }) => {
  await answerPasskeyOptions(page, 200)
  // OI-280: the deployment says passkeys may run, and this address has one, so
  // its next step carries the passkey button, which the helper serves (OI-358).
  await page.route(
    (url) => url.pathname.toLowerCase() === "/api/v1/platform/branding",
    (route) =>
      fulfillJson(route, {
        platformName: "AuthSystem",
        staySignedInOffered: true,
        passkeySignInOffered: true,
      })
  )
  await page.route(
    (url) => url.pathname.toLowerCase() === "/api/v1/auth/passkeys/lookup",
    (route) => fulfillJson(route, { passkey: true })
  )
  const scripts = collectScripts(page)
  let optionsAnsweredAt = Number.POSITIVE_INFINITY
  const order: Array<{ url: string; at: number }> = []
  page.on("response", (response) => {
    const at = Date.now()
    if (response.url().endsWith("/api/v1/auth/passkeys/assertion/options")) optionsAnsweredAt = at
    if (response.url().endsWith(".js")) order.push({ url: response.url(), at })
  })

  await page.goto("/login")
  // No passkey button for every visitor (D-S20-11): the address, then the step that carries it.
  await expect(
    page.getByRole("button", { name: "Continue", exact: true })
  ).toBeVisible()
  await expect(page.getByRole("button", { name: /passkey/i })).toHaveCount(0)
  await page.getByLabel("Email").fill("ada@example.test")
  await page.getByRole("button", { name: "Continue", exact: true }).click()
  await expect(page.getByRole("button", { name: /passkey/i })).toBeEnabled()

  const fetched = await scripts()
  const carrying = fetched.filter((script) => PASSKEY_HELPER.test(script.text)).map((script) => script.url)
  expect(carrying, "the helper is one chunk of its own").toHaveLength(1)
  // Not the entry, and not preloaded with it.
  const entry = await page.locator('script[type="module"][src]').first().getAttribute("src")
  expect(carrying[0].endsWith(entry ?? "<none>")).toBe(false)
  const preloaded = await page
    .locator('link[rel="modulepreload"]')
    .evaluateAll((links) => links.map((link) => (link as HTMLLinkElement).href))
  expect(preloaded).not.toContain(carrying[0])
  // Fetched after the options answered 200, never before.
  const helperAt = order.find((item) => item.url === carrying[0])?.at ?? 0
  expect(helperAt).toBeGreaterThanOrEqual(optionsAnsweredAt)
})

/**
 * The other half of the dashboard change: the tabs still arrive.
 *
 * Moving them behind a Suspense boundary is what keeps the charting library
 * off the signed-out path, and it would be a poor trade if it left a signed-in
 * administrator looking at a skeleton that never resolves.
 */
test("the dashboard still renders its tab once someone is signed in", async ({
  page,
}) => {
  await installAuthenticatedApi(page, ["auditlogs:read"], async (route) => {
    await fulfillJson(
      route,
      Object.assign([], { items: [], series: [], totalCount: 0, totalPages: 1 })
    )
    return true
  })

  await page.goto("/")
  await page.waitForSelector('[data-slot="sidebar-inset"]')

  // The tab strip belongs to the page; the tab body arrives with its chunk.
  await expect(page.getByRole("tab", { name: /overview/i })).toBeVisible()
  await expect
    .poll(() => page.locator('[data-slot="tabs-content"]').first().innerText(), {
      timeout: 15_000,
    })
    .not.toBe("")
})

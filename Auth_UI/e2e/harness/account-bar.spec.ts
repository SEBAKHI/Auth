import type { Frame, Locator, Page } from "@playwright/test"
import { mkdirSync } from "node:fs"

import { onScreen, primaryOf } from "../isolated/appearance-colours"
import { fulfillJson } from "../isolated/mock-authenticated-api"
import { HOSTS, ORIGINS, expect, test, type HarnessApi } from "./fixtures"
import { headersFor } from "./web-config-model"

/**
 * The account bar of linked applications (owner decisions of 2026-11-02) under the headers
 * IIS sends, on real same-site HTTPS origins: a linked application on a sibling subdomain
 * (app.example.com), or a page on the IAM site itself (example.com, OI-321), adds the loader
 * and the element, the bar's frames come from the accounts app with the policy of
 * <location path="embed">, and they read the person from the API by the single sign-on
 * cookie (SameSite=Lax) alone. The csp fixture fails the test on any violation not declared,
 * in the application's page and in every frame.
 *
 * What a unit test cannot show, and this does: the browser sends the Lax cookie from a frame
 * inside a sibling subdomain or inside the site itself (same-site all the way up), the bar's
 * frames run under their strict policy (style-src 'self', no inline style), the loader's
 * styles survive the application's own strict CSP, and sign-out leaves through the
 * application's address, the accounts confirmation and the end-session endpoint, back to the
 * application with the single sign-on session over.
 *
 * Deliberate breaks: drop frame-ancestors' subdomains from web.config (the bar never draws in
 * the linked application), or the site itself (it never draws on example.com); have the
 * frames read the bar through the app's API client (a refresh shows up in the log); remove
 * the "Embed Unknown Path" rule (the /embed/nothing check turns red).
 */

const SCREENSHOTS = process.env.ACCOUNT_BAR_SCREENSHOTS
const POST_LOGOUT = `${ORIGINS.linkedApp}/signed-out`
const RETURN_HASH = "b".repeat(64)
const SIGN_OUT = `${ORIGINS.api}/api/v1/auth/end-session?client_id=crm&state=s1&post_logout_redirect_uri=${encodeURIComponent(POST_LOGOUT)}`

const PERSON = {
  name: "Maya Haddad",
  email: "maya@example.com",
  profileImageUrl: null,
  preferredLanguage: null,
  theme: null,
  applications: [
    { id: "a1", name: "Crm", logoUrl: null, logoUrlDark: null, launchUrl: `${ORIGINS.linkedApp}/` },
    { id: "a2", name: "Wiki", logoUrl: null, logoUrlDark: null, launchUrl: "https://wiki.example.com/" },
    { id: "a3", name: "Billing Portal", logoUrl: null, logoUrlDark: null, launchUrl: "https://billing.example.com/" },
  ],
}

/**
 * The linked application's page: a header with the element, under a CSP as strict as an
 * application's may be. It names the accounts origin for the loader and its frames, and
 * allows no inline style or script at all.
 */
function linkedAppPage(title: string, attributes = `signout-href="${SIGN_OUT}"`) {
  return `<!doctype html><html lang="en"><head><meta charset="utf-8"><title>${title}</title>
<script async src="${ORIGINS.accounts}/embed/v1/account-bar.js"></script></head>
<body><header><strong>${title}</strong> <iam-account-bar ${attributes.replaceAll("&", "&amp;")}></iam-account-bar></header>
<main><p>A linked application on a subdomain of the IAM site.</p></main></body></html>`
}

const APP_CSP = {
  "content-security-policy": `default-src 'none'; script-src ${ORIGINS.accounts}; frame-src ${ORIGINS.accounts}; style-src 'none'; base-uri 'none'`,
}

/** What the appearance reads answer (OI-324): the platform's branding, and each application's. */
interface Looks {
  /** Merged into what /platform/branding answers. */
  branding?: Record<string, unknown>
  /** An application's public branding by its code; null is 404 (unknown or switched off). */
  application?: (code: string) => Promise<Record<string, unknown> | null>
}

/**
 * The API's side: the bar answers the accounts origin only, with the cookie; end-session
 * runs the real round trip (the confirmation page, then back to the registered address).
 */
async function serveIdentityProvider(
  api: HarnessApi,
  seen: { endSession: number },
  person: Omit<typeof PERSON, "preferredLanguage"> & { preferredLanguage: string | null } = PERSON,
  looks: Looks = {}
) {
  await api.useAnonymous(async (route, url) => {
    const request = route.request()
    const path = url.pathname.toLowerCase()
    const headers = request.headers()
    const signedIn = /(?:^|;\s*)auth_idp=live(?:;|$)/.test(headers.cookie ?? "")
    const application = /^\/api\/v1\/applications\/([^/]+)\/public-branding$/.exec(path)
    if (application && looks.application && request.method() === "GET") {
      const answer = await looks.application(decodeURIComponent(application[1]))
      if (answer) await fulfillJson(route, answer)
      else await fulfillJson(route, { code: "Application.NotFound" }, 404)
      return true
    }
    if (path === "/api/v1/auth/account-bar" && request.method() === "GET") {
      if (headers.origin !== ORIGINS.accounts) {
        await fulfillJson(route, { code: "Auth.FirstPartyOriginRequired" }, 403)
      } else if (signedIn) {
        await route.fulfill({ status: 200, contentType: "application/json", headers: { "cache-control": "no-store" }, body: JSON.stringify(person) })
      } else {
        await fulfillJson(route, { code: "Http.Unauthenticated" }, 401)
      }
      return true
    }
    if (path === "/api/v1/auth/end-session" && request.method() === "GET") {
      // The confirmation first (with the registered address named by its hash); back to the
      // application once the session is over.
      const location = url.searchParams.get("plr") === RETURN_HASH && !signedIn
        ? `${POST_LOGOUT}?state=s1`
        : `${ORIGINS.accounts}/logout?client_id=crm&state=s1&plr=${RETURN_HASH}`
      await route.fulfill({ status: 302, headers: { location }, body: "" })
      return true
    }
    if (path === "/api/v1/auth/end-session" && request.method() === "POST") {
      expect(headers.origin).toBe(ORIGINS.accounts)
      seen.endSession += signedIn ? 1 : 0
      await route.fulfill({
        status: 204,
        headers: { "set-cookie": "auth_idp=; Path=/; Max-Age=0; Secure; HttpOnly; SameSite=Lax" },
        body: "",
      })
      return true
    }
    return false
  }, { branding: looks.branding })
}

async function signIn(page: Page) {
  await page.context().addCookies([
    { name: "auth_idp", value: "live", url: ORIGINS.api, secure: true, httpOnly: true, sameSite: "Lax" },
  ])
}

/** A frame of the bar; the element's shadow root is closed, so frames are found by address. */
async function frameAt(page: Page, path: RegExp): Promise<Frame> {
  await expect.poll(() => page.frames().some((frame) => path.test(frame.url()))).toBe(true)
  return page.frames().find((frame) => path.test(frame.url()))!
}

async function shot(page: Page, name: string) {
  if (!SCREENSHOTS) return
  mkdirSync(SCREENSHOTS, { recursive: true })
  // The panels open with a fade and a zoom: the picture is of the finished panel.
  for (const frame of page.frames()) {
    await frame
      .evaluate(() => Promise.all(document.getAnimations().map((animation) => animation.finished)))
      .catch(() => undefined)
  }
  await page.screenshot({ path: `${SCREENSHOTS}/${name}.png` })
}

test("serves the bar's files with their own headers, and nothing else under /embed", async ({ harness, request }) => {
  const policyOf = (path: string) =>
    Object.fromEntries(headersFor(harness.models.accounts, path).map(([name, value]) => [name.toLowerCase(), value]))

  for (const path of ["/embed/v1/bar.html", "/embed/v1/panel.html"]) {
    const served = await request.get(`${ORIGINS.accounts}${path}`)
    expect(served.status()).toBe(200)
    const headers = served.headers()
    expect(headers["content-security-policy"]).toBe(policyOf(path)["content-security-policy"])
    expect(headers["content-security-policy"]).toContain("frame-ancestors https://example.com https://*.example.com")
    expect(headers["content-security-policy"]).toContain("script-src 'self';")
    expect(headers["content-security-policy"]).toContain("style-src 'self';")
    expect(headers["x-frame-options"]).toBeUndefined()
    expect(headers["content-security-policy-report-only"]).toBeUndefined()
  }

  const loader = await request.get(`${ORIGINS.accounts}/embed/v1/account-bar.js`)
  expect(loader.status()).toBe(200)
  expect(loader.headers()["content-type"]).toMatch(/javascript/)

  // The SPA never answers under /embed: it would be framable there.
  expect((await request.get(`${ORIGINS.accounts}/embed/v1/profile`)).status()).toBe(404)
  expect((await request.get(`${ORIGINS.accounts}/embed`)).status()).toBe(404)

  // Every other page still refuses every frame.
  const profile = (await request.get(`${ORIGINS.accounts}/profile`)).headers()
  expect(profile["x-frame-options"]).toBe("DENY")
  expect(profile["content-security-policy"]).toContain("frame-ancestors 'none'")
})

test("draws inside a linked application, opens both panels, and signs out through the application", async ({
  page,
  api,
  attacker,
  requests,
}) => {
  const seen = { endSession: 0 }
  await serveIdentityProvider(api, seen)
  await signIn(page)
  await page.setViewportSize({ width: 1280, height: 720 })
  if (process.env.ACCOUNT_BAR_DEBUG) {
    page.on("console", (message) => console.log(`[console ${message.type()}] ${message.location().url}: ${message.text()}`))
    page.on("pageerror", (error) => console.log(`[pageerror] ${error.message}`))
    page.on("requestfailed", (request) => console.log(`[requestfailed] ${request.url()} ${request.failure()?.errorText}`))
    page.on("response", (response) => console.log(`[response] ${response.status()} ${response.url()}`))
  }
  await page.goto(attacker.serve(HOSTS.linkedApp, "/", linkedAppPage("Crm"), APP_CSP))
  attacker.serve(HOSTS.linkedApp, "/signed-out", linkedAppPage("Crm, signed out"), APP_CSP)

  // The bar: the grid button and the avatar, at the platform's header size.
  const bar = await frameAt(page, /\/embed\/v1\/bar\.html/)
  const grid = bar.getByRole("button", { name: "Applications" })
  const avatar = bar.getByRole("button", { name: "Maya Haddad" })
  await expect(grid).toBeVisible()
  await expect(avatar).toBeVisible()
  expect(await grid.evaluate((element) => element.getBoundingClientRect().height)).toBe(40)

  // The read came from the frame, same-site, with the Lax cookie, and nothing refreshed.
  const reads = requests.to(HOSTS.api).filter((entry) => entry.path === "/api/v1/Auth/account-bar")
  expect(reads.length).toBeGreaterThan(0)
  for (const read of reads) {
    expect(read.origin).toBe(ORIGINS.accounts)
    expect(read.secFetchSite).toBe("same-site")
    expect(read.cookie).toContain("auth_idp=live")
  }
  expect(requests.to(HOSTS.api).some((entry) => /refresh/i.test(entry.path))).toBe(false)
  await shot(page, "1-bar-in-linked-app")

  // The applications panel, under the bar.
  await grid.click()
  const apps = await frameAt(page, /\/embed\/v1\/panel\.html\?.*panel=apps/)
  await expect(apps.getByRole("link", { name: /Crm/ })).toBeVisible()
  await expect(grid).toHaveAttribute("aria-expanded", "true")
  const appsFrame = (await apps.frameElement())!
  await expect.poll(() => appsFrame.isVisible()).toBe(true)
  const barBox = (await (await bar.frameElement())!.boundingBox())!
  const appsBox = (await appsFrame.boundingBox())!
  // The panel's card begins just below the bar (its frame keeps 16px for the shadow).
  expect(appsBox.y + 16).toBeGreaterThan(barBox.y + barBox.height - 8)
  expect(appsBox.x + appsBox.width - 16).toBeLessThanOrEqual(1280 - 8 + 1)
  await shot(page, "2-apps-panel")

  // Escape closes it and gives the grid button the focus back.
  await page.keyboard.press("Escape")
  await expect.poll(() => appsFrame.isVisible()).toBe(false)
  await expect(grid).toHaveAttribute("aria-expanded", "false")

  // The account panel: name, email, Profile, Sign out.
  await avatar.click()
  const account = await frameAt(page, /\/embed\/v1\/panel\.html\?.*panel=account/)
  await expect(account.getByText("maya@example.com")).toBeVisible()
  await expect(account.getByRole("menuitem", { name: /Profile/ })).toBeVisible()
  const accountFrame = (await account.frameElement())!
  await expect.poll(() => accountFrame.isVisible()).toBe(true)
  await expect.poll(async () => (await accountFrame.boundingBox())?.height ?? 0).toBeGreaterThan(120)
  await shot(page, "3-account-panel")

  // A press on the application's own page closes it.
  await page.mouse.click(200, 400)
  await expect.poll(async () => (await account.frameElement())!.isVisible()).toBe(false)

  // Sign out: the application's address, the accounts confirmation, back to the application.
  await avatar.click()
  await account.getByRole("menuitem", { name: "Sign out" }).click()
  await page.waitForURL(`${ORIGINS.accounts}/logout?**`)
  await shot(page, "4-accounts-sign-out-confirmation")
  await page.getByRole("button", { name: "End sign-in on this browser" }).click()
  await page.waitForURL(`${POST_LOGOUT}?state=s1`)

  expect(seen.endSession).toBe(1)
  // OI-184: it left with the click. The browser had nothing to ask the server first.
  const endSession = requests
    .to(HOSTS.api)
    .filter((entry) => entry.path.toLowerCase() === "/api/v1/auth/end-session")
    .map((entry) => entry.method)
  expect(endSession).toContain("POST")
  expect(endSession).not.toContain("OPTIONS")
  const cookies = await page.context().cookies(ORIGINS.api)
  expect(cookies.find((cookie) => cookie.name === "auth_idp")).toBeUndefined()

  // Back on the application with no single sign-on session: Sign in, and no grid.
  const after = await frameAt(page, /\/embed\/v1\/bar\.html/)
  await expect(after.getByRole("button", { name: "Sign in" })).toBeVisible()
  await expect(after.getByRole("button", { name: "Applications" })).toHaveCount(0)
  await shot(page, "5-back-on-the-app-signed-out")
})

test("draws on the IAM site itself, the deployment's own page, and reads the person there", async ({
  page,
  api,
  attacker,
  requests,
}) => {
  await serveIdentityProvider(api, { endSession: 0 })
  await signIn(page)
  await page.setViewportSize({ width: 1280, height: 720 })
  await page.goto(attacker.serve(HOSTS.apex, "/", linkedAppPage("Example"), APP_CSP))

  // frame-ancestors let the site itself frame the bar, and the frame took it as its parent.
  const bar = await frameAt(page, /\/embed\/v1\/bar\.html/)
  expect(new URL(bar.url()).searchParams.get("origin")).toBe(ORIGINS.apex)
  const avatar = bar.getByRole("button", { name: "Maya Haddad" })
  await expect(bar.getByRole("button", { name: "Applications" })).toBeVisible()
  await expect(avatar).toBeVisible()

  // The read came from the frame, same-site with the site itself, with the Lax cookie.
  const reads = requests.to(HOSTS.api).filter((entry) => entry.path === "/api/v1/Auth/account-bar")
  expect(reads.length).toBeGreaterThan(0)
  for (const read of reads) {
    expect(read.origin).toBe(ORIGINS.accounts)
    expect(read.secFetchSite).toBe("same-site")
    expect(read.cookie).toContain("auth_idp=live")
  }

  // A panel frame takes the same parent: the account panel opens under the bar.
  await avatar.click()
  const account = await frameAt(page, /\/embed\/v1\/panel\.html\?.*panel=account/)
  await expect(account.getByText("maya@example.com")).toBeVisible()
})

test("is not drawn by a cross-site page", async ({ page, api, attacker, requests, csp }) => {
  csp.tolerate({
    directive: "frame-ancestors",
    blocked: /^https:\/\/accounts\.example\.com\//,
    reason: "negative check: a cross-site page may not frame the account bar",
  })
  await serveIdentityProvider(api, { endSession: 0 })
  await signIn(page)
  requests.clear()
  await page.goto(attacker.serve(HOSTS.attacker, "/", linkedAppPage("Not a linked application", "")))
  // The loader asked for the frame...
  await expect
    .poll(() => requests.to(HOSTS.accounts).some((entry) => entry.path === "/embed/v1/bar.html"))
    .toBe(true)
  // ...and the browser refused to show it (frame-ancestors): no document of ours runs in
  // it, so nothing reads the person.
  await page.waitForTimeout(1500)
  expect(requests.to(HOSTS.api).filter((entry) => entry.path === "/api/v1/Auth/account-bar")).toEqual([])
  const frames = page.frames().filter((candidate) => candidate !== page.mainFrame())
  expect(frames.length).toBeGreaterThan(0)
  for (const frame of frames) {
    await expect(frame.getByRole("button")).toHaveCount(0)
  }
})

test("follows the application's colour mode and the person's stored language, with a transparent frame", async ({
  page,
  api,
  attacker,
  context,
}) => {
  await serveIdentityProvider(api, { endSession: 0 })
  await signIn(page)
  // The person chose Arabic in the accounts app: the frames read that app's own storage,
  // which a same-site frame shares.
  await context.addInitScript((origin: string) => {
    if (location.origin === origin) localStorage.setItem("auth.language", "ar")
  }, ORIGINS.accounts)
  const darkPage = linkedAppPage("Crm", `theme="dark" signout-href="${SIGN_OUT}"`).replace(
    "<head>",
    '<head><style>html{background:#111;color:#eee;direction:rtl}header{display:flex;justify-content:space-between;align-items:center}</style>'
  )
  await page.setViewportSize({ width: 1280, height: 720 })
  await page.goto(
    attacker.serve(HOSTS.linkedApp, "/dark", darkPage, {
      "content-security-policy": `default-src 'none'; script-src ${ORIGINS.accounts}; frame-src ${ORIGINS.accounts}; style-src 'unsafe-inline'`,
    })
  )

  const bar = await frameAt(page, /\/embed\/v1\/bar\.html/)
  const grid = bar.getByRole("button", { name: "التطبيقات" })
  await expect(grid).toBeVisible()
  expect(await bar.evaluate(() => ({ dir: document.documentElement.dir, dark: document.documentElement.classList.contains("dark") }))).toEqual({
    dir: "rtl",
    dark: true,
  })
  // Transparent: the page's dark header shows through the frame around the buttons.
  const corner = await page.screenshot({ clip: { ...(await (await bar.frameElement())!.boundingBox())!, width: 2, height: 2 } })
  expect(corner.length).toBeGreaterThan(0)
  const pixel = await page.evaluate(async (bytes: number[]) => {
    const bitmap = await createImageBitmap(new Blob([new Uint8Array(bytes)], { type: "image/png" }))
    const canvas = new OffscreenCanvas(bitmap.width, bitmap.height)
    const draw = canvas.getContext("2d")!
    draw.drawImage(bitmap, 0, 0)
    return [...draw.getImageData(0, 0, 1, 1).data.slice(0, 3)]
  }, [...corner])
  expect(Math.max(...pixel)).toBeLessThan(40)

  await grid.click()
  const apps = await frameAt(page, /\/embed\/v1\/panel\.html\?.*panel=apps/)
  await expect(apps.getByRole("link", { name: /Crm/ })).toBeVisible()
  const appsFrame = (await apps.frameElement())!
  await expect.poll(() => appsFrame.isVisible()).toBe(true)
  // In a right-to-left page the bar is at the header's end, the left, and the panel opens
  // inward from it: their left edges line up (the bar's buttons sit 4px inside its frame,
  // the panel's card 16px inside its own).
  const barBox = (await (await bar.frameElement())!.boundingBox())!
  const appsBox = (await appsFrame.boundingBox())!
  expect(barBox.x).toBeLessThan(100)
  expect(Math.abs(appsBox.x + 16 - (barBox.x + 4))).toBeLessThanOrEqual(1)
  await shot(page, "6-dark-arabic-apps-panel")
})

/** A request for a language's bundle from the accounts app (Vite names each by its file). */
const bundleOf = (language: string) => new RegExp(`^/assets/${language}-[A-Za-z0-9_-]+\\.js$`)

/** The language a frame shows, as its document says. */
const languageOf = (frame: Frame) =>
  frame.evaluate(() => ({ lang: document.documentElement.lang, dir: document.documentElement.dir }))

test("speaks the language of the application's page (its lang attribute) over the person's, signed in and out, storing nothing", async ({
  page,
  api,
  attacker,
  context,
  requests,
}) => {
  await serveIdentityProvider(api, { endSession: 0 })
  await signIn(page)
  // The person chose French in the accounts app; the application's page is Arabic.
  await context.addInitScript((origin: string) => {
    if (location.origin === origin && localStorage.getItem("auth.language") === null) localStorage.setItem("auth.language", "fr")
  }, ORIGINS.accounts)
  const arabicPage = linkedAppPage("Crm", `lang="ar" signout-href="${SIGN_OUT}"`)
  await page.goto(attacker.serve(HOSTS.linkedApp, "/ar", arabicPage, APP_CSP))

  const bar = await frameAt(page, /\/embed\/v1\/bar\.html/)
  expect(new URL(bar.url()).searchParams.get("lang")).toBe("ar")
  const avatar = bar.getByRole("button", { name: "Maya Haddad" })
  await expect(bar.getByRole("button", { name: "التطبيقات" })).toBeVisible()
  expect(await languageOf(bar)).toEqual({ lang: "ar", dir: "rtl" })

  // The panels speak it too.
  await avatar.click()
  const account = await frameAt(page, /\/embed\/v1\/panel\.html\?.*panel=account/)
  await expect(account.getByText("maya@example.com")).toBeVisible()
  expect(await languageOf(account)).toEqual({ lang: "ar", dir: "rtl" })

  // Shown, never stored: the person's own choice is what it was, and its bundle never loaded.
  expect(await bar.evaluate(() => localStorage.getItem("auth.language"))).toBe("fr")
  expect(requests.to(HOSTS.accounts).filter((entry) => bundleOf("fr").test(entry.path))).toEqual([])
  expect(requests.to(HOSTS.accounts).some((entry) => bundleOf("ar").test(entry.path))).toBe(true)

  // Signed out, the same: Sign in in the page's language.
  await context.clearCookies()
  await page.reload()
  const signedOut = await frameAt(page, /\/embed\/v1\/bar\.html/)
  await expect(signedOut.getByRole("button", { name: "تسجيل الدخول" })).toBeVisible()
  expect(await languageOf(signedOut)).toEqual({ lang: "ar", dir: "rtl" })
  expect(await signedOut.evaluate(() => localStorage.getItem("auth.language"))).toBe("fr")
})

test("reads the language from the element alone, and puts it ahead of the profile's", async ({ page, api, attacker, requests }) => {
  // No language stored in this browser; the profile says French.
  await serveIdentityProvider(api, { endSession: 0 }, { ...PERSON, preferredLanguage: "fr" })
  await signIn(page)

  // The element's own lang="ar": Arabic, and the profile's French does not take over once
  // the person is read, nor is its bundle fetched. First, while this browser has never
  // loaded French, so a fetch of it would reach the request log, not a cache.
  await page.goto(attacker.serve(HOSTS.linkedApp, "/element-lang", linkedAppPage("Crm", `lang="ar" signout-href="${SIGN_OUT}"`), APP_CSP))
  const arabic = await frameAt(page, /\/embed\/v1\/bar\.html\?.*lang=ar/)
  await expect(arabic.getByRole("button", { name: "التطبيقات" })).toBeVisible()
  await page.waitForTimeout(1000)
  expect(await languageOf(arabic)).toEqual({ lang: "ar", dir: "rtl" })
  await expect(arabic.getByRole("button", { name: "التطبيقات" })).toBeVisible()
  expect(requests.to(HOSTS.accounts).filter((entry) => bundleOf("fr").test(entry.path))).toEqual([])

  // <html lang="ar"> names the page, not the bar: the profile's French, as before.
  const htmlOnly = linkedAppPage("Crm", `signout-href="${SIGN_OUT}"`).replace('<html lang="en">', '<html lang="ar">')
  await page.goto(attacker.serve(HOSTS.linkedApp, "/html-lang", htmlOnly, APP_CSP))
  const bar = await frameAt(page, /\/embed\/v1\/bar\.html/)
  expect(new URL(bar.url()).searchParams.has("lang")).toBe(false)
  await expect.poll(async () => (await languageOf(bar)).lang).toBe("fr")
  // The floor of the bundle check above: French loads here, and the log sees it.
  expect(requests.to(HOSTS.accounts).some((entry) => bundleOf("fr").test(entry.path))).toBe(true)
})

/**
 * OI-324: the platform shows small header icons and large corners; the application "crm"
 * has an appearance of its own, square corners and a green of its own; "plain" has none; any
 * other code is unknown (404).
 */
const PLATFORM_LOOK = { theme: { headerIconSize: "small", radius: "large" } }
/** The platform's large corners, as its appearance sets --radius. */
const PLATFORM_RADIUS = "0.875rem"
const CRM_GREEN = [0x0a, 0x7d, 0x32]
const CRM_LOOK = {
  name: "Crm",
  logoUrl: null,
  theme: { radius: "none", theme: { preset: "custom", light: "#0a7d32", dark: "#0a7d32" } },
}
const crmLooks = (held?: Promise<void>): Looks => ({
  branding: PLATFORM_LOOK,
  application: async (code) => {
    if (code === "crm") {
      await held
      return CRM_LOOK
    }
    return code === "plain" ? { name: "Plain", logoUrl: null, theme: null } : null
  },
})

/** A frame's corner radius as its document's theme sets it. */
const radiusOf = (frame: Frame) =>
  frame.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue("--radius").trim())

/** The colour of an element's background, read from the screen inside its padding (left of its label). */
async function colourAt(page: Page, element: Locator): Promise<number[]> {
  const box = (await element.boundingBox())!
  const shot = await page.screenshot({ clip: { x: box.x + 4, y: box.y + box.height / 2, width: 1, height: 1 } })
  return page.evaluate(async (bytes: number[]) => {
    const bitmap = await createImageBitmap(new Blob([new Uint8Array(bytes)], { type: "image/png" }))
    const canvas = new OffscreenCanvas(1, 1)
    const draw = canvas.getContext("2d")!
    draw.drawImage(bitmap, 0, 0)
    return [...draw.getImageData(0, 0, 1, 1).data.slice(0, 3)]
  }, [...shot])
}

test("wears the linked application's own appearance, named by client-id, with the platform's header icon size (OI-324)", async ({
  page,
  api,
  attacker,
  context,
}) => {
  await serveIdentityProvider(api, { endSession: 0 }, PERSON, crmLooks())
  await signIn(page)
  await page.setViewportSize({ width: 1280, height: 720 })
  await page.goto(attacker.serve(HOSTS.linkedApp, "/", linkedAppPage("Crm", `client-id="crm" signout-href="${SIGN_OUT}"`), APP_CSP))

  const bar = await frameAt(page, /\/embed\/v1\/bar\.html\?.*client=crm/)
  const grid = bar.getByRole("button", { name: "Applications" })
  await expect(grid).toBeVisible()
  await expect.poll(() => radiusOf(bar)).toBe("0")
  // The header icon size is the platform's (small: 36px buttons), not the application's default.
  // Polled: the button eases from the first frame's size to it (transition-all).
  await expect.poll(() => grid.evaluate((element) => element.getBoundingClientRect().height)).toBe(36)

  // The panels wear it too.
  await bar.getByRole("button", { name: "Maya Haddad" }).click()
  const account = await frameAt(page, /\/embed\/v1\/panel\.html\?.*panel=account/)
  await expect(account.getByText("maya@example.com")).toBeVisible()
  await expect.poll(() => radiusOf(account)).toBe("0")
  await page.keyboard.press("Escape")
  await grid.click()
  const apps = await frameAt(page, /\/embed\/v1\/panel\.html\?.*panel=apps/)
  await expect(apps.getByRole("link", { name: /Crm/ })).toBeVisible()
  await expect.poll(() => radiusOf(apps)).toBe("0")
  await shot(page, "7-application-look-apps-panel")

  // Signed out: Sign in in the application's colour, with square corners.
  await context.clearCookies()
  await page.reload()
  const signedOut = await frameAt(page, /\/embed\/v1\/bar\.html\?.*client=crm/)
  const signInButton = signedOut.getByRole("button", { name: "Sign in" })
  await expect(signInButton).toBeVisible()
  await expect.poll(() => signInButton.evaluate((element) => getComputedStyle(element).borderRadius)).toBe("0px")
  // Away from the button, so its hover colour is not the one read.
  await page.mouse.move(0, 0)
  const colour = await colourAt(page, signInButton)
  expect(Math.max(...colour.map((value, index) => Math.abs(value - CRM_GREEN[index])))).toBeLessThanOrEqual(8)
  await shot(page, "8-application-look-sign-in")
})

test("takes from the platform what the linked application leaves to it (OI-353)", async ({ page, api, attacker }) => {
  const platform = { headerIconSize: "small", radius: "large", card: { preset: "custom", light: "#fef3c7", dark: "#fef3c7" } }
  await serveIdentityProvider(api, { endSession: 0 }, PERSON, {
    branding: { theme: platform },
    // Saved with square corners and no colour for its cards; its green alone is its own.
    application: async () => ({ ...CRM_LOOK, themeOwnChoices: ["theme"] }),
  })
  await signIn(page)
  await page.goto(attacker.serve(HOSTS.linkedApp, "/", linkedAppPage("Crm", `client-id="crm" signout-href="${SIGN_OUT}"`), APP_CSP))
  const bar = await frameAt(page, /\/embed\/v1\/bar\.html\?.*client=crm/)
  const grid = bar.getByRole("button", { name: "Applications" })
  await expect(grid).toBeVisible()
  await expect.poll(() => radiusOf(bar)).toBe(PLATFORM_RADIUS)
  await expect.poll(() => grid.evaluate((element) => element.getBoundingClientRect().height)).toBe(36)
  await bar.getByRole("button", { name: "Maya Haddad" }).click()
  const account = await frameAt(page, /\/embed\/v1\/panel\.html\?.*panel=account/)
  await expect.poll(() => account.getByRole("menu").evaluate((menu) => getComputedStyle(menu).backgroundColor)).toBe("rgb(254, 243, 199)")
  const primary = await account.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue("--primary"))
  expect(await onScreen(page, primary)).toBe(await primaryOf(page, CRM_LOOK.theme, "light"))
  await shot(page, "11-follows-the-platform-account-panel")
})

test("its panels wear the cards' colour and border of the linked application, and the frame around them no colour at all (OI-352)", async ({
  page,
  api,
  attacker,
}) => {
  const looks = (card: string, border: string) => ({
    card: { preset: "custom", light: card, dark: card },
    cardBorder: { preset: "custom", light: border, dark: border },
  })
  await serveIdentityProvider(api, { endSession: 0 }, PERSON, {
    branding: { theme: looks("#fef3c7", "#7e22ce") },
    application: async () => ({ name: "Crm", logoUrl: null, theme: looks("#0f172a", "#0d9488") }),
  })
  await signIn(page)
  await page.goto(attacker.serve(HOSTS.linkedApp, "/", linkedAppPage("Crm", `client-id="crm" signout-href="${SIGN_OUT}"`), APP_CSP))
  const bar = await frameAt(page, /\/embed\/v1\/bar\.html\?.*client=crm/)
  const ground = (frame: Frame) =>
    frame.evaluate(() => [document.documentElement, document.body].map((each) => getComputedStyle(each).backgroundColor))

  await bar.getByRole("button", { name: "Maya Haddad" }).click()
  const account = await frameAt(page, /\/embed\/v1\/panel\.html\?.*panel=account/)
  await expect(account.getByText("maya@example.com")).toBeVisible()
  await expect.poll(() => account.getByRole("menu").evaluate((menu) => getComputedStyle(menu).backgroundColor)).toBe("rgb(15, 23, 42)")
  expect(await account.getByRole("menu").evaluate((menu) => getComputedStyle(menu).boxShadow)).toContain("rgb(13, 148, 136) 0px 0px 0px 1px")
  await shot(page, "9-chosen-card-account-panel")
  await page.keyboard.press("Escape")
  await bar.getByRole("button", { name: "Applications" }).click()
  const apps = await frameAt(page, /\/embed\/v1\/panel\.html\?.*panel=apps/)
  await expect.poll(() => apps.getByRole("dialog").evaluate((panel) => getComputedStyle(panel).backgroundColor)).toBe("rgb(15, 23, 42)")
  await shot(page, "10-chosen-card-apps-panel")

  for (const frame of [bar, account, apps]) expect(await ground(frame)).toEqual(["rgba(0, 0, 0, 0)", "rgba(0, 0, 0, 0)"])
})

test("keeps the computer's heights at every width of the page and of its own frame (OI-348 B)", async ({ page, api, attacker }) => {
  const px = (value: number) => ({ preset: "custom", px: value })
  await serveIdentityProvider(api, { endSession: 0 }, PERSON, {
    branding: {
      theme: {
        radius: "large",
        controlSize: px(34),
        controlSizeTablet: px(42),
        controlSizePhone: px(50),
        tableRowHeight: px(56),
      },
    },
  })
  await page.goto(attacker.serve(HOSTS.linkedApp, "/", linkedAppPage("Crm"), APP_CSP))
  const bar = await frameAt(page, /\/embed\/v1\/bar\.html/)
  const signInButton = bar.getByRole("button", { name: "Sign in" })
  await expect(signInButton).toBeVisible()
  await expect.poll(() => radiusOf(bar)).toBe(PLATFORM_RADIUS)
  for (const width of [390, 820, 1440]) {
    await page.setViewportSize({ width, height: 900 })
    await expect.poll(() => signInButton.evaluate((element) => element.getBoundingClientRect().height), { message: `${width}` }).toBe(34)
    // A frame is as narrow as a phone on any window: the media rules would reach it.
    expect(await bar.evaluate(() => matchMedia("(width < 768px)").matches)).toBe(true)
  }
  // The accounts pages themselves follow the phone, so the heights did arrive.
  await page.setViewportSize({ width: 390, height: 900 })
  await page.goto(`${ORIGINS.accounts}/login`)
  const next = page.locator('[data-slot="card"] button[type="submit"]')
  await expect.poll(() => next.evaluate((element) => element.getBoundingClientRect().height)).toBe(50)
})

test("wears the platform's appearance without client-id, for an application without one, an unknown code, or dots (OI-324)", async ({
  page,
  api,
  attacker,
  requests,
}) => {
  await serveIdentityProvider(api, { endSession: 0 }, PERSON, crmLooks())
  for (const [name, attribute] of [
    ["none", ""],
    ["plain", 'client-id="plain"'],
    ["unknown", 'client-id="nobody"'],
    ["dots", 'client-id=".."'],
  ] as const) {
    requests.clear()
    await page.goto(attacker.serve(HOSTS.linkedApp, `/${name}`, linkedAppPage("Crm", attribute), APP_CSP))
    const bar = await frameAt(page, /\/embed\/v1\/bar\.html/)
    const signInButton = bar.getByRole("button", { name: "Sign in" })
    await expect(signInButton).toBeVisible()
    // The platform's look is on: its large corners, not the shipped preset's nor the
    // application's square ones. (The button's own radius eases there: transition-all.)
    await expect.poll(() => radiusOf(bar)).toBe(PLATFORM_RADIUS)
    const reads = requests.to(HOSTS.api).filter((entry) => entry.path.toLowerCase().includes("public-branding"))
    expect(reads.map((entry) => entry.path)).toEqual(
      name === "plain" ? ["/api/v1/applications/plain/public-branding"] : name === "unknown" ? ["/api/v1/applications/nobody/public-branding"] : []
    )
  }
})

test("paints the application's look from the cache on the next visit, before IAM answers (OI-324)", async ({
  page,
  api,
  attacker,
}) => {
  let release!: () => void
  let answered = false
  const held = new Promise<void>((resolve) => (release = resolve))
  let visit = 0
  await serveIdentityProvider(api, { endSession: 0 }, PERSON, {
    ...crmLooks(),
    application: async (code) => {
      if (code !== "crm") return null
      if (visit === 2) await held
      answered = true
      return CRM_LOOK
    },
  })
  const page1 = linkedAppPage("Crm", 'client-id="crm"')

  visit = 1
  await page.goto(attacker.serve(HOSTS.linkedApp, "/first", page1, APP_CSP))
  const first = await frameAt(page, /\/embed\/v1\/bar\.html/)
  await expect.poll(() => radiusOf(first)).toBe("0")

  // The next visit: the application's answer is held back, and its look is already on.
  visit = 2
  answered = false
  await page.goto(attacker.serve(HOSTS.linkedApp, "/second", page1, APP_CSP))
  const second = await frameAt(page, /\/embed\/v1\/bar\.html/)
  const signInButton = second.getByRole("button", { name: "Sign in" })
  await expect(signInButton).toBeVisible()
  try {
    expect(await signInButton.evaluate((element) => getComputedStyle(element).borderRadius)).toBe("0px")
    expect(answered).toBe(false)
  } finally {
    release()
  }
  await expect.poll(() => answered).toBe(true)
  expect(await radiusOf(second)).toBe("0")
})

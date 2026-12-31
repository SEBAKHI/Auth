import { expect, type Frame, type Page, test } from "@playwright/test"

import { fulfillJson, installAnonymousApi } from "./mock-anonymous-api"

/**
 * The panel half of the sign-in pages (phase 6): an application's design, else the
 * platform's, else the plain panel; shown in a sandboxed frame whose links open a new
 * tab, whose unset colours follow the live appearance and mode, and which cannot reach
 * past its own box. Measured in the built app, in a real browser: none of this is
 * visible to a unit test.
 *
 * Deliberate breaks, each turning cases red: drop target="_blank" from the receiver; drop
 * the base style; send the platform's design on an application's page; render the panel
 * under lg; drop `loginDesign` from the organization step; put the signed-out page back on
 * its own branding call. For an application without the panel: look at its design before its
 * switch; do not read what the last visit saw, or go on reading it after the answer came. For
 * its first visit: do not import `capture-login-panel` in main.tsx, or read one word as the other.
 */

const AUTHORIZE = "https://auth.example.com/api/v1/auth/authorize?client_id=app&state=xyz"
const FLOW = `/login?returnTo=${encodeURIComponent(AUTHORIZE)}`
/** The organization step of the same application's flow, named by its stored request. */
const SETUP = `/create-organization?client_id=app&auth_request=${"0123456789abcdef".repeat(4)}`
const APP_LOGO = "https://auth.example.com/uploads/images/partner.svg"

const PLATFORM_DESIGN = { id: "p1", contentHash: "a".repeat(64), showPlatformLogo: true }
const OWN_DESIGN = { id: "a1", contentHash: "b".repeat(64), showPlatformLogo: false }

/** A design that sets nothing of its own: background, colour and font follow the appearance. */
const PLAIN_HTML = `<main id="design"><h2 id="headline">Welcome</h2><p lang="ar">مرحبًا</p>
<a id="link" href="https://partner.example/help">Help</a></main>`

interface Setup {
  language?: "en" | "ar"
  width?: number
  platform?: typeof PLATFORM_DESIGN | null
  /** What the application's public branding names (its own design, else the platform's). */
  app?: typeof PLATFORM_DESIGN | null
  appHtml?: string
  platformHtml?: string
  renderStatus?: number
  /** Holds the server's render of a design until it settles; the request is recorded first. */
  holdRender?: Promise<void>
  /** The administrator hid the panel: the server then names the platform's design nowhere. */
  panelHidden?: boolean
  /** The application hid the panel on its own pages, with its choice for the platform's logo. */
  appPanelHidden?: { platformLogo: boolean }
  /** Holds the application's public branding until it settles. */
  holdBranding?: Promise<void>
}

async function open(page: Page, path: string, setup: Setup = {}) {
  const renders: string[] = []
  // The page only: init scripts run in every frame, and the design's frame has no storage.
  await page.addInitScript((lang) => {
    if (window.top === window) localStorage.setItem("auth.language", lang)
  }, setup.language ?? "en")
  await installAnonymousApi(page, async (route, url) => {
    const path = url.pathname.toLowerCase()
    if (path === "/api/v1/applications/app/public-branding") {
      if (setup.holdBranding) await setup.holdBranding
      await fulfillJson(route, {
        name: "Partner App",
        logoUrl: APP_LOGO,
        logoUrlDark: null,
        homeUrl: null,
        loginDesign: setup.app === undefined ? PLATFORM_DESIGN : setup.app,
        ...(setup.appPanelHidden
          ? { loginPanelShown: false, loginPlatformLogoShown: setup.appPanelHidden.platformLogo }
          : {}),
      })
      return true
    }
    if (path === "/api/v1/applications/app/login-design" || path === "/api/v1/platform/login-design") {
      renders.push(`${path}?${url.searchParams.toString()}`)
      if (setup.holdRender) await setup.holdRender
      if (setup.renderStatus) {
        await fulfillJson(route, { title: "broken" }, setup.renderStatus)
        return true
      }
      const own = path.includes("applications")
      const html = own ? (setup.appHtml ?? PLAIN_HTML) : (setup.platformHtml ?? PLAIN_HTML)
      const language = url.searchParams.get("lang") ?? "en"
      await fulfillJson(route, {
        id: own ? (setup.app?.id ?? "x") : PLATFORM_DESIGN.id,
        contentHash: "c".repeat(64),
        language,
        dir: language === "ar" ? "rtl" : "ltr",
        html,
      })
      return true
    }
    // The organization step, open: a signed-in person who may create one.
    if (path === "/api/v1/auth/organization-setup") {
      await fulfillJson(route, {
        canCreate: true,
        limit: 1,
        ownedOrganizations: [],
        email: "customer@example.test",
        emailConfirmed: true,
      })
      return true
    }
    return false
  })
  await page.route("**/api/v1/Platform/branding", (route) =>
    fulfillJson(route, {
      platformName: "AuthSystem",
      logoUrl: null,
      staySignedInOffered: true,
      loginDesign: setup.platform === undefined ? PLATFORM_DESIGN : setup.platform,
      ...(setup.panelHidden ? { loginPanelShown: false } : {}),
    })
  )
  await page.route("https://auth.example.com/uploads/images/*.svg", (route) =>
    route.fulfill({
      contentType: "image/svg+xml",
      body: `<svg xmlns="http://www.w3.org/2000/svg" width="200" height="64"><rect width="200" height="64" fill="#777"/></svg>`,
    })
  )
  // On the context: a link opens a new page, which the page's own routes do not reach.
  await page.context().route("https://partner.example/**", (route) =>
    route.fulfill({ contentType: "text/html", body: "<title>Partner help</title><p>help</p>" })
  )
  await page.setViewportSize({ width: setup.width ?? 1440, height: 900 })
  await page.goto(path)
  return { renders }
}

const panel = (page: Page) => page.locator('[data-slot="auth-panel"]')

/** The design's frame, once it has rendered. */
async function designFrame(page: Page): Promise<Frame> {
  await expect(panel(page)).toHaveAttribute("data-design-state", "rendered")
  const handle = await panel(page).locator("iframe").elementHandle()
  const frame = await handle!.contentFrame()
  expect(frame).not.toBeNull()
  return frame!
}

test("an application's page shows the design its branding names, rendered for the page's language", async ({ page }) => {
  const { renders } = await open(page, FLOW, {
    language: "ar",
    app: OWN_DESIGN,
    appHtml: `<p id="who">{{ own }}</p>`.replace("{{ own }}", "Own design"),
  })
  const frame = await designFrame(page)

  await expect(frame.locator("#who")).toHaveText("Own design")
  expect(renders).toEqual(["/api/v1/applications/app/login-design?lang=ar"])
  // The panel counts for assistive technology once the design shows, and is named.
  await expect(panel(page)).not.toHaveAttribute("aria-hidden", "true")
  await expect(panel(page).locator("iframe")).toHaveAttribute("title", "قالب صفحة الدخول")
  expect(await frame.evaluate(() => [document.documentElement.lang, document.documentElement.dir])).toEqual(["ar", "rtl"])
})

test("an application without a design of its own shows the platform's, through its own render", async ({ page }) => {
  const { renders } = await open(page, FLOW, { app: PLATFORM_DESIGN, appHtml: `<p id="who">Platform design for Partner App</p>` })
  const frame = await designFrame(page)
  await expect(frame.locator("#who")).toHaveText("Platform design for Partner App")
  expect(renders).toEqual(["/api/v1/applications/app/login-design?lang=en"])
})

test("the platform's own pages show the platform's design", async ({ page }) => {
  const { renders } = await open(page, "/login", { platformHtml: `<p id="who">Platform design</p>` })
  const frame = await designFrame(page)
  await expect(frame.locator("#who")).toHaveText("Platform design")
  expect(renders).toEqual(["/api/v1/platform/login-design?lang=en"])
})

test("the frame loads while the server is still rendering the design, and shows it on arrival", async ({ page }) => {
  // One after the other, the render and the frame's own page cost the panel two waits
  // (measured on a deployed instance, 2026-10-30). The render is held until the frame has loaded.
  let release!: () => void
  const holdRender = new Promise<void>((resolve) => {
    release = resolve
  })
  const frameLoaded = page.waitForResponse((response) => new URL(response.url()).pathname === "/login-design-frame.html")
  const { renders } = await open(page, "/login", { holdRender, platformHtml: `<p id="who">Platform design</p>` })

  // The frame's page has loaded while the render is still held: before, the frame waited
  // for the design, and this never resolved. Which of the two requests left first is the
  // browser's choice; both are out.
  await frameLoaded
  await expect.poll(() => renders).toEqual(["/api/v1/platform/login-design?lang=en"])
  await expect(panel(page)).toHaveAttribute("data-design-state", "pending")

  release()
  const frame = await designFrame(page)
  await expect(frame.locator("#who")).toHaveText("Platform design")
})

test("the page opens its connection to the API before its scripts", async ({ page }) => {
  await open(page, "/login")
  const head = await page.evaluate(() =>
    [...document.head.children].map((element) => ({
      tag: element.tagName.toLowerCase(),
      rel: element.getAttribute("rel"),
      href: element.getAttribute("href"),
      crossorigin: element.hasAttribute("crossorigin"),
    }))
  )
  const hints = head.filter((element) => element.rel === "preconnect")
  // Both connection pools: the typed client's credentialed calls, and the plain
  // anonymous fetches of an application's branding and a design.
  expect(hints.map(({ href, crossorigin }) => ({ href, crossorigin }))).toEqual(
    expect.arrayContaining([
      { href: "https://auth.example.com", crossorigin: false },
      { href: "https://auth.example.com", crossorigin: true },
    ])
  )
  expect(hints).toHaveLength(2)
  const firstScript = head.findIndex((element) => element.tag === "script")
  expect(head.findIndex((element) => element.rel === "preconnect")).toBeLessThan(firstScript)
})

test("with no design anywhere the panel stays plain, and nothing is fetched", async ({ page }) => {
  const { renders } = await open(page, FLOW, { app: null, platform: null })
  await expect(page.getByRole("heading", { level: 1 })).toBeVisible()
  await expect(panel(page).locator("iframe")).toHaveCount(0)
  await expect(panel(page)).toHaveAttribute("aria-hidden", "true")
  expect(renders).toEqual([])
})

test("with the panel hidden the form takes the whole page, and an application's own design keeps its panel", async ({
  page,
}) => {
  for (const path of ["/login", FLOW]) {
    const { renders } = await open(page, path, { app: null, platform: null, panelHidden: true })
    await expect(page.getByRole("heading", { level: 1 })).toBeVisible()
    await expect(panel(page)).toHaveCount(0)
    // The form half spans the page: no second column waits beside it.
    const width = await page.getByRole("main").evaluate((main) => main.parentElement!.getBoundingClientRect().width)
    expect(width).toBe(1440)
    expect(renders).toEqual([])
  }

  await open(page, FLOW, { app: OWN_DESIGN, platform: null, panelHidden: true, appHtml: `<p id="who">Own</p>` })
  await expect((await designFrame(page)).locator("#who")).toHaveText("Own")
})

/** Where the form stands, and what the corner holds. Runs in the page. */
const measureLayout = () => {
  const main = document.querySelector("main")!
  const form = main.firstElementChild!.getBoundingClientRect()
  return {
    columns: document.querySelector('[data-slot="auth-panel"]') ? 2 : 1,
    halfWidth: main.parentElement!.getBoundingClientRect().width,
    formCentre: form.x + form.width / 2,
    platformLogo: document.querySelector('header [data-slot="logo-mark"]') !== null,
  }
}
type Layout = ReturnType<typeof measureLayout>

/** The layout at this moment: read at once, with no waiting. */
const layoutNow = (page: Page) => page.evaluate(measureLayout)

/** Measures every frame that draws a page's form, from the first one. Call before navigating. */
async function sampleLayout(page: Page) {
  await page.addInitScript({
    content: `if (window.top === window) {
      const measure = ${measureLayout.toString()};
      const frames = (window.__layout = []);
      const tick = () => {
        if (document.querySelector("main")?.firstElementChild) frames.push(measure());
        requestAnimationFrame(tick);
      };
      requestAnimationFrame(tick);
    }`,
  })
}

const sampled = (page: Page) => page.evaluate(() => (window as unknown as { __layout: Layout[] }).__layout)

/** Waits until `count` more frames were drawn; a page that draws none never gets past it. */
async function moreFrames(page: Page, count: number) {
  await page.waitForFunction(() => (window as unknown as { __layout: Layout[] }).__layout.length > 0)
  const target = (await sampled(page)).length + count
  await page.waitForFunction((n) => (window as unknown as { __layout: Layout[] }).__layout.length >= n, target)
}

/** What the page keeps of the applications last seen without a panel. */
const keptPanelless = (page: Page) => page.evaluate(() => localStorage.getItem("auth.ui.panelless-apps"))

// The application's own switch (OI-348 A). The server names no design then; the case that
// sends one all the same holds the page to the switch alone.
for (const width of [1440, 390]) {
  for (const [what, app] of [["no design", null], ["a design of its own", OWN_DESIGN]] as const) {
    test(`at ${width}px every page of an application without the panel is one column, with ${what}`, async ({ page }) => {
      const requests: string[] = []
      page.on("request", (request) => requests.push(new URL(request.url()).pathname.toLowerCase()))
      for (const path of [FLOW, SETUP, ...["/logout", "/signed-out", "/sign-in-expired"].map((p) => `${p}?client_id=app`)]) {
        for (const platformLogo of [true, false]) {
          await open(page, path, { width, app, appPanelHidden: { platformLogo } })
          await expect(page.locator("main").getByRole("img", { name: "Partner App" })).toBeVisible()
          await expect(page.getByText("Secured by AuthSystem")).toBeVisible()
          expect(await layoutNow(page), path).toEqual({
            columns: 1,
            halfWidth: width,
            formCentre: width / 2,
            platformLogo,
          })
          // The corner's other side keeps its two controls.
          await expect(page.locator("header").getByRole("button")).toHaveCount(2)
        }
      }
      await page.screenshot({ path: test.info().outputPath(`no-panel-${app ? "own" : "none"}-${width}.png`), fullPage: true })
      expect(requests.filter((path) => path.includes("login-design"))).toEqual([])
    })
  }
}

for (const platformLogo of [true, false]) {
  test(`a return visit is one column from its first frame, the platform's logo ${platformLogo ? "shown" : "hidden"} as it was`, async ({
    page,
  }) => {
    await open(page, FLOW, { app: null, appPanelHidden: { platformLogo } })
    await expect(page.locator("main").getByRole("img", { name: "Partner App" })).toBeVisible()

    // The answer is held back: what the page draws now, it draws from the last visit.
    let release!: () => void
    const holdBranding = new Promise<void>((resolve) => {
      release = resolve
    })
    await open(page, FLOW, { app: OWN_DESIGN, appHtml: `<p id="who">Own</p>`, holdBranding })
    await expect(page.getByRole("heading", { level: 1 })).toBeVisible()
    await expect(page.locator("main").getByRole("img", { name: "Partner App" })).toHaveCount(0)
    expect(await layoutNow(page)).toEqual({ columns: 1, halfWidth: 1440, formCentre: 720, platformLogo })

    // The application shows the panel again: the answer rules, and the next visit starts so.
    release()
    await expect((await designFrame(page)).locator("#who")).toHaveText("Own")
    expect((await layoutNow(page)).columns).toBe(2)
    await open(page, FLOW, { app: OWN_DESIGN, holdBranding: new Promise(() => {}) })
    await expect(page.getByRole("heading", { level: 1 })).toBeVisible()
    expect(await layoutNow(page)).toMatchObject({ columns: 2, platformLogo: true })
  })
}

// A first visit, with nothing kept: the server says on the address that the application hides its
// panel, and no frame may show two columns. Every frame is measured while the answer is held back
// and across its arrival, because a check after the content cannot see a move.
for (const width of [1440, 390]) {
  for (const [word, platformLogo] of [["hidden", true], ["hidden_no_logo", false]] as const) {
    for (const [name, path] of [
      ["the sign-in page", FLOW],
      ["the organization step", SETUP],
      ["the sign-out confirmation", "/logout?client_id=app"],
      ["the signed-out page", "/signed-out?client_id=app"],
      ["the expired request", "/sign-in-expired?client_id=app"],
    ] as const) {
      test(`at ${width}px a first visit to ${name}, told "${word}", never moves`, async ({ page }) => {
        let release!: () => void
        const holdBranding = new Promise<void>((resolve) => {
          release = resolve
        })
        await sampleLayout(page)
        await open(page, `${path}&login_panel=${word}`, { width, app: null, appPanelHidden: { platformLogo }, holdBranding })
        await expect(page.getByRole("heading", { level: 1 })).toBeVisible()
        await moreFrames(page, 20)
        await expect(page.locator("main").getByRole("img", { name: "Partner App" })).toHaveCount(0)
        release()
        await expect(page.locator("main").getByRole("img", { name: "Partner App" })).toBeVisible()
        await moreFrames(page, 5)

        const layout = { columns: 1, halfWidth: width, formCentre: width / 2, platformLogo }
        expect((await sampled(page)).filter((frame) => JSON.stringify(frame) !== JSON.stringify(layout))).toEqual([])
      })
    }
  }
}

test("the same first visit without the word moves, which the frames above would show", async ({ page }) => {
  let release!: () => void
  const holdBranding = new Promise<void>((resolve) => {
    release = resolve
  })
  await sampleLayout(page)
  await open(page, FLOW, { app: null, appPanelHidden: { platformLogo: true }, holdBranding })
  await moreFrames(page, 5)
  release()
  await expect(panel(page)).toHaveCount(0)
  await moreFrames(page, 1)

  const frames = await sampled(page)
  expect(frames[0]).toMatchObject({ columns: 2, formCentre: 360 })
  expect(frames.at(-1)).toMatchObject({ columns: 1, formCentre: 720 })
})

test("the answer rules over the word: an application that shows its panel gets it, and nothing is kept", async ({
  page,
}) => {
  await open(page, `${FLOW}&login_panel=hidden`, { app: OWN_DESIGN, appHtml: `<p id="who">Own</p>` })
  await expect((await designFrame(page)).locator("#who")).toHaveText("Own")
  expect((await layoutNow(page)).columns).toBe(2)
  expect(await keptPanelless(page)).toBeNull()
})

test("a word for an application the server does not know keeps nothing, and the page is the platform's", async ({
  page,
}) => {
  await open(page, "/signed-out?client_id=unknown-app&login_panel=hidden_no_logo")
  await designFrame(page)
  expect(await layoutNow(page)).toMatchObject({ columns: 2, platformLogo: true })
  expect(await keptPanelless(page)).toBeNull()
})

test("under 1024px the panel is hidden and no design is fetched", async ({ page }) => {
  const { renders } = await open(page, FLOW, { width: 1023 })
  await expect(page.getByRole("heading", { level: 1 })).toBeVisible()
  await page.waitForTimeout(500)
  await expect(panel(page).locator("iframe")).toHaveCount(0)
  expect(renders).toEqual([])
})

test("links open a new tab, and the sign-in page stays where it is", async ({ page, context }) => {
  await open(page, FLOW)
  const frame = await designFrame(page)
  const link = frame.locator("#link")
  await expect(link).toHaveAttribute("target", "_blank")
  await expect(link).toHaveAttribute("rel", /\bnoopener\b/)

  const [popup] = await Promise.all([context.waitForEvent("page"), link.click()])
  await popup.waitForURL("https://partner.example/help")
  await expect(popup).toHaveTitle("Partner help")
  expect(new URL(page.url()).pathname).toBe("/login")
})

test("a design without colours follows the appearance, in light and dark and when the mode changes", async ({ page }) => {
  await open(page, FLOW)
  const frame = await designFrame(page)

  const pageColours = () =>
    page.evaluate(() => {
      const body = getComputedStyle(document.body)
      return { background: body.backgroundColor, color: body.color }
    })
  const frameColours = () =>
    frame.evaluate(() => {
      const html = getComputedStyle(document.documentElement)
      return { background: html.backgroundColor, color: html.color, scheme: html.colorScheme }
    })

  const light = await pageColours()
  expect(await frameColours()).toEqual({ ...light, scheme: "light" })

  // The visitor switches the mode with the page's own control.
  await page.getByRole("button", { name: "Theme" }).click()
  await page.getByRole("menuitem", { name: "Dark" }).click()
  await expect.poll(() => page.evaluate(() => document.documentElement.classList.contains("dark"))).toBe(true)
  const dark = await pageColours()
  expect(dark.background).not.toBe(light.background)
  await expect.poll(frameColours).toEqual({ ...dark, scheme: "dark" })
})

test("the platform's fonts reach the design", async ({ page }) => {
  await open(page, FLOW)
  const frame = await designFrame(page)
  const fonts = await frame.evaluate(async () => {
    await document.fonts.ready
    return {
      family: getComputedStyle(document.documentElement).fontFamily,
      latin: document.fonts.check("16px 'IBM Plex Sans Variable'", "Welcome"),
      arabic: document.fonts.check("16px 'IBM Plex Sans Arabic'", "مرحبًا"),
      loaded: [...document.fonts].filter((face) => face.status === "loaded").map((face) => face.family),
    }
  })
  expect(fonts.family).toContain("IBM Plex Sans")
  expect(fonts.latin).toBe(true)
  expect(fonts.arabic).toBe(true)
  expect(fonts.loaded.join("|")).toMatch(/IBM Plex Sans Variable/)
  expect(fonts.loaded.join("|")).toMatch(/IBM Plex Sans Arabic/)
})

test("a design that hides the platform's mark hides that mark alone: the application's logo stays above the form", async ({ page }) => {
  await open(page, FLOW, { app: OWN_DESIGN })
  await expect(page.locator("main").getByRole("img", { name: "Partner App" })).toBeVisible()
  await expect(page.locator("header").getByRole("img")).toHaveCount(0)
  // "Secured by" still names the platform.
  await expect(page.getByText("Secured by AuthSystem")).toBeVisible()
})

// The organization step has a header of its own rather than the flow's: it must still take the
// application's design and its choice of corner, or both change on the flow's last step.
for (const language of ["en", "ar"] as const) {
  test(`${language}: the organization step of an application's flow shows that application's design and its corner choice`, async ({
    page,
  }) => {
    const { renders } = await open(page, SETUP, {
      language,
      app: OWN_DESIGN,
      appHtml: `<p id="who">Own design</p>`,
    })
    const frame = await designFrame(page)

    await expect(frame.locator("#who")).toHaveText("Own design")
    expect(renders).toEqual([`/api/v1/applications/app/login-design?lang=${language}`])
    await expect(page.locator("main").getByRole("img", { name: "Partner App" })).toBeVisible()
    await expect(page.locator("header").getByRole("img")).toHaveCount(0)
  })
}

// The pages that name an application by the client id of their own address, with no request
// to resume, take its design and corner from the same hook (owner, 2026-10-29): they used to
// fetch the name and logo themselves and show the platform's design.
const NAMED_PAGES = ["/logout", "/signed-out", "/sign-in-expired"] as const
const SECURED_BY = { en: "Secured by AuthSystem", ar: "محمي بواسطة AuthSystem" }

for (const language of ["en", "ar"] as const) {
  for (const path of NAMED_PAGES) {
    test(`${language}: ${path} of an application shows that application's design, corner choice and trust marker`, async ({
      page,
    }) => {
      const { renders } = await open(page, `${path}?client_id=app`, {
        language,
        app: OWN_DESIGN,
        appHtml: `<p id="who">Own design</p>`,
      })
      const frame = await designFrame(page)

      await expect(frame.locator("#who")).toHaveText("Own design")
      expect(renders).toEqual([`/api/v1/applications/app/login-design?lang=${language}`])
      await expect(page.locator("main").getByRole("img", { name: "Partner App" })).toBeVisible()
      await expect(page.locator("header").getByRole("img")).toHaveCount(0)
      await expect(page.getByText(SECURED_BY[language])).toBeVisible()
    })
  }
}

for (const language of ["en", "ar"] as const) {
  for (const width of [375, 1440]) {
    test(`${language} at ${width}px: the sign-out pages of an application`, async ({ page }) => {
      for (const path of NAMED_PAGES) {
        await open(page, `${path}?client_id=app`, { language, width, app: OWN_DESIGN })
        // Under lg the panel is gone and the logo sits above the title: the form half alone
        // says which application this is.
        if (width >= 1024) await designFrame(page)
        await expect(page.getByRole("img", { name: "Partner App" })).toBeVisible()
        await page.screenshot({
          path: test.info().outputPath(`named-${path.slice(1)}-${language}-${width}.png`),
          fullPage: true,
        })
        const spill = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth)
        expect(spill, path).toBeLessThanOrEqual(0)
        await page.unrouteAll({ behavior: "wait" })
      }
    })
  }
}

test("a page naming a client id the server does not know is the platform's own, with the platform's design", async ({
  page,
}) => {
  // The catch-all answers this application's branding 404, as the API does for an unknown or
  // inactive one.
  const { renders } = await open(page, "/signed-out?client_id=unknown-app", { app: OWN_DESIGN })
  await designFrame(page)

  expect(renders).toEqual(["/api/v1/platform/login-design?lang=en"])
  await expect(page.locator("main").getByRole("img")).toHaveCount(0)
  await expect(page.getByText(/Secured by/)).toHaveCount(0)
})

test("a design cannot cover the form: a fixed, full-screen element stays inside the panel", async ({ page }) => {
  await open(page, FLOW, {
    app: OWN_DESIGN,
    appHtml: `<div id="cover" style="position:fixed;inset:0;width:100vw;height:100vh;z-index:2147483647;background:red"></div>`,
  })
  const frame = await designFrame(page)
  const cover = await frame.locator("#cover").boundingBox()
  const box = await panel(page).boundingBox()
  expect(cover!.width).toBeGreaterThan(100)
  expect(cover!.x).toBeGreaterThanOrEqual(box!.x - 1)
  expect(cover!.x + cover!.width).toBeLessThanOrEqual(box!.x + box!.width + 1)

  // What sits under the form's own controls is the form, not the frame.
  const email = page.getByRole("textbox").first()
  const point = await email.boundingBox()
  const hit = await page.evaluate(
    ([x, y]) => document.elementFromPoint(x, y)?.closest("iframe") === null,
    [point!.x + point!.width / 2, point!.y + point!.height / 2]
  )
  expect(hit).toBe(true)
  await email.fill("someone@example.com")
  await expect(email).toHaveValue("someone@example.com")
})

test("a render that fails leaves the plain panel", async ({ page }) => {
  await open(page, FLOW, { renderStatus: 500 })
  await expect(page.getByRole("heading", { level: 1 })).toBeVisible()
  await page.waitForTimeout(800)
  await expect(panel(page).locator("iframe")).toHaveCount(0)
  await expect(panel(page)).toHaveAttribute("aria-hidden", "true")
})

test("a frame that never answers is removed, and the panel stays plain", async ({ page }) => {
  await page.route("**/login-design-frame.html", (route) => route.fulfill({ status: 404, body: "gone" }))
  await open(page, FLOW)
  await expect(panel(page)).toHaveAttribute("data-design-state", "failed", { timeout: 10_000 })
  await expect(panel(page).locator("iframe")).toHaveCount(0)
  await expect(panel(page)).toHaveAttribute("aria-hidden", "true")
})

test("the frame is sandboxed exactly, and runs none of the design's scripts", async ({ page }) => {
  const errors: string[] = []
  page.on("pageerror", (error) => errors.push(error.message))
  await open(page, FLOW, {
    app: OWN_DESIGN,
    appHtml: `<p id="who">Own</p><script>document.title = "ran"</script><img src="data:," onerror="document.body.dataset.ran = 'yes'">`,
  })
  const frame = await designFrame(page)
  await expect(panel(page).locator("iframe")).toHaveAttribute(
    "sandbox",
    "allow-scripts allow-popups allow-popups-to-escape-sandbox"
  )
  // An opaque origin: the design's document reaches none of the page's storage.
  expect(await frame.evaluate(() => window.origin)).toBe("null")
  expect(await frame.evaluate(() => document.title)).not.toBe("ran")
  expect(await frame.evaluate(() => document.body.dataset.ran ?? "no")).toBe("no")
  expect(errors).toEqual([])
})

for (const language of ["en", "ar"] as const) {
  for (const width of [375, 1440]) {
    test(`${language} at ${width}px: the page with its design`, async ({ page }) => {
      await open(page, FLOW, {
        language,
        width,
        app: OWN_DESIGN,
        appHtml: `<style>body{margin:0}.p{box-sizing:border-box;min-height:100vh;display:flex;align-items:flex-end;padding:3rem;background:radial-gradient(circle at 20% 20%,color-mix(in oklch,var(--primary) 25%,transparent),transparent 60%),var(--muted)}</style><div class="p"><h2>${language === "ar" ? "أهلًا بك في Partner App" : "Welcome to Partner App"}</h2></div>`,
      })
      if (width >= 1024) await designFrame(page)
      else await expect(page.getByRole("heading", { level: 1 })).toBeVisible()
      await page.screenshot({ path: test.info().outputPath(`login-design-${language}-${width}.png`), fullPage: true })
      // No horizontal spill at either width.
      const spill = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth)
      expect(spill).toBeLessThanOrEqual(0)
    })
  }
}

/**
 * Carried from the phase 1 review: on the logout page the application is named by its
 * logo alone; a logo that fails to load leaves its name written instead.
 */
test("logout names the application when its logo fails to load", async ({ page }) => {
  await installAnonymousApi(page, async (route, url) => {
    if (url.pathname.toLowerCase() !== "/api/v1/applications/app/public-branding") return false
    await fulfillJson(route, { name: "Partner App", logoUrl: "https://auth.example.com/uploads/images/gone.webp" })
    return true
  })
  await page.route("https://auth.example.com/uploads/images/gone.webp", (route) => route.fulfill({ status: 404 }))
  await page.setViewportSize({ width: 1024, height: 900 })
  await page.goto("/logout?client_id=app")

  await expect(page.locator("main").getByText("Partner App", { exact: true })).toBeVisible()
  // The broken logo is dropped, not drawn.
  await expect(page.locator("main").getByRole("img", { name: "Partner App" })).toHaveCount(0)
})

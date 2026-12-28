import type { Page, Route } from "@playwright/test"

/** A signed-in token; `org_perm` carries organization-scoped codes ("{organizationId}:{code}"). */
function accessToken(organizationPermissions?: string[]) {
  const encode = (value: object) =>
    Buffer.from(JSON.stringify(value)).toString("base64url")
  return `${encode({ alg: "none", typ: "JWT" })}.${encode({
    exp: Math.floor(Date.now() / 1000) + 3600,
    ...(organizationPermissions?.length
      ? { org_perm: organizationPermissions }
      : {}),
  })}.signature`
}

export async function fulfillJson(route: Route, body: unknown, status = 200) {
  await route.fulfill({
    status,
    contentType: "application/json",
    body: JSON.stringify(body),
  })
}

/**
 * The answers every signed-in screen needs, whatever carries the request: the
 * isolated suite calls this from `page.route`, the browser harness from its real
 * API host (e2e/harness/route-adapter.ts). One copy, so the two cannot drift.
 * Returns false when the request is not one of the defaults.
 */
export async function answerAuthenticatedDefaults(
  route: Route,
  url: URL,
  permissions: string[],
  options?: {
    preferredLanguage?: string
    /**
     * The S08 requirement /me reports, read on every answer so a test can change
     * it mid-flow (a step-up). Absent: the field is omitted, as an older API does.
     */
    mfaRequirement?: () => string | undefined
    /** What /platform/branding answers; the default is the shipped preset (no appearance). */
    branding?: Record<string, unknown>
    /** The token's `org_perm` claims, as the API mints them for a member. */
    organizationPermissions?: string[]
    /** Whether the refresh token is delivered as the API's cookie; by default it is in the body. */
    cookieSession?: boolean
    /**
     * What the window that proves the person again asks for: by default the password alone, as
     * for the account /me answers here, which has no authenticator app (REVIEW-FIXES 152 NIT-7).
     */
    reauthentication?: Record<string, unknown>
  }
) {
  if (url.pathname.toLowerCase() === "/api/v1/auth/reauthentication" && route.request().method() === "GET") {
    await fulfillJson(route, {
      passkey: false,
      password: true,
      emailCode: false,
      secondStep: "None",
      canProveInPlace: true,
      ...options?.reauthentication,
    })
    return true
  }
  if (url.pathname.toLowerCase() === "/api/v1/auth/refresh") {
    await fulfillJson(route, {
      accessToken: accessToken(options?.organizationPermissions),
      refreshToken: options?.cookieSession ? "__cookie__" : "rotated-isolated-refresh",
    })
    return true
  }
  if (url.pathname.toLowerCase() === "/api/v1/auth/me") {
    await fulfillJson(route, {
      id: "99999999-9999-9999-9999-999999999999",
      email: "isolated@example.test",
      firstName: "Isolated",
      lastName: "Operator",
      preferredLanguage: options?.preferredLanguage ?? "en",
      timeZone: "UTC",
      roles: [],
      permissions,
      ...(options?.mfaRequirement ? { mfaRequirement: options.mfaRequirement() } : {}),
    })
    return true
  }
  // Nobody has saved a view of the Users page.
  if (url.pathname.toLowerCase() === "/api/v1/users/views" && route.request().method() === "GET") {
    await fulfillJson(route, [])
    return true
  }
  if (url.pathname.toLowerCase() === "/api/v1/platform/branding") {
    await fulfillJson(route, options?.branding ?? { platformName: "AuthSystem", staySignedInOffered: true })
    return true
  }
  // S13: the bot check is off, so no page loads Cloudflare's script (the shipped default).
  if (url.pathname.toLowerCase() === "/api/v1/platform/bot-defense") {
    await fulfillJson(route, { mode: "Off", siteKey: null })
    return true
  }
  if (url.pathname.toLowerCase() === "/api/v1/platform/password-policy") {
    await fulfillJson(route, {
      minimumLength: 8,
      requireUppercase: true,
      requireLowercase: true,
      requireDigit: true,
      requireSpecialCharacter: true,
    })
    return true
  }
  return false
}

export async function installAuthenticatedApi(
  page: Page,
  permissions: string[],
  handle: (route: Route, url: URL) => Promise<boolean>,
  options?: {
    preferredLanguage?: string
    organizationPermissions?: string[]
    /** What /platform/branding answers; the default is the shipped preset (no appearance). */
    branding?: Record<string, unknown>
    /** The S08 requirement /auth/me reports, read per answer (absent: the field is omitted). */
    mfaRequirement?: () => string | undefined
    /** Whether the refresh token is delivered as the API's cookie; by default it is in the body. */
    cookieSession?: boolean
  }
) {
  await page.addInitScript((refreshToken) => {
    localStorage.setItem("auth.refreshToken", refreshToken)
  }, options?.cookieSession ? "__cookie__" : "isolated-refresh")

  await page.route("**/api/v1/**", async (route) => {
    const url = new URL(route.request().url())
    if (await answerAuthenticatedDefaults(route, url, permissions, options)) return
    if (await handle(route, url)) return

    await fulfillJson(route, { title: "Unexpected isolated API request" }, 404)
  })
}

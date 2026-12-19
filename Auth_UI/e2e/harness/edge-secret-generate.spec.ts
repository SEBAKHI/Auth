import type { Page, Route } from "@playwright/test"
import { ar } from "../../packages/i18n/src/locales/ar"
import { en } from "../../packages/i18n/src/locales/en"
import {
  expectNoCrushedContent,
  expectNoShellOverflow,
} from "../isolated/layout-overflow"
import { ORIGINS, expect, test, type HarnessApi } from "./fixtures"

/**
 * OI-332 PR 2 (R2-23) in a real browser: the generation of the API Gateway's edge secret on the Secrets page,
 * under the console's real web.config CSP (the csp fixture fails any test on a violation beyond the register).
 *
 * The API host is the harness model: the endpoint, its answer and the secret it writes are pinned by the xUnit
 * suite (EdgeSecretGenerationTests). What is proven here is what only a built bundle in a browser decides:
 *   - the secret's row says it is needed only behind a proxy, and offers one Generate button while it is missing;
 *   - Generate runs the three confirmation steps in the secret's own words, never the signing key's warning or
 *     the gateway token's sentence, and ends on generate/edge-secret;
 *   - the value is revealed once, under its own title and with where it goes, never as a public key;
 *   - in Arabic the row reads right to left and nothing spills or is crushed, at desktop and phone widths.
 *
 * Deliberate break this file must catch: the reveal titled as the public key in
 * apps/console/src/pages/secrets/secrets-page.tsx.
 */

/** The address the seeded /me reports (e2e/isolated/mock-authenticated-api.ts). */
const ADMIN_EMAIL = "isolated@example.test"
const CODE = "123456"
const ROW = "GatewayEdgeSecret"
/** What the harness API answers as the new secret: the shape the generator writes, not a real one. */
const SECRET = "harness-edge-secret-0123456789abcdefghijklm"

type Language = "en" | "ar"
const COPY = { en, ar } as const

interface Seen {
  method: string
  path: string
  body: unknown
}

function statusPayload() {
  return {
    secretFileExists: true,
    secretFilePath: "C:/secrets/secrets.dpapi",
    machineName: "HARNESS",
    schemaVersion: 1,
    plainTextInForce: false,
    forwardingKeyRestart: "None",
    secrets: {
      JwtPrivateKeyPem: "Configured",
      JwtPublicKeyPem: "Configured",
      RefreshTokenHmacKey: "Configured",
      GatewayToken: "Configured",
      GatewayForwardingKey: "Configured",
      GatewayEdgeSecret: "NotConfigured",
      AccountDeletionIdentifierHmacKey: "Configured",
      PasswordPepper: "Configured",
      SmtpPassword: "NotConfigured",
      GoogleClientSecret: "Configured",
      TurnstileSecretKey: "Configured",
      "ConnectionStrings.AuthDb": "NotConfigured",
    },
  }
}

/** A ring that never rotated, for the keyring panels the page also shows. */
function keyringPayload() {
  return {
    currentKeyId: 1,
    processCurrentKeyId: 1,
    nextKeyId: null,
    processNextKeyId: null,
    inSync: true,
    legacyCutoverUtc: null,
    keys: [
      {
        id: 1,
        state: "Current",
        createdAtUtc: null,
        demotedAtUtc: null,
        verifyUntilUtc: null,
        webhookGraceUntilUtc: null,
        compromised: false,
        webhookKeyCount: 0,
        loadedInProcess: true,
      },
    ],
  }
}

async function json(route: Route, body: unknown, status = 200) {
  await route.fulfill({
    status,
    contentType: "application/json",
    body: JSON.stringify(body),
  })
}

/** The Secrets page's API, recording every write the page sends. */
async function serveSecrets(
  api: HarnessApi,
  seen: Seen[],
  preferredLanguage: Language = "en"
) {
  await api.useAuthenticated(
    ["secrets.manage"],
    async (route, url) => {
      const path = url.pathname.toLowerCase()
      const method = route.request().method()
      if (method !== "GET") {
        seen.push({ method, path, body: route.request().postDataJSON() })
      }
      if (method === "GET" && path === "/api/v1/admin/secrets/status") {
        await json(route, statusPayload())
        return true
      }
      if (method === "GET" && path === "/api/v1/admin/secrets/keyring") {
        await json(route, keyringPayload())
        return true
      }
      if (method === "POST" && path === "/api/v1/admin/secrets/challenges") {
        await json(route, {
          challengeId: "harness-challenge",
          maskedEmail: "i***@example.test",
          expiresAt: new Date(Date.now() + 5 * 60_000).toISOString(),
        })
        return true
      }
      if (
        method === "POST" &&
        path === "/api/v1/admin/secrets/challenges/harness-challenge/verify"
      ) {
        // What the API answers for this operation: nobody affected, the gateway alone to restart.
        await json(route, {
          operation: "GenerateEdgeSecret",
          affectedUsers: 0,
          approvalExpiresAt: new Date(Date.now() + 5 * 60_000).toISOString(),
          requiresApiRestart: false,
          requiresGatewayReconfiguration: true,
          details: [],
        })
        return true
      }
      if (
        method === "POST" &&
        path === "/api/v1/admin/secrets/generate/edge-secret"
      ) {
        await json(route, { secret: SECRET })
        return true
      }
      return false
    },
    { preferredLanguage }
  )
}

async function openSecrets(page: Page, language: Language) {
  await page.goto(`${ORIGINS.console}/admin/secrets`)
  await expect(page.locator("html")).toHaveAttribute(
    "dir",
    language === "ar" ? "rtl" : "ltr"
  )
  const name = page.getByText(ROW, { exact: true })
  await expect(name).toBeVisible()
  await expect(
    page.getByText(COPY[language].secrets.about.gatewayEdgeSecret)
  ).toBeVisible()
  return page.locator("li").filter({ has: name })
}

test("the edge secret generates from one button, in its own words, and is revealed once as a secret", async ({
  page,
  api,
}) => {
  const seen: Seen[] = []
  await serveSecrets(api, seen)

  const row = await openSecrets(page, "en")
  await expect(row.getByRole("button")).toHaveCount(1)
  await row.getByRole("button", { name: en.secrets.generate }).click()

  // 1. What is about to happen: the secret's own warning, not the signing key's.
  const confirm = page.getByRole("alertdialog", {
    name: en.secrets.confirmTitle,
  })
  await expect(confirm).toBeVisible()
  await expect(confirm).toContainText(en.secrets.edgeSecret.warning)
  await expect(confirm).not.toContainText(en.secrets.rotateWarning)
  await confirm
    .getByRole("button", { name: en.secrets.challengeContinue })
    .click()

  // 2. The emailed code.
  const challenge = page.getByRole("dialog", {
    name: en.secrets.challengeTitle,
  })
  await expect(challenge).toBeVisible()
  await challenge.locator("[data-slot=input-otp]").click()
  await page.keyboard.type(CODE)

  // 3. The cost, in the secret's own words: nobody is signed out, the proxy's rule, then the gateway.
  const impact = page.getByRole("alertdialog", { name: en.secrets.impactTitle })
  await expect(impact).toBeVisible()
  await expect(impact).toContainText(en.secrets.edgeSecret.impact)
  await expect(impact).toContainText(en.secrets.edgeSecret.impactGateway)
  await expect(impact).not.toContainText(en.secrets.impactGateway)
  await expect(impact).not.toContainText(en.secrets.impactRestart)
  await impact.locator("#secret-operation-confirm").fill(ADMIN_EMAIL)
  await impact.getByRole("button", { name: en.secrets.impactExecute }).click()

  // 4. The value, once, as what it is and where it goes.
  const reveal = page.getByRole("dialog", {
    name: en.secrets.edgeSecret.revealTitle,
  })
  await expect(reveal).toBeVisible()
  await expect(reveal).toContainText(en.secrets.edgeSecret.revealBody)
  await expect(reveal.getByRole("textbox")).toHaveValue(SECRET)
  await expect(
    page.getByRole("dialog", { name: en.secrets.publicKey })
  ).toHaveCount(0)

  const writes = seen.map(({ method, path }) => `${method} ${path}`)
  expect(writes).toEqual([
    "POST /api/v1/admin/secrets/challenges",
    "POST /api/v1/admin/secrets/challenges/harness-challenge/verify",
    "POST /api/v1/admin/secrets/generate/edge-secret",
  ])
  expect(seen[0].body).toEqual({ operation: "GenerateEdgeSecret" })
  expect(seen[2].body).toEqual({ challengeId: "harness-challenge" })
})

for (const viewport of [
  { name: "desktop", width: 1280, height: 900 },
  { name: "phone", width: 390, height: 844 },
]) {
  test(`Arabic: the edge secret's row reads right to left and nothing spills (${viewport.name})`, async ({
    page,
    api,
  }) => {
    await page.setViewportSize({
      width: viewport.width,
      height: viewport.height,
    })
    await serveSecrets(api, [], "ar")

    const row = await openSecrets(page, "ar")
    const generate = row.getByRole("button", { name: ar.secrets.generate })
    await expect(generate).toBeVisible()
    expect(
      await generate.evaluate((element) => getComputedStyle(element).direction)
    ).toBe("rtl")
    // A floor first, so a row that matches nothing cannot pass.
    const spill = await row.evaluate((element) => ({
      width: element.clientWidth,
      row: element.scrollWidth - element.clientWidth,
    }))
    expect(spill.width).toBeGreaterThan(0)
    expect(spill.row).toBe(0)
    await expectNoShellOverflow(
      page,
      `secrets edge secret, Arabic, ${viewport.name}`
    )
    await expectNoCrushedContent(
      page,
      `secrets edge secret, Arabic, ${viewport.name}`
    )
  })
}

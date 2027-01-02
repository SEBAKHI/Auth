import AxeBuilder from "@axe-core/playwright"
import { expect, test, type Page } from "@playwright/test"

import { fulfillJson, installAuthenticatedApi } from "./mock-authenticated-api"
import {
  answerOrganizationOwner,
  APP_CODE,
  ORG,
  OWNER_ORG_PERMISSIONS,
  ownerApiRecord,
} from "./organization-owner-api"
import { SHELL_INSET } from "./layout-overflow"
import { WCAG_TAGS, actionable, describeViolations } from "./axe-known-gaps"

/**
 * An automated WCAG 2.2 AA pass over the screens an administrator lives in.
 *
 * Be clear about what this is worth. axe finds roughly a third of WCAG failures
 * - contrast, missing accessible names, dangling ARIA references, wrong roles,
 * duplicate ids - and it finds them reliably. It cannot tell whether the tab
 * order makes sense, whether an error message is understandable when read
 * aloud, whether focus lands somewhere useful after a dialog closes, or whether
 * a colour carries meaning nothing else carries. Those stay a manual pass, and
 * the audit records them as still open.
 *
 * Both themes are scanned because the contrast rule is the one automation is
 * best at and it gives a different answer in each. Both directions are scanned
 * because RTL is a different layout path, not a mirrored one.
 */
const USER_ID = "0f8fad5b-d9cb-469f-a165-70867728950e"

const user = {
  id: USER_ID,
  email: "ada@example.test",
  firstName: "Ada",
  lastName: "Lovelace",
  displayName: "Ada Lovelace",
  status: "Active",
  emailConfirmed: true,
  phoneConfirmed: false,
  twoFactorEnabled: false,
  preferredLanguage: "en",
  timeZone: "UTC",
  isDeleted: false,
  roles: [],
  createdAt: "2026-08-01T09:00:00Z",
}

async function installConsole(
  page: Page,
  { theme, language }: { theme: "light" | "dark"; language: string }
) {
  await page.addInitScript((value) => {
    localStorage.setItem("theme", value)
  }, theme)
  await installAuthenticatedApi(
    page,
    [
      "users:read",
      "users:update",
      "users:manage",
      "users:delete",
      "applications:read",
      "auditlogs:read",
      "organizations:read",
      "notification-templates:read",
    ],
    async (route, url) => {
      if (url.pathname.toLowerCase() === `/api/v1/users/${USER_ID}`) {
        await fulfillJson(route, user)
        return true
      }
      await fulfillJson(
        route,
        Object.assign([], {
          users: [user],
          items: [user],
          applications: [],
          organizations: [],
          logs: [],
          templates: [],
          totalCount: 1,
          totalPages: 1,
          pageNumber: 1,
          pageSize: 20,
        })
      )
      return true
    },
    { preferredLanguage: language }
  )
}

/** The passkey options of a deployment that runs passkeys (S20). */
const PASSKEY_OPTIONS = {
  options: {
    challenge: "c2lnbi1pbi1jaGFsbGVuZ2U",
    rpId: "localhost",
    allowCredentials: [],
    userVerification: "required",
    timeout: 300_000,
  },
  expiresAt: "2099-01-01T00:00:00Z",
}

/** No session at all: the screen a person meets before signing in. */
async function installAnonymous(
  page: Page,
  {
    theme,
    language,
    staySignedInOffered = true,
    passkeys = false,
  }: {
    theme: "light" | "dark"
    language: string
    staySignedInOffered?: boolean
    /** Passkeys run here (S20); off as shipped, when their options answer 404. */
    passkeys?: boolean
  }
) {
  await page.addInitScript(
    ([themeValue, languageValue]) => {
      localStorage.setItem("theme", themeValue)
      localStorage.setItem("auth.language", languageValue)
    },
    [theme, language] as const
  )
  await page.route("**/api/v1/**", async (route, request) => {
    const path = new URL(request.url()).pathname.toLowerCase()
    if (path === "/api/v1/platform/branding") {
      // OI-280: the deployment's hint goes with passkeys that run.
      await fulfillJson(route, {
        platformName: "AuthSystem",
        staySignedInOffered,
        ...(passkeys
          ? {
              passkeySignInOffered: true,
              codeSignInOffered: true,
              primaryMethod: "password",
            }
          : {}),
      })
      return
    }
    if (path === "/api/v1/auth/passkeys/assertion/options") {
      if (passkeys) await fulfillJson(route, PASSKEY_OPTIONS)
      else await fulfillJson(route, { title: "Not Found" }, 404)
      return
    }
    if (path === "/api/v1/auth/passkeys/lookup") {
      // Every address has one here: the passkey screen is what is scanned.
      if (passkeys) await fulfillJson(route, { passkey: true })
      else await fulfillJson(route, { title: "Not Found" }, 404)
      return
    }
    if (passkeys && path === "/api/v1/auth/email-code/start") {
      await fulfillJson(route, {
        pendingId: "isolated-pending",
        maskedEmail: "a***@example.test",
        expiresAt: "2099-01-01T00:00:00Z",
      })
      return
    }
    await fulfillJson(route, { title: "Unauthenticated" }, 401)
  })
}

const SCREENS = [
  { name: "the user list", path: "/users" },
  { name: "a user's page", path: `/users/${USER_ID}` },
]

for (const screen of SCREENS) {
  for (const theme of ["light", "dark"] as const) {
    for (const language of ["en", "ar"] as const) {
      test(`${screen.name} passes WCAG AA in ${theme} ${language}`, async ({
        page,
      }) => {
        await installConsole(page, { theme, language })
        await page.goto(screen.path)
        await page.waitForSelector(SHELL_INSET)

        const results = await new AxeBuilder({ page })
          .withTags(WCAG_TAGS)
          .analyze()

        expect(actionable(results), describeViolations(results)).toEqual([])
      })
    }
  }
}

// The most-seen screen in the product, and the only one reached without a
// session - so it gets its own setup rather than the authenticated harness.
for (const theme of ["light", "dark"] as const) {
  for (const language of ["en", "ar"] as const) {
    test(`the sign-in screen passes WCAG AA in ${theme} ${language}`, async ({
      page,
    }) => {
      await installAnonymous(page, { theme, language })
      await page.goto("/login")
      await expect(page.getByRole("textbox").first()).toBeVisible()

      const results = await new AxeBuilder({ page }).withTags(WCAG_TAGS).analyze()

      expect(actionable(results), describeViolations(results)).toEqual([])
    })

    // OI-165: where the administrator decides, the same screen without its
    // "Stay signed in" box.
    test(`the sign-in screen without Stay signed in passes WCAG AA in ${theme} ${language}`, async ({
      page,
    }) => {
      await installAnonymous(page, { theme, language, staySignedInOffered: false })
      // The box is hidden while the branding is unknown too: wait for the answer.
      const answered = page.waitForResponse((response) =>
        new URL(response.url()).pathname.toLowerCase().endsWith("/platform/branding")
      )
      await page.goto("/login")
      await answered
      await expect(page.getByRole("textbox").first()).toBeVisible()
      // Gone only once the page has applied the answer.
      await expect(page.getByTestId("stay-signed-in-placeholder")).toHaveCount(0)
      await expect(page.getByRole("checkbox")).toHaveCount(0)

      const results = await new AxeBuilder({ page }).withTags(WCAG_TAGS).analyze()

      expect(actionable(results), describeViolations(results)).toEqual([])
    })
  }
}

// S20, as OI-280 PR A changed it: while passkeys run there is no passkey button
// for every visitor. OI-358: an address that has a passkey, and that this browser
// does not know, carries it under the password and under the code; one whose passkey
// worked here leads to the passkey screen, which shows the other ways in place
// (D-S20-16) once its window closed. All three, scanned. Deliberate break, verified red: the list's password
// item left without its words (axe: a button with no name).
for (const theme of ["light", "dark"] as const) {
  for (const language of ["en", "ar"] as const) {
    test(`the password step and the code screen with the passkey, and the passkey screen after a closed window, pass WCAG AA in ${theme} ${language}`, async ({
      page,
    }) => {
      await installAnonymous(page, { theme, language, passkeys: true })
      // The person closes every window the device opens.
      await page.addInitScript(() => {
        navigator.credentials.get = () =>
          Promise.reject(Object.assign(new Error("cancelled"), { name: "NotAllowedError" }))
      })
      // The first screen's shape comes with the branding answer. Before it the
      // page is the one-screen form, where Enter would submit an empty password
      // and nothing would ask about the address.
      const answered = page.waitForResponse((response) =>
        new URL(response.url()).pathname.toLowerCase().endsWith("/platform/branding")
      )
      await page.goto("/login")
      await answered
      await expect(page.getByTestId("stay-signed-in-placeholder")).toHaveCount(0)
      await expect(page.locator('input[type="password"]')).toHaveCount(0)
      await page.getByRole("textbox").first().fill("ada@example.test")
      // "Continue" in either language: the form's own submit.
      await page.getByRole("textbox").first().press("Enter")
      const passkey = page.getByTestId("passkey-sign-in").getByRole("button")
      const scan = async () => {
        const results = await new AxeBuilder({ page }).withTags(WCAG_TAGS).analyze()
        expect(actionable(results), describeViolations(results)).toEqual([])
      }
      await expect(page.locator('input[type="password"]')).toBeVisible()
      await expect(passkey).toBeEnabled()
      await scan()

      // The link to the code, under the passkey.
      await page.locator("button[data-variant=link]").last().click()
      await expect(page.locator("[data-slot=input-otp]")).toBeVisible()
      await expect(passkey).toBeEnabled()
      await scan()

      await page.evaluate(() =>
        localStorage.setItem(
          "auth.signIn.accounts",
          JSON.stringify([{ id: "ada", email: "ada@example.test", name: null, ways: ["passkey"] }])
        )
      )
      await page.reload()
      await page.locator("[data-account=ada]").click()
      await expect(passkey).toBeEnabled()
      await expect(passkey).toBeFocused()
      await expect(page.getByTestId("other-ways")).toBeVisible()
      await expect(
        page.getByTestId("other-ways").getByRole("button")
      ).toHaveCount(2)

      await scan()
    })
  }
}

// S20: Profile › Security › Passkeys, its add dialog and its removal's
// confirmation. One passkey carries the counter's warning, and one name is in
// Arabic: the owner's own text, in any script.
const PASSKEY_LIST = {
  rpId: "localhost",
  userHandle: "dXNlci1oYW5kbGU",
  passkeys: [
    {
      id: "aaaaaaaa-0000-0000-0000-000000000001",
      name: "Work laptop",
      createdAt: "2026-10-01T09:00:00Z",
      lastUsedAt: "2026-11-01T09:00:00Z",
      isBackupEligible: true,
      isBackedUp: true,
      lastCounterRegressionAt: null,
      credentialId: "Y3JlZC1sYXB0b3A",
    },
    {
      id: "aaaaaaaa-0000-0000-0000-000000000002",
      name: "مفتاح الأمان",
      createdAt: "2026-10-02T09:00:00Z",
      lastUsedAt: null,
      isBackupEligible: false,
      isBackedUp: false,
      lastCounterRegressionAt: "2026-11-02T09:00:00Z",
      credentialId: "Y3JlZC1rZXk",
    },
  ],
}

async function installProfile(
  page: Page,
  { theme, language }: { theme: "light" | "dark"; language: string }
) {
  await page.addInitScript((value) => {
    localStorage.setItem("theme", value)
  }, theme)
  await installAuthenticatedApi(
    page,
    ["users:read"],
    async (route, url) => {
      const path = url.pathname.toLowerCase()
      if (path === "/api/v1/users/me") {
        await fulfillJson(route, {
          ...user,
          id: "99999999-9999-9999-9999-999999999999",
          hasPassword: true,
          twoFactorEnabled: true,
          totpEnabled: true,
          qualifyingMfa: true,
          emailCodeAvailable: true,
          passkeyCount: 2,
          preferredLanguage: language,
        })
        return true
      }
      if (path === "/api/v1/auth/passkeys") {
        await fulfillJson(route, PASSKEY_LIST)
        return true
      }
      if (path === "/api/v1/auth/passkeys/registration/options") {
        await fulfillJson(route, {
          options: {
            challenge: "cmVnaXN0cmF0aW9uLWNoYWxsZW5nZQ",
            rp: { id: "localhost", name: "AuthSystem" },
            user: { id: "dXNlci1oYW5kbGU", name: "ada@example.test", displayName: "Ada Lovelace" },
            pubKeyCredParams: [{ type: "public-key", alg: -7 }],
          },
          expiresAt: "2099-01-01T00:00:00Z",
          emailCodeRequired: false,
        })
        return true
      }
      if (path === "/api/v1/auth/2fa/status") {
        await fulfillJson(route, { recoveryCodesRemaining: 8 })
        return true
      }
      return false
    },
    { preferredLanguage: language }
  )
}

for (const theme of ["light", "dark"] as const) {
  for (const language of ["en", "ar"] as const) {
    test(`the profile's passkeys, their add dialog and their removal pass WCAG AA in ${theme} ${language}`, async ({
      page,
    }) => {
      await installProfile(page, { theme, language })
      await page.goto("/profile?tab=security")
      const card = page.getByTestId("passkeys-card")
      await expect(card.getByTestId("passkey-row")).toHaveCount(2)

      const scan = async () => {
        // An overlay measured mid-animation blends with the backdrop: let every
        // open animation finish first (as platform-settings-tabs.spec.ts does).
        await page.evaluate(() => Promise.all(document.getAnimations().map((animation) => animation.finished)))
        const results = await new AxeBuilder({ page }).withTags(WCAG_TAGS).analyze()
        expect(actionable(results), describeViolations(results)).toEqual([])
      }
      await scan()

      // The add dialog: its first click asks for the options and the helper.
      await card.locator('button[data-variant="outline"]').click()
      const dialog = page.getByRole("dialog")
      await expect(dialog).toBeVisible()
      await scan()
      await page.keyboard.press("Escape")
      await expect(dialog).toHaveCount(0)

      // The removal's confirmation.
      await card.getByTestId("passkey-row").first().getByRole("button").nth(1).click()
      const confirmation = page.getByRole("alertdialog")
      await expect(confirmation).toBeVisible()
      await scan()
    })
  }
}

// OI-280 PR B (V-B13): the offer to add a passkey after a sign-in, and the set-up
// page's passkey beside the authenticator app, while passkeys run here and email is
// on. This device is said to make passkeys of its own (the offer's check e), as a
// laptop with a fingerprint reader or a phone answers; the account has none.
const ACCOUNT_WITHOUT_PASSKEY = {
  ...user,
  id: "99999999-9999-9999-9999-999999999999",
  hasPassword: true,
  twoFactorEnabled: false,
  totpEnabled: false,
  emailCodeEnabled: false,
  qualifyingMfa: false,
  emailCodeAvailable: true,
  passkeyCount: 0,
}

async function installPasskeyChoice(
  page: Page,
  {
    theme,
    language,
    mfaRequirement,
  }: { theme: "light" | "dark"; language: string; mfaRequirement?: () => string }
) {
  await page.addInitScript((value) => {
    localStorage.setItem("theme", value)
    Object.defineProperty(PublicKeyCredential, "isUserVerifyingPlatformAuthenticatorAvailable", {
      configurable: true,
      value: async () => true,
    })
  }, theme)
  await installAuthenticatedApi(
    page,
    ["users:read"],
    async (route, url) => {
      if (url.pathname.toLowerCase() === "/api/v1/users/me") {
        await fulfillJson(route, { ...ACCOUNT_WITHOUT_PASSKEY, preferredLanguage: language })
        return true
      }
      return false
    },
    {
      preferredLanguage: language,
      branding: { platformName: "AuthSystem", staySignedInOffered: true, passkeySignInOffered: true },
      mfaRequirement,
    }
  )
}

for (const theme of ["light", "dark"] as const) {
  for (const language of ["en", "ar"] as const) {
    test(`the offer to add a passkey passes WCAG AA in ${theme} ${language}`, async ({ page }) => {
      await installPasskeyChoice(page, { theme, language })
      await page.goto("/passkey/offer")
      // Add, Not now, and Don't ask again on this device: the screen, once it has decided.
      await expect(page.getByTestId("passkey-offer").getByRole("button")).toHaveCount(3)
      // An administrator with no app (these permissions): the sentence is on the page scanned.
      await expect(page.getByTestId("passkey-only-notice")).toBeVisible()
      const results = await new AxeBuilder({ page }).withTags(WCAG_TAGS).analyze()
      expect(actionable(results), describeViolations(results)).toEqual([])
    })

    // axe judges no contrast on an Arabic page (it takes the joined letters for an icon font), so the
    // colours, the same tokens in both languages, rest on the English run.
    test(`the home's card that suggests a passkey passes WCAG AA in ${theme} ${language}`, async ({
      page,
    }, testInfo) => {
      await installPasskeyChoice(page, { theme, language })
      await page.goto("/my-applications")
      const card = page.getByTestId("passkey-suggestion")
      await expect(card.getByRole("button")).toHaveCount(2)
      await expect(card.getByTestId("passkey-only-notice")).toBeVisible()
      // Whole between the page's edges: the page scrolls inside itself, so the shell never overflows.
      // Deliberate break, verified red: the card wider than the page.
      await card.scrollIntoViewIfNeeded()
      await expect(card).toBeInViewport({ ratio: 1 })
      await page.screenshot({ path: testInfo.outputPath(`passkey-card-${theme}-${language}.png`) })
      const results = await new AxeBuilder({ page }).withTags(WCAG_TAGS).analyze()
      expect(actionable(results), describeViolations(results)).toEqual([])
    })

    test(`the set-up page's passkey beside the app passes WCAG AA in ${theme} ${language}`, async ({ page }) => {
      await installPasskeyChoice(page, { theme, language, mfaRequirement: () => "enroll" })
      await page.goto("/users")
      await expect(page).toHaveURL(/\/two-factor\/required$/)
      await expect(page.getByTestId("set-up-add-passkey")).toBeVisible()
      await expect(page.getByTestId("passkey-only-notice")).toBeVisible()
      const results = await new AxeBuilder({ page }).withTags(WCAG_TAGS).analyze()
      expect(actionable(results), describeViolations(results)).toEqual([])
    })
  }
}

// The quick invite (owner, 2026-11-27): the invite dialog opened by an
// application's link shows the address alone and one sentence. Scanned in the
// state an inviter meets, with a screenshot of each for the record.
for (const theme of ["light", "dark"] as const) {
  for (const language of ["en", "ar"] as const) {
    test(`the quick invite dialog passes WCAG AA in ${theme} ${language}`, async ({
      page,
    }, testInfo) => {
      await page.addInitScript((value) => {
        localStorage.setItem("theme", value)
      }, theme)
      const recorded = ownerApiRecord()
      await installAuthenticatedApi(
        page,
        [],
        (route, url) => answerOrganizationOwner(route, url, recorded),
        {
          organizationPermissions: OWNER_ORG_PERMISSIONS,
          preferredLanguage: language,
        }
      )
      await page.goto(
        `/organizations/${ORG}?invite=1&role=org-member&application=${APP_CODE}&applicationRole=sales_rep`
      )
      const dialog = page.getByRole("dialog")
      await expect(dialog.getByRole("textbox")).toHaveCount(1)
      await expect(dialog.getByRole("combobox")).toHaveCount(0)
      await expect(
        dialog.locator('[data-slot="field-description"]')
      ).toBeVisible()
      await page.screenshot({
        path: testInfo.outputPath(`quick-invite-${theme}-${language}.png`),
      })

      const results = await new AxeBuilder({ page })
        .withTags(WCAG_TAGS)
        .analyze()
      expect(actionable(results), describeViolations(results)).toEqual([])
    })
  }
}

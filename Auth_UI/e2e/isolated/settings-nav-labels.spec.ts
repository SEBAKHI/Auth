import { expect, test } from "@playwright/test"

import { SUPPORTED_LANGUAGES } from "../../packages/i18n/src/languages"
import { SECTION_I18N } from "../../apps/console/src/pages/system-settings/lib/sections"
import { fulfillJson, installAuthenticatedApi } from "./mock-authenticated-api"

/**
 * Every section name in the system-settings index is read whole, in every
 * language.
 *
 * The labels carry `truncate`, so a column narrower than its longest name does
 * not overflow or wrap: it cuts the name to an ellipsis, silently. "Allowed web
 * origins (CORS)" and "Bot check (Cloudflare Turnstile)" were cut that way in
 * Arabic at the old `lg:w-56`, and no other check could see it. So this file
 * reads each label's own `scrollWidth` against its `clientWidth` — the only
 * place truncation shows.
 *
 * Every section the console knows is served, so a section added to
 * `SECTION_I18N` later is measured with no change here. The column width is
 * fixed from `lg` up, so one desktop viewport covers every desktop width.
 */
test.use({ viewport: { width: 1440, height: 900 } })

const sections = Object.keys(SECTION_I18N).map((key) => ({
  key,
  group: "security",
  editable: true,
  version: 0,
  rowVersion: null,
  fields: [
    {
      path: "Enabled",
      kind: "bool",
      effectiveValue: true,
      baselineValue: true,
      defaultValue: true,
      source: "file",
      restartRequired: false,
      isPendingRestart: false,
      readOnly: false,
      sensitive: false,
    },
  ],
}))

for (const { code } of SUPPORTED_LANGUAGES) {
  test(`no section name is cut short in ${code}`, async ({ page }) => {
    await installAuthenticatedApi(
      page,
      ["system-settings:manage"],
      async (route, url) => {
        if (url.pathname.toLowerCase() === "/api/v1/admin/system-settings") {
          await fulfillJson(route, {
            restartPending: false,
            dbOverridesUnavailable: false,
            sections,
          })
          return true
        }
        return false
      },
      { preferredLanguage: code }
    )

    await page.goto("/admin/system-settings")
    await page.getByRole("switch").first().waitFor()
    // Widths are only final once the page's own fonts have replaced the
    // fallback a label was first laid out in.
    await page.evaluate(() => document.fonts.ready)

    const labels = page.locator(
      'nav a[href^="/admin/system-settings/"] > span:first-child'
    )
    // A floor: a selector that matched nothing would pass every check below.
    await expect(labels).toHaveCount(sections.length)

    const cut = await labels.evaluateAll((spans) =>
      spans
        .filter((s) => s.scrollWidth > s.clientWidth)
        .map(
          (s) =>
            `${s.textContent} (needs ${s.scrollWidth - s.clientWidth}px more)`
        )
    )
    expect(cut).toEqual([])
  })
}

import { existsSync, readFileSync } from "node:fs"
import { join } from "node:path"

import { expect, it } from "vitest"

import { buildThemeVars, themeCss } from "@authsystem/ui/theme/build-theme"
import { DEFAULT_THEME_CONFIG } from "@authsystem/ui/theme/theme-config"

/**
 * OI-348 (B), G8: the account bar is a frame in other sites' pages and wears the
 * platform's stylesheet; a media query inside a frame measures the frame, 220px
 * wide on the widest window. Its two documents are marked, and the rules of the
 * narrower devices leave a marked document out. In a browser:
 * e2e/harness/account-bar.spec.ts.
 */
const accounts = existsSync(join(process.cwd(), "embed")) ? process.cwd() : join(process.cwd(), "apps/accounts")

it.each(["bar.html", "panel.html"])("embed/v1/%s keeps the computer's heights at every width", (file) => {
  const css = themeCss(
    buildThemeVars({ ...DEFAULT_THEME_CONFIG, controlSizeTablet: { preset: "compact" }, controlSizePhone: { preset: "comfortable" } })
  )
  const rules = [...css.matchAll(/@media [^{]+\{([^{]+)\{/g)].flatMap((match) => match[1].split(","))
  expect(rules).toHaveLength(4)

  const frame = new DOMParser().parseFromString(readFileSync(join(accounts, "embed/v1", file), "utf8"), "text/html")
  frame.body.innerHTML = '<p class="light"></p>'
  const page = document.implementation.createHTMLDocument()
  page.body.innerHTML = '<p class="light"></p>'
  for (const rule of rules) {
    expect(frame.querySelector(rule), rule).toBeNull()
    expect(page.querySelector(rule), rule).not.toBeNull()
  }
})

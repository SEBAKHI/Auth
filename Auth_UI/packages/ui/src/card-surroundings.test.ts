import { existsSync, readdirSync, readFileSync } from "node:fs"
import { join, relative, sep } from "node:path"

import { describe, expect, it } from "vitest"

/**
 * OI-348 (B): what is painted as a card gets the card's surroundings from one
 * rule of preset.css, `.bg-card`, and nothing else carries them. A chosen card
 * colour (Platform settings › Appearance) is therefore safe only while every
 * card is painted by that very class. This reads the sources of both sites.
 */

const ROOT = existsSync(join(process.cwd(), "packages/ui/src")) ? process.cwd() : join(process.cwd(), "../..")

const sources = ["apps/console", "apps/accounts", "packages"].flatMap((folder) =>
  (readdirSync(join(ROOT, folder), { recursive: true }) as string[])
    .filter((path) => /\.(tsx?|css)$/.test(path) && !/\.(test|spec)\.|\.d\.ts$/.test(path))
    .filter((path) => !path.split(sep).some((part) => /^(node_modules|coverage|dist.*)$/.test(part)))
    .map((path) => join(ROOT, folder, path))
    .map((path) => ({
      path: relative(ROOT, path).split(sep).join("/"),
      // Comments name the class freely.
      text: readFileSync(path, "utf8").replace(/\/\*[\s\S]*?\*\//g, ""),
    }))
)

/** The quoted strings of the sources that paint a card, with the file each is in. */
const painted = sources
  .filter(({ path }) => path.endsWith("x"))
  .flatMap(({ path, text }) =>
    [...text.matchAll(/(["'`])((?:(?!\1)[\s\S])*bg-card(?:(?!\1)[\s\S])*)\1/g)].map((match) => ({
      path,
      classes: match[2].split(/\s+/),
    }))
  )

describe("whatever is painted as a card", () => {
  it("is found: the card, the alert, the save bar and the editor's preview", () => {
    expect([...new Set(painted.map(({ path }) => path))].sort()).toEqual([
      "apps/console/src/components/appearance/appearance-editor.tsx",
      "apps/console/src/pages/system-settings/components/section-form.tsx",
      "packages/ui/src/alert.tsx",
      "packages/ui/src/card.tsx",
    ])
  })

  it("is painted by the class the rule is written for: no variant, no opacity, no other way", () => {
    for (const { path, classes } of painted) {
      expect(classes.filter((name) => name.includes("bg-card")), path).toEqual(["bg-card"])
    }
    // Beside the class: two charts draw a segment's edge in the card's colour, and a
    // sign-in page design is handed the value.
    expect(
      sources
        .filter(({ path, text }) => path !== "packages/ui/src/preset.css" && /--card(?![\w-])|--color-card\b/.test(text))
        .map(({ path }) => path)
        .sort()
    ).toEqual([
      "apps/console/src/pages/dashboard/hero-health-card.tsx",
      "apps/console/src/pages/dashboard/share-bar-card.tsx",
      "packages/ui/src/login-design/design-tokens.ts",
    ])
    expect(sources.filter(({ path, text }) => path.endsWith(".css") && text.includes("bg-card")).map(({ path }) => path)).toEqual([
      "packages/ui/src/preset.css",
    ])
  })

  it("sets a text colour of its own: a colour inherited from the page was computed outside the card", () => {
    for (const { path, classes } of painted) {
      expect(classes.some((name) => ["text-card-foreground", "text-destructive"].includes(name)), path).toBe(true)
    }
  })

  it("never sets a mode on the same element: there the card's tokens would be made of themselves", () => {
    for (const { path, classes } of painted) {
      expect(classes.filter((name) => name === "light" || name === "dark"), path).toEqual([])
    }
  })
})

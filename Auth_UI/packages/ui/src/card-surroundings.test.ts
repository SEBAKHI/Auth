import { existsSync, readdirSync, readFileSync } from "node:fs"
import { join, relative, sep } from "node:path"

import { describe, expect, it } from "vitest"

/**
 * OI-348 (B), OI-352: what is painted as a card, and what opens over the page, gets
 * the card's surroundings and its outline from one rule of preset.css each, written
 * for `.bg-card` and `.bg-popover`, and nothing else carries them. A chosen card
 * colour or border (Platform settings › Appearance) is therefore safe only while
 * each is painted by that very class. This reads the sources of both sites.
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
      text: readFileSync(path, "utf8").replace(/\/\*[\s\S]*?\*\/|(?<=^|\s)\/\/.*$/gm, ""),
    }))
)

/** The quoted strings of the sources that name a class of paint, each on its line, with the file it is in. */
const paintedBy = (paint: string) =>
  sources
    .filter(({ path }) => path.endsWith("x"))
    .flatMap(({ path, text }) =>
      [...text.matchAll(new RegExp(`(["'\`])((?:(?!\\1).)*${paint}(?:(?!\\1).)*)\\1`, "g"))].map((match) => ({
        path,
        classes: match[2].split(/\s+/),
      }))
    )
const painted = paintedBy("bg-card")

// One entry for each surface, not for each file: a file that holds two cannot lose one unseen.
describe("whatever is painted as a card", () => {
  it("is found: the card, the alert, the table, the save bar and the editor's preview", () => {
    expect(painted.map(({ path }) => path).sort()).toEqual([
      "apps/console/src/components/appearance/appearance-editor.tsx",
      "apps/console/src/components/appearance/appearance-editor.tsx",
      "apps/console/src/components/appearance/appearance-editor.tsx",
      "apps/console/src/pages/system-settings/components/section-form.tsx",
      "packages/ui/src/alert.tsx",
      "packages/ui/src/alert.tsx",
      "packages/ui/src/card.tsx",
      "packages/ui/src/data-table/data-table.tsx",
      "packages/ui/src/data-table/data-table.tsx",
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

describe("whatever opens over the page", () => {
  // A list the browser draws and the ground of a title inside a menu name the class in a
  // variant: they paint a part, and take their surroundings from what holds them.
  const surfaces = paintedBy("bg-popover").filter(({ classes }) => classes.includes("bg-popover"))

  it("is found: menus, lists, dialogs, side sheets, a chart's tooltip and the preview's menu", () => {
    expect(surfaces.map(({ path }) => path.replace("packages/ui/src/", "")).sort()).toEqual([
      "alert-dialog.tsx",
      "apps/console/src/components/appearance/appearance-editor.tsx",
      "calendar.tsx",
      "chart.tsx",
      "command.tsx",
      "dialog.tsx",
      "dropdown-menu.tsx",
      "dropdown-menu.tsx",
      "menubar.tsx",
      "menubar.tsx",
      "popover.tsx",
      "select.tsx",
      "select.tsx",
      "select.tsx",
      "sheet.tsx",
    ])
  })

  it("has the browser's own list of options with it", () => {
    const [select] = paintedBy("bg-popover").filter(({ path }) => path.endsWith("/native-select.tsx"))
    expect(select.classes).toEqual(
      expect.arrayContaining(["[&>option]:bg-popover", "[&>option]:text-popover-foreground"])
    )
  })

  it("sets the text colour that goes with it, and no line colour of its own, as cards do not", () => {
    for (const { path, classes } of surfaces) {
      if (!path.endsWith("select.tsx")) expect(classes, path).toContain("text-popover-foreground")
    }
    for (const { path, classes } of [...surfaces, ...painted]) {
      expect(classes.filter((name) => /(^|:)(ring|border)-(foreground|border)\b/.test(name)), path).toEqual([])
    }
  })
})

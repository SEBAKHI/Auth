import { describe, expect, it } from "vitest"

/**
 * What the API may refuse until the administrator proves who they are has to be sent through
 * `withRecentProof`: sent bare, the refusal is a toast nobody can act on. No runtime assertion
 * sees a screen that forgets it, so the source is the test, and a new screen that sends one of
 * these is held to it.
 *
 * Deliberate break, verified red: one call sent bare.
 */
const sources = import.meta.glob(
  ["../**/*.ts", "../**/*.tsx", "!../**/*.test.*"],
  { eager: true, query: "?raw", import: "default" }
) as Record<string, string>

const PROVED = [
  ["DELETE", "/api/v1/Users/{id}"],
  ["DELETE", "/api/v1/Users/{id}/permanent"],
  ["POST", "/api/v1/Users/{id}/roles"],
  ["POST", "/api/v1/Users/bulk"],
  ["POST", "/api/v1/Users/{id}/permissions"],
  ["POST", "/api/v1/Roles/{id}/permissions"],
  ["POST", "/api/v1/Roles/{id}/users"],
  ["POST", "/api/v1/Permissions/{id}/users"],
  ["PUT", "/api/v1/admin/system-settings/{sectionKey}"],
  ["POST", "/api/v1/admin/system-settings/{sectionKey}/reset"],
  ["POST", "/api/v1/notification-layouts/{id}/publish"],
  ["DELETE", "/api/v1/notification-layouts/{id}"],
  ["POST", "/api/v1/notification-templates/{id}/publish"],
  ["POST", "/api/v1/notification-templates/{id}/rollback"],
  ["POST", "/api/v1/notification-templates/{id}/unpublish"],
  ["POST", "/api/v1/notification-templates/{id}/test-send"],
  ["DELETE", "/api/v1/notification-templates/{id}"],
] as const

describe("a request that may need a recent proof", () => {
  it.each(PROVED)("%s %s is sent through the window", (method, path) => {
    const calls = Object.entries(sources).flatMap(([file, source]) =>
      [...source.matchAll(new RegExp(`api\\.${method}\\(\\s*"([^"]+)"`, "g"))]
        .filter((call) => call[1] === path)
        .map((call) => ({
          file,
          source,
          before: source.slice(0, call.index).trimEnd().slice(-160),
        }))
    )

    expect(calls.length).toBeGreaterThan(0)
    for (const { file, source, before } of calls) {
      // Written inside the call, or a function of its own that is handed to it.
      const named = /const (\w+) = async \(\) => \{[^;]*$/.exec(before)?.[1]
      if (named) expect(source, file).toContain(`withRecentProof(${named})`)
      else expect(before, file).toMatch(/withRecentProof\([^;]*$/)
    }
  })
})

/**
 * The applications whose sign-in pages this browser last saw without a panel, so a return
 * visit draws one column from its first frame instead of two columns that become one when
 * the application's answer comes. Kept beside the appearance's own cached copies
 * (`theme/apply-theme.ts`), by client id: one application never answers for another.
 *
 * Nothing about a design is kept, only that there was no panel and whether the platform's
 * logo stood in the corner. It is read while the answer is unknown and never after it.
 */
export const PANELLESS_APPLICATIONS_KEY = "auth.ui.panelless-apps"

/** How many are kept, newest first; past this the one seen longest ago is forgotten. */
export const MAX_PANELLESS_APPLICATIONS = 5

export type PanellessApplication = { clientId: string; platformLogoShown: boolean }

function readAll(): PanellessApplication[] {
  try {
    const value: unknown = JSON.parse(window.localStorage.getItem(PANELLESS_APPLICATIONS_KEY) ?? "[]")
    return Array.isArray(value)
      ? value.filter(
          (entry): entry is PanellessApplication =>
            typeof entry?.clientId === "string" && typeof entry.platformLogoShown === "boolean"
        )
      : []
  } catch {
    // Storage is absent in privacy-restricted contexts, and another bundle's value may not parse.
    return []
  }
}

function writeAll(entries: PanellessApplication[]): void {
  try {
    if (entries.length === 0) window.localStorage.removeItem(PANELLESS_APPLICATIONS_KEY)
    else window.localStorage.setItem(PANELLESS_APPLICATIONS_KEY, JSON.stringify(entries))
  } catch {
    // Losing it only costs the next visit its first frame.
  }
}

/** What this browser last saw of the application, or null when it had a panel or was never seen. */
export function readPanellessApplication(clientId: string): PanellessApplication | null {
  return readAll().find((entry) => entry.clientId === clientId) ?? null
}

/** The application's settled answer has no panel. */
export function rememberPanellessApplication(application: PanellessApplication): void {
  const others = readAll().filter((entry) => entry.clientId !== application.clientId)
  writeAll([application, ...others].slice(0, MAX_PANELLESS_APPLICATIONS))
}

/** The application's settled answer has a panel, or the server serves no pages for it. */
export function forgetPanellessApplication(clientId: string): void {
  const entries = readAll()
  const others = entries.filter((entry) => entry.clientId !== clientId)
  if (others.length !== entries.length) writeAll(others)
}

import { QueryClient, QueryClientProvider, useQuery } from "@tanstack/react-query"
import { cleanup, render, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { createMemoryRouter, RouterProvider } from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"
import { TooltipProvider } from "@authsystem/ui/tooltip"

/**
 * An application › Templates, above the list (OI-348 A): the switch that shows or hides the
 * panel on its pages, and, hidden, the one for the platform's logo. Each save names only the
 * switch that was clicked, so a page opened earlier cannot put back what another administrator
 * changed in the other. Breaks: send both values; show the second switch beside a shown panel;
 * leave a reader without the permission a live switch; keep naming the active design as what
 * visitors see.
 */

const put = vi.fn()

vi.mock("@authsystem/api/client", () => ({
  api: { GET: vi.fn(), PUT: (...args: unknown[]) => put(...args), POST: vi.fn(), DELETE: vi.fn() },
}))
vi.mock("@/components/login-designs/login-design-api", async (importOriginal) => ({
  ...(await importOriginal<typeof import("@/components/login-designs/login-design-api")>()),
  listDesigns: () =>
    Promise.resolve([
      { id: "d1", name: "Autumn", isActive: true, showPlatformLogo: true, contentHash: "h1", createdAt: "2026-10-01T10:00:00Z" },
    ]),
}))

import ApplicationLoginDesignsTab from "./application-login-designs-tab"

const APP_ID = "11111111-1111-1111-1111-111111111111"
const NO_PANEL = "Visitors see no panel: the sign-in form takes the whole page."

/** What the server holds: a save changes what it names, and the page's next read returns it. */
let server: Record<string, unknown>

/** The application page around the tab: the tab reads the application from the page's own query. */
function ApplicationPage({ canUpdate }: { canUpdate: boolean }) {
  const { data } = useQuery({ queryKey: ["applications", APP_ID], queryFn: () => Promise.resolve({ ...server }) })
  return data ? <ApplicationLoginDesignsTab application={data as never} canUpdate={canUpdate} /> : null
}

async function renderTab(application: Record<string, unknown> = {}, canUpdate = true) {
  server = { id: APP_ID, code: "crm", name: "Example CRM", ...application }
  const client = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } })
  const router = createMemoryRouter([{ path: "/", element: <ApplicationPage canUpdate={canUpdate} /> }])
  render(
    <QueryClientProvider client={client}>
      <TooltipProvider>
        <RouterProvider router={router} />
      </TooltipProvider>
    </QueryClientProvider>
  )
  await screen.findByRole("link", { name: "Autumn" })
}

const panelSwitch = () => screen.getByRole("switch", { name: "Show the panel beside the sign-in form" })
const logoSwitch = () => screen.queryByRole("switch", { name: "Show the platform logo" })
const bodies = () => put.mock.calls.map(([path, init]) => [path, init.params.path.id, init.body])

beforeEach(async () => {
  await i18n.changeLanguage("en")
  put.mockReset()
  put.mockImplementation((_path: string, { body }: { body: { shown?: boolean; platformLogoShown?: boolean } }) => {
    const saved = {
      loginPanelShown: body.shown ?? server.loginPanelShown ?? true,
      loginPlatformLogoShown: body.platformLogoShown ?? server.loginPlatformLogoShown ?? true,
    }
    server = { ...server, ...saved }
    return Promise.resolve({ data: saved })
  })
})
afterEach(cleanup)

describe("the panel's switch on an application's Templates tab", () => {
  it("is on for an application that never chose, with no second switch, and the list names its active design", async () => {
    await renderTab()

    expect(panelSwitch()).toBeChecked()
    expect(panelSwitch()).toHaveAccessibleName("Show the panel beside the sign-in form")
    expect(logoSwitch()).toBeNull()
    expect(screen.getByText("Visitors see: Autumn")).toBeInTheDocument()
  })

  it("switched off, saves at once and alone, then offers the logo's own switch, which also saves alone", async () => {
    await renderTab()
    await userEvent.click(panelSwitch())

    expect(await screen.findByText(NO_PANEL)).toBeInTheDocument()
    expect(bodies()).toEqual([
      ["/api/v1/Applications/{id}/login-panel", APP_ID, { shown: false }],
    ])
    expect(panelSwitch()).not.toBeChecked()
    expect(logoSwitch()).toBeChecked()
    expect(screen.queryByText("Visitors see: Autumn")).toBeNull()

    await waitFor(() => expect(logoSwitch()).toBeEnabled())
    await userEvent.click(logoSwitch()!)

    await waitFor(() => expect(logoSwitch()).not.toBeChecked())
    expect(bodies()[1][2]).toEqual({ platformLogoShown: false })
    expect(panelSwitch()).not.toBeChecked()
  })

  it("switched on again, keeps the choice made for the logo and names the active design", async () => {
    await renderTab({ loginPanelShown: false, loginPlatformLogoShown: false })
    expect(logoSwitch()).not.toBeChecked()

    await userEvent.click(panelSwitch())

    expect(await screen.findByText("Visitors see: Autumn")).toBeInTheDocument()
    expect(bodies()[0][2]).toEqual({ shown: true })
    expect(server.loginPlatformLogoShown).toBe(false)
    expect(logoSwitch()).toBeNull()
  })

  it("a page opened earlier leaves another administrator's choice for the logo alone", async () => {
    await renderTab()
    // Somebody else hides the platform's logo; this page still holds it as shown.
    server = { ...server, loginPlatformLogoShown: false }

    await userEvent.click(panelSwitch())

    await waitFor(() => expect(logoSwitch()).toBeEnabled())
    expect(logoSwitch()).not.toBeChecked()
    expect(server).toMatchObject({ loginPanelShown: false, loginPlatformLogoShown: false })
  })

  it("returns to what is stored when the save fails", async () => {
    put.mockResolvedValue({ error: { status: 500 } })
    await renderTab()
    await userEvent.click(panelSwitch())

    await waitFor(() => expect(panelSwitch()).toBeEnabled())
    expect(put).toHaveBeenCalledTimes(1)
    expect(panelSwitch()).toBeChecked()
    expect(screen.getByText("Visitors see: Autumn")).toBeInTheDocument()
  })

  it("shows both choices to a reader who may not change them, disabled", async () => {
    await renderTab({ loginPanelShown: false, loginPlatformLogoShown: true }, false)

    expect(panelSwitch()).toBeDisabled()
    expect(logoSwitch()).toBeDisabled()
    expect(screen.getByText(NO_PANEL)).toBeInTheDocument()
  })
})

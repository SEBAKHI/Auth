import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { act, cleanup, render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { createMemoryRouter, RouterProvider } from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"
import { currentColorHex } from "@authsystem/ui/theme/build-theme"
import { toThemeConfig, toThemeRequest, type ThemeConfig } from "@authsystem/ui/theme/theme-config"

/**
 * An application's own appearance (an application › Appearance): a switch and
 * the platform's editor, in which each choice is the application's own or the
 * platform's (OI-353). It starts with every choice the platform's, takes no
 * edit while off, sends the whole appearance and the names of its own choices
 * when on, and keeps the saved ones when switched off with nothing edited. Its
 * preview is painted by what its pages would show: the console never takes an
 * application's colours.
 */

const put = vi.fn()

vi.mock("@authsystem/api/client", () => ({
  api: {
    GET: vi.fn(),
    PUT: (...args: unknown[]) => put(...args),
    POST: vi.fn(),
    DELETE: vi.fn(),
  },
}))

vi.mock("@authsystem/ui/theme-provider", () => ({
  useTheme: () => ({ resolvedTheme: "light" }),
  useResolvedTheme: () => "light",
}))

// The platform's appearance: Stone and Amber, large corners, and a colour of its
// own for cards, for their border, for the side menu and for its selected item.
const custom = (light: string, dark: string) => ({ preset: "custom", light, dark })
const PLATFORM = toThemeConfig({
  base: { preset: "stone" },
  theme: { preset: "amber" },
  chart: { preset: "cyan" },
  radius: "large",
  menuAccent: "subtle",
  card: custom("#dbeafe", "#1e3a8a"),
  cardBorder: custom("#0d9488", "#f59e0b"),
  sidebar: custom("#14532d", "#dcfce7"),
  sidebarActive: custom("#b91c1c", "#facc15"),
})
// As an application starts from it and copies it: without the menu its pages do not have.
const forAnApplication = (theme: ThemeConfig) => ({ ...theme, sidebar: null, sidebarActive: null })
const FOR_AN_APPLICATION = forAnApplication(PLATFORM)
const setThemePreview = vi.fn()

// The platform's appearance as the provider has it now, which another tab can change.
let platformNow = PLATFORM
const readers = new Set<() => void>()
const platformBecomes = (theme: ThemeConfig) =>
  act(() => {
    platformNow = theme
    readers.forEach((read) => read())
  })

vi.mock("@authsystem/ui/branding", async () => {
  const { useSyncExternalStore } = await import("react")
  const subscribe = (read: () => void) => {
    readers.add(read)
    return () => void readers.delete(read)
  }
  return {
    useBranding: () => ({ isPending: false }),
    useThemePreview: () => ({ savedTheme: useSyncExternalStore(subscribe, () => platformNow), setThemePreview }),
  }
})

import ApplicationAppearanceTab from "./application-appearance-tab"

const APP_ID = "11111111-1111-1111-1111-111111111111"
// The application's own: Mauve and Violet, small corners.
const OWN = {
  base: { preset: "mauve", light: null, dark: null },
  theme: { preset: "violet", light: null, dark: null },
  chart: { preset: "violet", light: null, dark: null },
  radius: "small",
  menuAccent: "bold",
  controlSize: { preset: "compact", px: null },
  tableRowHeight: { preset: "comfortable", px: null },
}

function application(overrides: Record<string, unknown> = {}) {
  return { id: APP_ID, code: "crm", name: "Example CRM", themeEnabled: false, theme: null, ...overrides }
}

function renderTab(app = application(), canUpdate = true) {
  const client = new QueryClient({ defaultOptions: { mutations: { retry: false } } })
  const router = createMemoryRouter(
    [{ path: "/", element: <ApplicationAppearanceTab application={app as never} canUpdate={canUpdate} /> }],
    { initialEntries: ["/"] }
  )
  render(
    <QueryClientProvider client={client}>
      <RouterProvider router={router} />
    </QueryClientProvider>
  )
  return client
}

const theSwitch = () => screen.getByRole("switch", { name: "Customize this application's appearance" })
const baseColour = () => screen.getByRole("combobox", { name: "Base color" })
// The appearance card's own Save: the logo display size card above it has one too.
const saveButton = () =>
  within(theSwitch().closest<HTMLElement>('[data-slot="card"]')!).getByRole("button", { name: "Save" })
const everyAsThePlatform = () => screen.getByRole("button", { name: "Every choice as the platform" })
const colour = (name: string) => screen.getByRole("combobox", { name })
async function choose(name: string, option: string) {
  await userEvent.click(colour(name))
  await userEvent.click(await screen.findByRole("option", { name: option }))
}
const group = (name: string) => screen.getByRole("radiogroup", { name })
const option = (name: string, of: string) => within(group(of)).getByRole("radio", { name })
/** The preview's own stylesheet. */
const previewCss = () =>
  [...document.head.querySelectorAll("style")]
    .map((element) => element.textContent ?? "")
    .find((text) => text.includes('[data-appearance-scope="application-appearance"]'))!
async function savedBody() {
  await userEvent.click(saveButton())
  await waitFor(() => expect(put).toHaveBeenCalledTimes(1))
  return put.mock.calls[0][1].body
}

beforeEach(async () => {
  await i18n.changeLanguage("en")
  platformNow = PLATFORM
  put.mockImplementation((_path: string, { body }: { body: { enabled: boolean; theme: unknown; ownChoices: unknown } }) =>
    Promise.resolve({
      data: { enabled: body.enabled, theme: body.theme ?? OWN, ownChoices: body.ownChoices },
      response: new Response(null, { status: 200 }),
    })
  )
})

afterEach(() => {
  cleanup()
  vi.clearAllMocks()
  document.head.innerHTML = ""
})

describe("application appearance tab", () => {
  it("starts off, with every choice the platform's, and takes no edit while off", () => {
    renderTab()

    expect(theSwitch()).not.toBeChecked()
    expect(baseColour()).toHaveTextContent("As the platform")
    expect(baseColour().closest("fieldset")).toBeDisabled()
    expect(saveButton()).toBeDisabled()
  })

  it("switched on, saves the whole appearance it shows, none of it its own", async () => {
    renderTab()

    await userEvent.click(theSwitch())
    expect(baseColour()).toBeEnabled()
    await userEvent.click(saveButton())

    await waitFor(() => expect(put).toHaveBeenCalledTimes(1))
    const [path, init] = put.mock.calls[0]
    expect(path).toBe("/api/v1/Applications/{id}/appearance")
    expect(init.params).toEqual({ path: { id: APP_ID } })
    expect(init.body).toEqual({ enabled: true, theme: toThemeRequest(FOR_AN_APPLICATION), ownChoices: [] })
  })

  it("shows an appearance saved before the list as its own in every choice, and switching it off with nothing edited sends no theme: the saved one stays", async () => {
    renderTab(application({ themeEnabled: true, theme: OWN }))

    expect(theSwitch()).toBeChecked()
    expect(baseColour()).toHaveTextContent("Mauve")
    await userEvent.click(theSwitch())
    await userEvent.click(saveButton())

    await waitFor(() => expect(put).toHaveBeenCalledTimes(1))
    expect(put.mock.calls[0][1].body).toEqual({ enabled: false, theme: null, ownChoices: null })
  })

  it("leaves every choice to the platform on request, and offers it only while one is its own", async () => {
    const client = renderTab(application({ themeEnabled: true, theme: OWN }))
    client.setQueryData(["applications", APP_ID], application({ themeEnabled: true, theme: OWN }))

    await userEvent.click(everyAsThePlatform())
    for (const name of ["Base color", "Theme", "Chart color", "Card color", "Card border color"]) {
      expect(colour(name), name).toHaveTextContent("As the platform")
    }
    for (const name of ["Radius", "Menu accent", "Heights"]) {
      expect(option("As the platform", name), name).toBeChecked()
    }
    expect(everyAsThePlatform()).toBeDisabled()

    expect(await savedBody()).toEqual({ enabled: true, theme: toThemeRequest(FOR_AN_APPLICATION), ownChoices: [] })
    // What the page reads next says so too: an application without the list is the opposite.
    await waitFor(() => expect(client.getQueryData(["applications", APP_ID])).toMatchObject({ themeOwnChoices: [] }))
    expect(saveButton()).toBeDisabled()
  })

  // Each of the eight, made its own by one act of the administrator.
  const ACTS: [string, () => Promise<void>, Partial<ThemeConfig>][] = [
    ["theme", () => choose("Theme", "Violet"), { theme: { preset: "violet" } }],
    ["chart", () => choose("Chart color", "Rose"), { chart: { preset: "rose" } }],
    ["card", () => choose("Card color", "Follows the base color"), { card: null }],
    ["cardBorder", () => choose("Card border color", "Follows the base color"), { cardBorder: null }],
    ["radius", () => userEvent.click(option("Small", "Radius")), { radius: "small" }],
    ["menuAccent", () => userEvent.click(option("Bold", "Menu accent")), { menuAccent: "bold" }],
    // Its own heights are the platform's until one is changed.
    ["heights", () => userEvent.click(option("The application's own", "Heights")), {}],
    ["base", () => choose("Base color", "Mauve"), { base: { preset: "mauve" } }],
  ]
  it.each(ACTS)("makes %s its own, and nothing else, when one is picked for it", async (name, act, values) => {
    renderTab(application({ themeEnabled: true, theme: OWN, themeOwnChoices: [] }))

    await act()

    expect(await savedBody()).toEqual({
      enabled: true,
      theme: toThemeRequest({ ...FOR_AN_APPLICATION, ...values }),
      ownChoices: [name],
    })
  })

  it("starts a colour of its own from the platform's of that moment, in both modes", async () => {
    renderTab(application({ themeEnabled: true, theme: OWN, themeOwnChoices: [] }))

    await choose("Theme", "Custom")

    const now = (mode: "light" | "dark") => currentColorHex(FOR_AN_APPLICATION, "theme", mode)
    expect((await savedBody()).theme.theme).toEqual({ preset: "custom", light: now("light"), dark: now("dark") })
  })

  it("starts it from the platform's custom colour to the letter, which the screen rounds", async () => {
    const theme = { preset: "custom", light: "#b91c1c", dark: "#facc15" }
    platformNow = toThemeConfig({ ...PLATFORM, theme })
    expect(currentColorHex(platformNow, "theme", "dark")).not.toBe(theme.dark)
    renderTab(application({ themeEnabled: true, theme: OWN, themeOwnChoices: [] }))

    await choose("Theme", "Custom")

    expect((await savedBody()).theme.theme).toEqual(theme)
  })

  it("offers 'as the platform' first in every list, with the platform's colour", async () => {
    renderTab(application({ themeEnabled: true, theme: OWN }))

    const hex = (role: "base" | "theme" | "card") => currentColorHex(FOR_AN_APPLICATION, role, "light")
    for (const [name, colourOf] of [["Theme", hex("theme")], ["Card color", hex("card")]] as const) {
      await userEvent.click(colour(name))
      const options = await screen.findAllByRole("option")
      expect(options[0]).toHaveTextContent("As the platform")
      const dot = document.createElement("span")
      dot.style.backgroundColor = colourOf
      expect(options[0].querySelector<HTMLElement>("[style]")!.style.backgroundColor).toBe(dot.style.backgroundColor)
      if (name === "Card color") expect(options[1]).toHaveTextContent("Follows the base color")
      await userEvent.keyboard("{Escape}")
    }
    for (const name of ["Radius", "Menu accent", "Heights"]) {
      expect(within(group(name)).getAllByRole("radio")[0], name).toHaveTextContent("As the platform")
    }
  })

  it("asks for heights only while they are its own, and previews the computer's while they are not", async () => {
    // The platform's phone has that height too: only the computer's own is free of it.
    const controlSizePhone = { preset: "custom", px: 47 }
    platformNow = toThemeConfig({ ...PLATFORM, controlSizePhone })
    renderTab(application({ themeEnabled: true, theme: { ...OWN, controlSizePhone } }))

    await userEvent.click(option("Phone", "Heights for"))
    expect(previewCss()).toContain("--control-height:2.9375rem;")
    await userEvent.click(option("As the platform", "Heights"))

    expect(screen.queryByRole("radiogroup", { name: "Heights for" })).toBeNull()
    expect(screen.queryByRole("radiogroup", { name: "Control height" })).toBeNull()
    expect(previewCss()).not.toContain("--control-height:2.9375rem;")
  })

  it("shows the platform's change while it is open, and takes it for no edit of the administrator's", async () => {
    renderTab(application({ themeEnabled: true, theme: OWN, themeOwnChoices: ["theme"] }))
    expect(previewCss()).toContain("--radius:0.875rem;")

    platformBecomes({ ...PLATFORM, radius: "none" })

    expect(previewCss()).toContain("--radius:0;")
    expect(saveButton()).toBeDisabled()
    // A save that has nothing to do with it does not write it.
    await userEvent.click(theSwitch())
    expect(await savedBody()).toEqual({ enabled: false, theme: null, ownChoices: null })
  })

  it("keeps a theme the platform's when the base becomes its own, and sends values that go together", async () => {
    platformNow = toThemeConfig({ ...PLATFORM, theme: { preset: "stone" }, chart: { preset: "stone" } })
    renderTab(application({ themeEnabled: true, theme: OWN, themeOwnChoices: [] }))

    await choose("Base color", "Mauve")

    expect(colour("Theme")).toHaveTextContent("As the platform")
    expect(colour("Chart color")).toHaveTextContent("As the platform")
    const body = await savedBody()
    expect(body.ownChoices).toEqual(["base"])
    // Stone's gray theme belongs to Stone: the API refuses it on Mauve.
    expect(body.theme).toMatchObject({ base: { preset: "mauve" }, theme: { preset: "mauve" }, chart: { preset: "mauve" } })
  })

  it("names a gray theme of its own after the base the platform has now", async () => {
    const grey = { ...OWN, base: { preset: "stone" }, theme: { preset: "stone" } }
    renderTab(application({ themeEnabled: true, theme: grey, themeOwnChoices: ["theme"] }))
    expect(colour("Theme")).toHaveTextContent("Stone")

    platformBecomes({ ...PLATFORM, base: { preset: "zinc" } })

    expect(colour("Theme")).toHaveTextContent("Zinc")
    expect(saveButton()).toBeDisabled()
    await userEvent.click(option("Small", "Radius"))
    expect((await savedBody()).theme).toMatchObject({ base: { preset: "zinc" }, theme: { preset: "zinc" } })
  })

  it("paints its preview with the draft alone, and never the console", () => {
    const style = document.createElement("style")
    style.id = "platform-theme"
    style.textContent = "html:root{--radius:0.875rem;}"
    document.head.appendChild(style)

    renderTab(application({ themeEnabled: true, theme: OWN }))

    const scoped = document.querySelector('[data-appearance-scope="application-appearance"]')
    expect(scoped?.querySelectorAll('[data-mode="light"], [data-mode="dark"]')).toHaveLength(2)
    const sheets = [...document.head.querySelectorAll("style")].map((element) => element.textContent ?? "")
    const own = sheets.filter((text) => text.includes('[data-appearance-scope="application-appearance"]'))
    expect(own).toHaveLength(1)
    // Small corners: the application's, inside the scope only.
    expect(own[0]).toContain('[data-appearance-scope="application-appearance"] .light{')
    expect(own[0]).toContain("--radius:0.45rem;")
    expect(own[0]).not.toContain("html:root")
    expect(document.getElementById("platform-theme")?.textContent).toBe("html:root{--radius:0.875rem;}")
    expect(setThemePreview).not.toHaveBeenCalled()
  })

  it("is read-only without the right to change the application", () => {
    renderTab(application({ themeEnabled: true, theme: OWN }), false)

    expect(theSwitch()).toBeDisabled()
    expect(baseColour().closest("fieldset")).toBeDisabled()
    expect(screen.queryByRole("button", { name: "Save" })).toBeNull()
  })
})

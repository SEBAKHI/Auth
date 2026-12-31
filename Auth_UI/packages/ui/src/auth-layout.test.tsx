import { act, fireEvent, render, screen, within } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import i18n from "@authsystem/i18n"

const theme = vi.hoisted(() => ({ resolved: "light" as "light" | "dark" }))
const branding = vi.hoisted(() => ({
  loginDesign: undefined as { id: string; contentHash: string; showPlatformLogo: boolean } | null | undefined,
  logoHeightPx: 60,
  loginPanelShown: undefined as boolean | undefined,
  ipDataAttributionShown: false,
}))
const panels = vi.hoisted(() => ({
  rendered: [] as { clientId: string | null; design: { id: string } }[],
  report: null as null | ((state: "pending" | "rendered" | "failed") => void),
}))

vi.mock("@authsystem/ui/theme-provider", () => ({
  useResolvedTheme: () => theme.resolved,
}))
// The platform's logo is real here, named by the platform: the corner's mark is found by
// that name, and its box read off the element the page draws.
vi.mock("@authsystem/ui/branding", () => ({
  useBranding: () => ({
    loginDesign: branding.loginDesign,
    logoUrl: "platform.webp",
    logoHeightPx: branding.logoHeightPx,
    name: "Auth",
    isPending: false,
    loginPanelShown: branding.loginPanelShown,
    ipDataAttributionShown: branding.ipDataAttributionShown,
  }),
}))
// The panel's own chunk: here it records what it was asked to show and hands the test
// the way to say "rendered".
vi.mock("@authsystem/ui/login-design/login-design-panel", () => ({
  default: (props: {
    clientId: string | null
    design: { id: string }
    onStateChange: (state: "pending" | "rendered" | "failed") => void
  }) => {
    panels.rendered.push({ clientId: props.clientId, design: props.design })
    panels.report = props.onStateChange
    return <div data-testid="design-panel" />
  },
}))
vi.mock("@authsystem/ui/common/language-toggle", () => ({
  LanguageToggle: () => null,
}))
vi.mock("@authsystem/ui/common/theme-toggle", () => ({
  ThemeToggle: () => null,
}))

import { AuthLayout, type FlowLoginDesign } from "./auth-layout"
import { PANELLESS_APPLICATIONS_KEY } from "./panelless-applications"

/** A page of SHOP's flow whose answer has come, with the panel shown unless said otherwise. */
const flow = (
  design: FlowLoginDesign["design"],
  answer: Partial<FlowLoginDesign> = {}
): FlowLoginDesign => ({ clientId: "shop", design, panelShown: true, platformLogoShown: true, ...answer })
/** The same page while SHOP's answer is on its way. */
const UNKNOWN = { panelShown: undefined, platformLogoShown: undefined }

beforeEach(() => window.localStorage.clear())

/** The platform's mark in the corner, or null. */
const platformMark = () => within(screen.getByRole("banner")).queryByRole("img", { name: "Auth" })
/** The height a logo's box is drawn at, as its own variable says. */
const boxHeight = (element: HTMLElement) => element.style.getPropertyValue("--logo-h")

function renderLayout(logos: { light?: string | null; dark?: string | null }) {
  return render(
    <AuthLayout
      title="Sign in"
      appName="SHOP"
      appLogoUrl={logos.light}
      appLogoUrlDark={logos.dark}
    >
      <div />
    </AuthLayout>
  )
}

describe("AuthLayout — the application's logo per theme", () => {
  it.each([
    ["light", { light: "light.webp", dark: "dark.webp" }, "light.webp"],
    ["dark", { light: "light.webp", dark: "dark.webp" }, "dark.webp"],
    // One logo serves both modes, whichever slot it was uploaded to.
    ["dark", { light: "light.webp", dark: null }, "light.webp"],
    ["light", { light: null, dark: "dark.webp" }, "dark.webp"],
  ] as const)("in %s mode shows the matching logo", (mode, logos, expected) => {
    theme.resolved = mode
    renderLayout(logos)

    expect(screen.getByRole("img", { name: "SHOP" }).getAttribute("src")).toBe(expected)
  })

  it("keeps only the platform's mark, in the corner, when the application has no logo", () => {
    theme.resolved = "dark"
    renderLayout({ light: null, dark: null })

    expect(screen.queryByRole("img", { name: "SHOP" })).toBeNull()
    expect(platformMark()).toBeInTheDocument()
  })
})

/**
 * Which logo stands where: each logo has one place, beside the words that name it, so the
 * application's and the platform's cannot be taken for each other. The platform's mark is in
 * the corner, the application's logo above the title. A design that hides the platform's mark
 * hides that mark alone and moves nothing (owner, 2026-10-31, reversing the corner rule of
 * 2026-10-28).
 */
describe("AuthLayout — each logo in its one place", () => {
  const banner = () => within(screen.getByRole("banner"))
  const main = () => within(screen.getByRole("main"))

  it("shows the platform's mark in the corner on the platform's own pages, and nothing else", () => {
    theme.resolved = "light"
    render(
      <AuthLayout title="Sign in" subtitle="Access the console." securedBy="Secured by Auth">
        <div />
      </AuthLayout>
    )

    expect(platformMark()).toBeInTheDocument()
    expect(main().queryByRole("img")).toBeNull()
    expect(screen.getByText("Access the console.")).toBeInTheDocument()
    // The trust marker belongs to a page that shows someone else's logo.
    expect(screen.queryByText("Secured by Auth")).toBeNull()
  })

  it("puts the application's logo above the title and names it, with the platform's mark in the corner", () => {
    theme.resolved = "light"
    render(
      <AuthLayout
        title="Sign in"
        appName="SHOP"
        appLogoUrl="shop.webp"
        continueTo="Continue to SHOP."
        securedBy="Secured by Auth"
      >
        <div />
      </AuthLayout>
    )

    expect(platformMark()).toBeInTheDocument()
    expect(banner().queryByRole("img", { name: "SHOP" })).toBeNull()
    expect(main().getByRole("img", { name: "SHOP" })).toHaveAttribute("src", "shop.webp")
    expect(main().getByText("Continue to SHOP.")).toBeInTheDocument()
    expect(main().getByText("Secured by Auth")).toBeInTheDocument()
  })

  it("hides only the platform's mark when its design hides it: the application's logo stays above the title", () => {
    theme.resolved = "light"
    render(
      <AuthLayout
        title="Sign in"
        appName="SHOP"
        appLogoUrl="shop.webp"
        continueTo="Continue to SHOP."
        showPlatformLogo={false}
        securedBy="Secured by Auth"
      >
        <div />
      </AuthLayout>
    )

    expect(platformMark()).toBeNull()
    // Nothing moves into the corner.
    expect(banner().queryByRole("img")).toBeNull()
    const logo = main().getByRole("img", { name: "SHOP" })
    expect(logo).toHaveAttribute("src", "shop.webp")
    // At its own size, the same as with the platform's mark shown.
    expect(boxHeight(logo)).toBe("48px")
    expect(screen.getAllByRole("img", { name: "SHOP" })).toHaveLength(1)
    expect(main().getByText("Continue to SHOP.")).toBeInTheDocument()
    // The platform stays named even with its mark hidden.
    expect(main().getByText("Secured by Auth")).toBeInTheDocument()
  })

  it("names the application above the title when its design hides the platform's mark and it has no logo", () => {
    theme.resolved = "light"
    render(
      <AuthLayout title="Sign in" appName="SHOP" showPlatformLogo={false}>
        <div />
      </AuthLayout>
    )

    expect(platformMark()).toBeNull()
    expect(banner().queryByText("SHOP")).toBeNull()
    expect(main().getByText("SHOP")).toBeInTheDocument()
  })

  it("never hides the platform's mark on the platform's own pages", () => {
    theme.resolved = "light"
    render(
      <AuthLayout title="Sign in" showPlatformLogo={false}>
        <div />
      </AuthLayout>
    )

    expect(platformMark()).toBeInTheDocument()
  })

  it("drops an application logo that fails to load instead of drawing a broken image", () => {
    theme.resolved = "light"
    render(
      <AuthLayout title="Sign in" appName="SHOP" appLogoUrl="gone.webp" continueTo="Continue to SHOP.">
        <div />
      </AuthLayout>
    )

    fireEvent.error(main().getByRole("img", { name: "SHOP" }))

    expect(screen.queryByRole("img", { name: "SHOP" })).toBeNull()
    // The application is still named, by the line under the title.
    expect(main().getByText("Continue to SHOP.")).toBeInTheDocument()
  })

  it("names the application above the title when its logo fails to load and the platform's mark is hidden", () => {
    theme.resolved = "light"
    render(
      <AuthLayout title="Sign in" appName="SHOP" appLogoUrl="gone.webp" showPlatformLogo={false}>
        <div />
      </AuthLayout>
    )

    fireEvent.error(main().getByRole("img", { name: "SHOP" }))

    expect(screen.queryByRole("img", { name: "SHOP" })).toBeNull()
    expect(banner().queryByText("SHOP")).toBeNull()
    expect(main().getByText("SHOP")).toBeInTheDocument()
  })

  it("keeps the panel out of the accessibility tree while it is a plain surface", () => {
    const { container } = render(
      <AuthLayout title="Sign in">
        <div />
      </AuthLayout>
    )

    const panel = container.querySelector('[data-slot="auth-panel"]')
    expect(panel).not.toBeNull()
    expect(panel).toHaveAttribute("aria-hidden", "true")
  })
})

/**
 * The panel half: a sign-in page design when one is named (phase 6), loaded only where
 * the panel shows. Deliberate breaks: render the panel whatever the width; take the
 * platform's design on a page of an application's flow; drop `design.showPlatformLogo`.
 */
describe("AuthLayout — the panel's design", () => {
  const PLATFORM = { id: "p1", contentHash: "h1", showPlatformLogo: true }
  const OWN = { id: "a1", contentHash: "h2", showPlatformLogo: false }

  function wide(matches: boolean) {
    vi.spyOn(window, "matchMedia").mockImplementation(
      (query: string) =>
        ({
          media: query,
          matches: query === "(min-width: 1024px)" ? matches : false,
          addEventListener: () => {},
          removeEventListener: () => {},
        }) as unknown as MediaQueryList
    )
  }

  const panel = (container: HTMLElement) => container.querySelector('[data-slot="auth-panel"]')!

  it("shows the platform's design on the platform's own pages, and fetches nothing under lg", async () => {
    branding.loginDesign = PLATFORM
    panels.rendered = []
    wide(false)
    const narrow = render(<AuthLayout title="Sign in"><div /></AuthLayout>)
    // No design is asked for at all under lg (the marker is set with the request).
    expect(panel(narrow.container)).not.toHaveAttribute("data-design-state")
    await act(async () => {
      await new Promise((resolve) => setTimeout(resolve, 20))
    })
    expect(narrow.queryByTestId("design-panel")).toBeNull()
    expect(panels.rendered).toEqual([])
    narrow.unmount()

    wide(true)
    const { container, findByTestId } = render(<AuthLayout title="Sign in"><div /></AuthLayout>)
    await findByTestId("design-panel")
    expect(panels.rendered.at(-1)).toEqual({ clientId: null, design: PLATFORM })
    expect(panel(container)).toHaveAttribute("aria-hidden", "true")
    expect(panel(container)).toHaveAttribute("data-design-state", "pending")
  })

  it("counts for assistive technology only once the design has rendered", async () => {
    branding.loginDesign = PLATFORM
    wide(true)
    const { container, findByTestId } = render(<AuthLayout title="Sign in"><div /></AuthLayout>)
    await findByTestId("design-panel")

    await act(async () => panels.report?.("rendered"))

    expect(panel(container)).not.toHaveAttribute("aria-hidden")
    expect(panel(container)).toHaveAttribute("data-design-state", "rendered")
  })

  it("on a page of an application's flow shows the design its branding named, never the platform's", async () => {
    branding.loginDesign = PLATFORM
    panels.rendered = []
    wide(true)
    const { findByTestId } = render(
      <AuthLayout title="Sign in" appName="SHOP" loginDesign={flow(OWN)}>
        <div />
      </AuthLayout>
    )
    await findByTestId("design-panel")
    expect(panels.rendered.at(-1)).toEqual({ clientId: "shop", design: OWN })
  })

  it("shows nothing while the application's design is not known yet, and nothing for none", () => {
    branding.loginDesign = PLATFORM
    wide(true)
    for (const loginDesign of [flow(undefined, UNKNOWN), flow(null)]) {
      const { queryByTestId, unmount } = render(
        <AuthLayout title="Sign in" appName="SHOP" loginDesign={loginDesign}>
          <div />
        </AuthLayout>
      )
      expect(queryByTestId("design-panel")).toBeNull()
      unmount()
    }
  })

  it("hides only the platform's mark when the application's design hides it", () => {
    branding.loginDesign = PLATFORM
    wide(false)
    theme.resolved = "light"
    render(
      <AuthLayout title="Sign in" appName="SHOP" appLogoUrl="shop.webp" loginDesign={flow(OWN)}>
        <div />
      </AuthLayout>
    )

    expect(platformMark()).toBeNull()
    expect(within(screen.getByRole("banner")).queryByRole("img")).toBeNull()
    expect(within(screen.getByRole("main")).getByRole("img", { name: "SHOP" })).toBeInTheDocument()
  })
})

/**
 * The panel hidden by the administrator: the form takes the whole page, on the platform's
 * pages and on an application's without a design of its own; an application's own design
 * keeps its panel, and nothing is removed on a guess. Breaks: ignore `loginPanelShown`; hide
 * the panel while the answer is unknown; hide it over an application's own design.
 */
describe("AuthLayout — the panel hidden", () => {
  const OWN = { id: "a1", contentHash: "h2", showPlatformLogo: true }
  const panel = (container: HTMLElement) => container.querySelector('[data-slot="auth-panel"]')
  const grid = (container: HTMLElement) => container.firstElementChild!

  it.each([
    ["the platform's own pages", undefined],
    ["an application's page without a design of its own", flow(null)],
  ] as const)("leaves no panel and no second column on %s", (_, loginDesign) => {
    branding.loginDesign = null
    branding.loginPanelShown = false
    const { container } = render(
      <AuthLayout title="Sign in" loginDesign={loginDesign}>
        <div />
      </AuthLayout>
    )

    expect(panel(container)).toBeNull()
    expect(grid(container)).not.toHaveClass("lg:grid-cols-2")
    branding.loginPanelShown = undefined
  })

  it.each([
    ["shown", true, null, undefined],
    ["unknown yet", undefined, null, undefined],
    ["hidden, but the application has its own design", false, null, flow(OWN)],
    ["hidden, while the application's design is not known yet", false, null, flow(undefined, UNKNOWN)],
  ] as const)("keeps the panel when %s", (_, shown, platformDesign, loginDesign) => {
    branding.loginDesign = platformDesign
    branding.loginPanelShown = shown
    const { container } = render(
      <AuthLayout title="Sign in" loginDesign={loginDesign}>
        <div />
      </AuthLayout>
    )

    expect(panel(container)).not.toBeNull()
    expect(grid(container)).toHaveClass("lg:grid-cols-2")
    branding.loginPanelShown = undefined
  })
})

/**
 * OI-348 (A): an application may hide the panel on its own pages, and its design with it, and
 * then says itself whether the platform's logo stands in the corner. A browser that saw it so
 * draws the next visit's first frame that way, while the answer is on its way and no longer.
 * Breaks: look at the design before the application's switch; take the mark from the design's
 * rule there; use what was seen after the answer came; read it on the platform's own page, or
 * for another application; keep it only for the application's own switch; take the application's
 * answer for the whole one while the platform's is still on its way.
 */
describe("AuthLayout — an application without the panel", () => {
  const PLATFORM = { id: "p1", contentHash: "h1", showPlatformLogo: true }
  const OWN = { id: "a1", contentHash: "h2", showPlatformLogo: true }
  const HIDDEN = { panelShown: false }
  const HIDDEN_WITHOUT_LOGO = { panelShown: false, platformLogoShown: false }
  const banner = () => within(screen.getByRole("banner"))
  const main = () => within(screen.getByRole("main"))
  const stored = () => window.localStorage.getItem(PANELLESS_APPLICATIONS_KEY)

  /** SHOP's page as its answer leaves it: named once the answer is in, nameless before. */
  function page(loginDesign: FlowLoginDesign | undefined, answered = loginDesign?.panelShown !== undefined) {
    return (
      <AuthLayout
        title="Sign in"
        appName={answered ? "SHOP" : null}
        appLogoUrl={answered ? "shop.webp" : null}
        securedBy="Secured by Auth"
        loginDesign={loginDesign}
      >
        <div />
      </AuthLayout>
    )
  }

  const columns = (container: HTMLElement) => {
    const panel = container.querySelector('[data-slot="auth-panel"]')
    const two = container.firstElementChild!.classList.contains("lg:grid-cols-2")
    expect(two).toBe(panel !== null)
    return two ? 2 : 1
  }

  /** One visit that ended with this answer. */
  function visit(loginDesign: FlowLoginDesign) {
    render(page(loginDesign)).unmount()
  }

  beforeEach(() => {
    theme.resolved = "light"
    branding.loginDesign = PLATFORM
    branding.loginPanelShown = true
    panels.rendered = []
    vi.spyOn(window, "matchMedia").mockImplementation(
      (query: string) =>
        ({
          media: query,
          matches: query === "(min-width: 1024px)",
          addEventListener: () => {},
          removeEventListener: () => {},
        }) as unknown as MediaQueryList
    )
  })
  afterEach(() => {
    branding.loginDesign = null
    branding.loginPanelShown = undefined
    vi.restoreAllMocks()
  })

  it.each([
    ["no design", null, true],
    ["a design of its own", OWN, true],
    ["a design of its own, and the platform's panel hidden too", OWN, false],
    ["no design, and the platform's panel not known yet", null, undefined],
  ] as const)("draws one column and asks for no design with %s", (_, design, platformShows) => {
    branding.loginPanelShown = platformShows
    const { container } = render(page(flow(design, HIDDEN)))

    expect(columns(container)).toBe(1)
    expect(screen.queryByTestId("design-panel")).toBeNull()
    expect(panels.rendered).toEqual([])
  })

  it.each([
    [true, null],
    [false, null],
    // A design has no say where no design is shown, whichever way it would choose.
    [true, { ...OWN, showPlatformLogo: false }],
    [false, OWN],
  ] as const)("without a panel, the application's choice %s decides the platform's logo alone", (shown, design) => {
    render(page(flow(design, { panelShown: false, platformLogoShown: shown })))

    expect(platformMark() !== null).toBe(shown)
    // Nothing takes the corner, and what names the application and the platform stays.
    expect(banner().queryByRole("img", { name: "SHOP" })).toBeNull()
    expect(main().getByRole("img", { name: "SHOP" })).toBeInTheDocument()
    expect(main().getByText("Secured by Auth")).toBeInTheDocument()
  })

  it.each([
    ["no design", null],
    ["a design that shows it", OWN],
  ] as const)("with a panel and %s, a stored choice to hide the platform's logo means nothing", (_, design) => {
    render(page(flow(design, { platformLogoShown: false })))
    expect(platformMark()).not.toBeNull()
  })

  it.each([
    ["the logo shown", HIDDEN, true],
    ["the logo hidden", HIDDEN_WITHOUT_LOGO, false],
  ] as const)("a return visit with %s starts as the last one ended, before any answer", (_, answer, logo) => {
    visit(flow(null, answer))

    const { container } = render(page(flow(undefined, UNKNOWN)))
    expect(columns(container)).toBe(1)
    expect(platformMark() !== null).toBe(logo)
  })

  it("keeps no more than the client id and the logo's choice, never anything of a design", () => {
    visit(flow(OWN, HIDDEN_WITHOUT_LOGO))
    expect(JSON.parse(stored()!)).toEqual([{ clientId: "shop", platformLogoShown: false }])
  })

  it("a return visit also starts in one column where the platform's switch hid the panel", () => {
    branding.loginPanelShown = false
    visit(flow(null))

    const { container } = render(page(flow(undefined, UNKNOWN)))
    expect(columns(container)).toBe(1)
  })

  it("the answer rules once it comes: the panel is back, with its logo, and nothing is kept", () => {
    visit(flow(null, HIDDEN_WITHOUT_LOGO))
    const { container, rerender } = render(page(flow(undefined, UNKNOWN)))
    expect(columns(container)).toBe(1)

    rerender(page(flow(OWN)))

    expect(columns(container)).toBe(2)
    expect(platformMark()).not.toBeNull()
    expect(stored()).toBeNull()
  })

  it.each([
    ["shown", true, 2],
    ["hidden", false, 1],
  ] as const)("without a design waits for the platform's answer too, then follows it: %s", (_, platformShows, after) => {
    visit(flow(null, HIDDEN))
    const kept = stored()
    branding.loginPanelShown = undefined

    const { container, rerender } = render(page(flow(null)))
    expect(columns(container)).toBe(1)
    expect(stored()).toBe(kept)

    branding.loginPanelShown = platformShows
    rerender(page(flow(null)))
    expect(columns(container)).toBe(after)
    expect(stored() !== null).toBe(after === 1)
  })

  it("keeps two columns for an application this browser has not seen, whatever another one showed", () => {
    visit(flow(null, HIDDEN_WITHOUT_LOGO))

    const { container } = render(page(flow(undefined, { ...UNKNOWN, clientId: "books" })))
    expect(columns(container)).toBe(2)
    expect(platformMark()).not.toBeNull()
  })

  it("never reaches the platform's own page", () => {
    visit(flow(null, HIDDEN_WITHOUT_LOGO))

    const { container } = render(page(undefined, false))
    expect(columns(container)).toBe(2)
    expect(platformMark()).not.toBeNull()
  })

  it("after a request that failed keeps the one column, and shows the platform's logo: nothing else is named", () => {
    visit(flow(null, HIDDEN_WITHOUT_LOGO))

    const { container } = render(page(flow(null, UNKNOWN)))
    expect(columns(container)).toBe(1)
    expect(platformMark()).not.toBeNull()
    // A failure says nothing of the application: what was seen stays for the next visit.
    expect(JSON.parse(stored()!)).toHaveLength(1)
  })

  it("draws the page in a browser that refuses its storage", () => {
    vi.spyOn(window, "localStorage", "get").mockImplementation(() => {
      throw new DOMException("denied", "SecurityError")
    })

    const { container, rerender } = render(page(flow(undefined, UNKNOWN)))
    expect(columns(container)).toBe(2)
    rerender(page(flow(null, HIDDEN)))
    expect(columns(container)).toBe(1)
    rerender(page(flow(OWN)))
    expect(columns(container)).toBe(2)
  })
})

/**
 * Carried from the phase 1 review: on logout and signed-out the application is named by
 * its logo alone (no "Continue to" line). Without a usable logo its name is written where
 * the logo would be. Break: drop `appNamedAsText`.
 */
describe("AuthLayout — an application named without its logo", () => {
  it("writes the name when the logo fails to load and nothing else names the application", () => {
    branding.loginDesign = null
    render(
      <AuthLayout title="You are signed out" appName="Shop Everywhere" appLogoUrl="gone.webp">
        <div />
      </AuthLayout>
    )
    expect(screen.queryByText("Shop Everywhere")).toBeNull()

    fireEvent.error(within(screen.getByRole("main")).getByRole("img", { name: "Shop Everywhere" }))

    expect(within(screen.getByRole("main")).getByText("Shop Everywhere")).toBeInTheDocument()
  })

  it("writes the name when there is no logo at all, and not when the continue line names it", () => {
    branding.loginDesign = null
    const { unmount } = render(
      <AuthLayout title="Signed out" appName="Shop Everywhere">
        <div />
      </AuthLayout>
    )
    expect(within(screen.getByRole("main")).getByText("Shop Everywhere")).toBeInTheDocument()
    unmount()

    render(
      <AuthLayout title="Sign in" appName="Shop Everywhere" continueTo="Continue to Shop Everywhere.">
        <div />
      </AuthLayout>
    )
    expect(within(screen.getByRole("main")).queryByText("Shop Everywhere")).toBeNull()
  })
})

/**
 * The sizes (owner, 2026-10-31): the platform's mark defaults to 60px (1.5 × the former 40px),
 * its width cap grows with it, and it no longer shrinks when an application is named; each logo
 * takes the height its owner chose (D5), the application's defaulting to its 48px. Breaks: bring
 * back the `compact` 28px mark; draw the application's logo at a fixed height; size the width cap
 * apart from the height.
 */
describe("AuthLayout — the logos' heights", () => {
  it("draws the platform's mark at 60px with a 240px width cap by default", () => {
    branding.loginDesign = null
    branding.logoHeightPx = 60
    render(
      <AuthLayout title="Sign in">
        <div />
      </AuthLayout>
    )

    const mark = platformMark()!
    expect(boxHeight(mark)).toBe("60px")
    expect(mark.style.getPropertyValue("--logo-w-max")).toBe("240px")
    expect(mark).toHaveClass("object-contain", "w-auto")
  })

  it("keeps the platform's mark at its size when an application is named", () => {
    branding.loginDesign = null
    branding.logoHeightPx = 60
    render(
      <AuthLayout title="Sign in" appName="SHOP" appLogoUrl="shop.webp" continueTo="Continue to SHOP.">
        <div />
      </AuthLayout>
    )

    expect(boxHeight(platformMark()!)).toBe("60px")
  })

  it("draws each logo at the height its owner chose, and the width cap follows", () => {
    branding.loginDesign = null
    branding.logoHeightPx = 110
    render(
      <AuthLayout title="Sign in" appName="SHOP" appLogoUrl="shop.webp" appLogoHeightPx={96}>
        <div />
      </AuthLayout>
    )

    expect(boxHeight(platformMark()!)).toBe("110px")
    expect(platformMark()!.style.getPropertyValue("--logo-w-max")).toBe("440px")
    const logo = within(screen.getByRole("main")).getByRole("img", { name: "SHOP" })
    expect(boxHeight(logo)).toBe("96px")
    // An application's cap is 5 × its height, the 240×48 it always had.
    expect(logo.style.getPropertyValue("--logo-w-max")).toBe("480px")
  })

  it.each([
    [null, "48px"],
    [undefined, "48px"],
    [200, "48px"],
    [23, "48px"],
    [24, "24px"],
    [120, "120px"],
  ])("draws the application's logo at %s → %s", (stored, expected) => {
    branding.loginDesign = null
    branding.logoHeightPx = 60
    render(
      <AuthLayout title="Sign in" appName="SHOP" appLogoUrl="shop.webp" appLogoHeightPx={stored}>
        <div />
      </AuthLayout>
    )

    expect(boxHeight(within(screen.getByRole("main")).getByRole("img", { name: "SHOP" }))).toBe(expected)
  })
})

/**
 * S25 PR B (AD11, B14): the pages of the sign-in flow use DB-IP's data (the sign-in's country
 * and network are compared) while the server has a folder for it, and then carry the
 * attribution its licence (CC BY 4.0) asks for: two links, the names as published in every
 * language, and no `dir` forced on them. In the page's footer under the privacy link, at that
 * link's size, never under the form (owner, 2026-12-19); and only while the public branding
 * says the data is in use. Deliberate breaks: show the line whatever the branding says, or put
 * it back under the card; red.
 */
describe("AuthLayout — the IP data attribution", () => {
  const privacy = <a href="/privacy">Privacy policy</a>

  it.each(["en", "ar", "zh"] as const)("in %s names DB-IP and the licence, each linked, in the footer under the privacy link", async (language) => {
    branding.ipDataAttributionShown = true
    await i18n.changeLanguage(language)
    try {
      render(
        <AuthLayout title="Sign in" footer={<a href="/register">Create an account</a>} pageFooter={privacy}>
          <div />
        </AuthLayout>
      )

      const footer = screen.getByRole("contentinfo")
      const provider = within(footer).getByRole("link", { name: "IP Geolocation by DB-IP" })
      const license = within(footer).getByRole("link", { name: "CC BY 4.0" })
      expect(provider.getAttribute("href")).toBe("https://db-ip.com")
      expect(license.getAttribute("href")).toBe("https://creativecommons.org/licenses/by/4.0/")
      for (const link of [provider, license]) {
        expect(link.getAttribute("rel")).toBe("noopener noreferrer")
        // A narrow screen must not split a name across two lines (seen at 375px in Arabic).
        expect(link.className).toContain("whitespace-nowrap")
        expect(link.closest("[dir]")).toBeNull()
      }
      expect(within(screen.getByRole("main")).queryByRole("link", { name: "IP Geolocation by DB-IP" })).toBeNull()

      const line = provider.closest("[data-slot='ip-data-attribution']")!
      expect(line).not.toBeNull()
      expect(line.textContent).not.toMatch(/<\/?(provider|license)>/)
      // Under the privacy link, and no larger: the line sets no size of its own, the footer's
      // small print sets both.
      const privacyLink = within(footer).getByRole("link", { name: "Privacy policy" })
      expect(privacyLink.compareDocumentPosition(line) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy()
      expect(line.className).not.toMatch(/\btext-(xs|sm|base|lg|xl)\b/)
      expect(footer.className).toContain("text-xs")
    } finally {
      branding.ipDataAttributionShown = false
      await i18n.changeLanguage("en")
    }
  })

  it("shows no line while the server does not use the data, and keeps the privacy link", () => {
    render(
      <AuthLayout title="Sign in" pageFooter={privacy}>
        <div />
      </AuthLayout>
    )

    expect(screen.queryByRole("link", { name: "IP Geolocation by DB-IP" })).toBeNull()
    expect(document.querySelector("[data-slot='ip-data-attribution']")).toBeNull()
    expect(within(screen.getByRole("contentinfo")).getByRole("link", { name: "Privacy policy" })).toBeTruthy()
  })

  it("on a page with no privacy link, the footer holds the line alone while the data is used, and is absent otherwise", () => {
    branding.ipDataAttributionShown = true
    try {
      const { unmount } = render(
        <AuthLayout title="Two-step verification">
          <div />
        </AuthLayout>
      )
      expect(within(screen.getByRole("contentinfo")).getByRole("link", { name: "IP Geolocation by DB-IP" })).toBeTruthy()
      unmount()
    } finally {
      branding.ipDataAttributionShown = false
    }

    render(
      <AuthLayout title="Two-step verification">
        <div />
      </AuthLayout>
    )
    expect(screen.queryByRole("contentinfo")).toBeNull()
  })
})

import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { act, render } from "@testing-library/react"
import type * as React from "react"
import { beforeEach, describe, expect, it, vi } from "vitest"

import { BrandingProvider, useApplicationTheme, type ApplicationTab } from "./branding"

/**
 * OI-353 part B: whose name and icon stand on the browser tab. G9: the application's on a page
 * that names one, the platform's on every other, in both directions. G10: its icon, else its
 * logo of the current mode, else the platform's icon. G11: nothing is written while it is not
 * known whose page this is.
 */

const mode = vi.hoisted(() => ({ resolvedTheme: "light" as "light" | "dark" }))
const get = vi.hoisted(() => vi.fn())

vi.mock("react-i18next", () => ({ useTranslation: () => ({ t: (key: string) => key }) }))
vi.mock("@authsystem/ui/theme-provider", () => ({ useTheme: () => mode }))
vi.mock("@authsystem/api/client", () => ({ api: { GET: get } }))
vi.mock("@authsystem/api/helpers", () => ({
  unwrap: (promise: Promise<{ data: unknown }>) => promise.then((r) => r.data),
}))
vi.mock("@authsystem/api/env", () => ({ API_BASE_URL: "https://api.test" }))

const STABLE_ICON = "https://api.test/uploads/images/platform-favicon.png"
const PLATFORM = { platformName: "Acme", faviconUrl: "https://cdn.test/acme.webp" }

const crm: ApplicationTab = {
  name: "CRM",
  faviconUrl: "https://cdn.test/crm-tab.webp",
  logoUrl: "https://cdn.test/crm-light.webp",
  logoUrlDark: "https://cdn.test/crm-dark.webp",
}
const shop: ApplicationTab = { name: "Shop", faviconUrl: "/uploads/images/shop.webp", logoUrl: null, logoUrlDark: null }

const title = () => document.title
const link = () => document.querySelector<HTMLLinkElement>('link[rel="icon"]')!
const settled = () => act(() => new Promise<void>((resolve) => setTimeout(resolve, 30)))

/** A page of an application, as `useFlowBranding` registers it; its appearance is switched off. */
function Page({ client, tab }: { client: string | null; tab: ApplicationTab | null | undefined }) {
  useApplicationTheme(client, null, tab)
  return null
}

type Boot = { applicationScope?: string | null; requestInHistory?: boolean }

function open(page: React.ReactNode, boot: Boot = { applicationScope: null }) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  const tree = (content: React.ReactNode) => (
    <QueryClientProvider client={client}>
      <BrandingProvider {...boot}>{content}</BrandingProvider>
    </QueryClientProvider>
  )
  const view = render(tree(page))
  return async (next: React.ReactNode) => {
    view.rerender(tree(next))
    await settled()
  }
}

/** Every title and icon the document has been given since. */
function record() {
  const written: string[] = []
  const observer = new MutationObserver(() => written.push(title(), link().href))
  observer.observe(document.head, { childList: true, subtree: true, characterData: true, attributes: true })
  return written
}

beforeEach(() => {
  document.head.innerHTML = `<title>Accounts</title><link rel="icon" type="image/png" href="${STABLE_ICON}" />`
  const entries = new Map<string, string>()
  Object.defineProperty(window, "localStorage", {
    configurable: true,
    value: {
      getItem: (key: string) => entries.get(key) ?? null,
      setItem: (key: string, value: string) => void entries.set(key, value),
      removeItem: (key: string) => void entries.delete(key),
    },
  })
  mode.resolvedTheme = "light"
  get.mockReset()
  get.mockResolvedValue({ data: PLATFORM })
})

describe("the browser tab", () => {
  it("is the application's on its pages and the platform's on every other, in both directions", async () => {
    const go = open(<Page client="crm" tab={crm} />)
    await settled()
    expect([title(), link().href]).toEqual(["CRM", crm.faviconUrl])

    await go(null)
    expect([title(), link().href]).toEqual(["Acme", PLATFORM.faviconUrl])

    await go(<Page client="crm" tab={crm} />)
    expect([title(), link().href]).toEqual(["CRM", crm.faviconUrl])
  })

  it("shows each application's own in turn, and never the last one's while the next is late", async () => {
    const go = open(<Page client="crm" tab={crm} />)
    await settled()
    const written = record()

    await go(<Page client="shop" tab={undefined} />)
    expect([title(), link().href]).toEqual(["Accounts", STABLE_ICON])

    await go(<Page client="shop" tab={shop} />)
    expect([title(), link().href]).toEqual(["Shop", "https://api.test/uploads/images/shop.webp"])
    expect(written).not.toContain("CRM")
    expect(written).not.toContain("Acme")

    await go(null)
    expect([title(), link().href]).toEqual(["Acme", PLATFORM.faviconUrl])
  })

  it("gives the platform's place back where the two carry one name", async () => {
    const go = open(<Page client="crm" tab={{ ...crm, name: "Acme", faviconUrl: PLATFORM.faviconUrl }} />)
    await settled()

    await go(null)
    expect([title(), link().href]).toEqual(["Acme", PLATFORM.faviconUrl])
  })

  it.each<[string, Partial<ApplicationTab>, "light" | "dark", string]>([
    ["its own icon", {}, "dark", crm.faviconUrl!],
    ["without one, its light logo", { faviconUrl: null }, "light", crm.logoUrl!],
    ["without one, its dark logo in the dark", { faviconUrl: null }, "dark", crm.logoUrlDark!],
    ["the one logo it has, in either mode", { faviconUrl: null, logoUrlDark: null }, "dark", crm.logoUrl!],
    ["the platform's icon when it has no image", { faviconUrl: null, logoUrl: null, logoUrlDark: null }, "light", PLATFORM.faviconUrl],
  ])("takes %s", async (_case, images, resolvedTheme, expected) => {
    mode.resolvedTheme = resolvedTheme
    open(<Page client="crm" tab={{ ...crm, ...images }} />)
    await settled()

    expect(link().href).toBe(expected)
    expect(title()).toBe("CRM")
    // Uploads are WebP; the HTML's link says PNG, for the platform's stable copy.
    expect(link()).not.toHaveAttribute("type")
  })

  it("follows a change of mode while the logo stands in", async () => {
    const page = <Page client="crm" tab={{ ...crm, faviconUrl: null }} />
    const go = open(page)
    await settled()
    expect(link().href).toBe(crm.logoUrl)

    mode.resolvedTheme = "dark"
    await go(page)
    expect(link().href).toBe(crm.logoUrlDark)
  })

  it("writes nothing while the page's application is not known, though the platform's answer is there", async () => {
    const written = record()
    const go = open(<Page client="crm" tab={undefined} />, { applicationScope: "crm" })
    await settled()
    expect(get).toHaveBeenCalled()
    expect(written).toEqual([])

    await go(<Page client="crm" tab={crm} />)
    expect(title()).toBe("CRM")
    expect(written).not.toContain("Acme")
  })

  it.each<[string, Boot]>([
    ["its address names an application", { applicationScope: "crm" }],
    ["its history entry holds a request", { applicationScope: null, requestInHistory: true }],
  ])("writes nothing before the first page stands, when %s", async (_case, boot) => {
    const go = open(null, boot)
    await settled()
    expect([title(), link().href]).toEqual(["Accounts", STABLE_ICON])

    await go(<Page client="crm" tab={crm} />)
    expect(title()).toBe("CRM")
    await go(null)
    expect(title()).toBe("Acme")
  })

  it("is the platform's as soon as the first page says it names no application", async () => {
    open(<Page client={null} tab={null} />, { applicationScope: null, requestInHistory: true })
    await settled()

    expect([title(), link().href]).toEqual(["Acme", PLATFORM.faviconUrl])
  })

  it("leaves the platform's as it is while an application's page waits for its answer", async () => {
    const go = open(null)
    await settled()

    await go(<Page client="crm" tab={undefined} />)
    expect([title(), link().href]).toEqual(["Acme", PLATFORM.faviconUrl])
    await go(<Page client="crm" tab={crm} />)
    expect([title(), link().href]).toEqual(["CRM", crm.faviconUrl])
  })

  it("is the platform's for an application that is unknown, switched off or could not be read", async () => {
    open(<Page client="gone" tab={null} />, { applicationScope: "gone" })
    await settled()

    expect([title(), link().href]).toEqual(["Acme", PLATFORM.faviconUrl])
  })

  it("does not wait for the platform, whose late answer writes nothing over the application's", async () => {
    let answer!: (value: { data: unknown }) => void
    get.mockReturnValue(new Promise((resolve) => (answer = resolve)))
    open(<Page client="crm" tab={crm} />, { applicationScope: "crm" })
    await settled()
    expect([title(), link().href]).toEqual(["CRM", crm.faviconUrl])

    const written = record()
    await act(async () => answer({ data: PLATFORM }))
    await settled()
    expect(written).toEqual([])
  })

  it("takes no application's name in the console, which has no application's pages", async () => {
    open(<Page client="crm" tab={crm} />, {})
    await settled()

    expect([title(), link().href]).toEqual(["Acme", PLATFORM.faviconUrl])
  })
})

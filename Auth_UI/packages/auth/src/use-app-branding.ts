import { useQuery } from "@tanstack/react-query"

import { API_BASE_URL } from "@authsystem/api/env"
import type { ApplicationTab, LoginDesignRef } from "@authsystem/ui/branding"
import { toApplicationAppearance, type ApplicationAppearance } from "@authsystem/ui/theme/theme-config"

export interface AppBranding {
  name: string
  logoUrl: string | null
  /** The dark-mode logo; null when the application has one logo for both modes. */
  logoUrlDark: string | null
  /** The icon of the browser tab; null when it has none, and its logo stands in. */
  faviconUrl: string | null
  /** The height its logo is drawn at, in pixels; null while none is chosen (the default). */
  logoHeightPx: number | null
  /**
   * Where the application is hosted, for a way back when nothing else leads
   * there (OI-145); null unless it is safe to render as a link.
   */
  homeUrl: string | null
  /**
   * The application's own appearance, in place of the platform's on the pages of its flow
   * except for the choices it leaves to it; null while it shows the platform's (switched
   * off, or none).
   */
  appearance: ApplicationAppearance | null
  /**
   * The design its sign-in pages show in their panel: its own active design, else the
   * platform's, as the server decided; null for the plain panel, and for no panel.
   */
  loginDesign: LoginDesignRef | null
  /** False when its sign-in pages go without the panel. An answer without the field shows it. */
  loginPanelShown: boolean
  /**
   * Whether the platform's logo stands on its pages without a panel; with a panel, the
   * design's own choice decides. An answer without the field shows it.
   */
  loginPlatformLogoShown: boolean
}

/**
 * The application's home address when it is safe to render as a link: an
 * absolute `https:` URL, or `http:` on the loopback host of local development.
 * The server already withholds anything else; the page does not rely on that.
 */
export function safeHomeUrl(raw: string | null | undefined): string | null {
  if (!raw) return null
  try {
    const url = new URL(raw)
    if (url.protocol === "https:") return url.toString()
    const loopback = ["localhost", "127.0.0.1", "[::1]"].includes(url.hostname)
    return url.protocol === "http:" && loopback ? url.toString() : null
  } catch {
    return null
  }
}

async function fetchAppBranding(
  clientId: string,
  signal: AbortSignal
): Promise<AppBranding | null> {
  const res = await fetch(
    `${API_BASE_URL}/api/v1/applications/${encodeURIComponent(clientId)}/public-branding`,
    { signal }
  )
  // An application the server does not know, or has switched off, is an
  // answer, kept like any other: its pages are the platform's own.
  if (res.status === 404) return null
  // Thrown, not answered with null: a failure is not an answer worth keeping
  // for five minutes, and an errored entry is fetched again by the next screen.
  if (!res.ok) throw new Error(`public-branding ${res.status}`)
  const data = (await res.json()) as {
    name?: string
    logoUrl?: string | null
    logoUrlDark?: string | null
    faviconUrl?: string | null
    logoHeightPx?: number | string | null
    homeUrl?: string | null
    theme?: Parameters<typeof toApplicationAppearance>[0]
    themeOwnChoices?: string[] | null
    loginDesign?: LoginDesignRef | null
    loginPanelShown?: boolean
    loginPlatformLogoShown?: boolean
  }
  return data?.name
    ? {
        name: data.name,
        logoUrl: data.logoUrl ?? null,
        logoUrlDark: data.logoUrlDark ?? null,
        faviconUrl: data.faviconUrl ?? null,
        logoHeightPx: data.logoHeightPx == null ? null : Number(data.logoHeightPx),
        homeUrl: safeHomeUrl(data.homeUrl),
        // The server sends it only while it is switched on, with the names of its own
        // choices; the provider puts the platform's in place of the others.
        appearance: toApplicationAppearance(data.theme, data.themeOwnChoices),
        loginDesign: data.loginDesign ?? null,
        loginPanelShown: data.loginPanelShown !== false,
        loginPlatformLogoShown: data.loginPlatformLogoShown !== false,
      }
    : null
}

/**
 * Fetches the public branding (name + logos) of the application a page names.
 * Anonymous endpoint; an unknown or inactive client and any failure resolve to
 * null, so the page falls back to platform branding.
 *
 * Held in the shared query client, keyed by client, so the screens of one flow
 * share one answer: without it each step refetched, and the platform mark
 * flashed in the header at every step before the application's came back.
 *
 * Pages take it from `useFlowBranding`, never from here (a test holds them to it).
 */
export function useAppBranding(clientId: string | null): AppBranding | null {
  const query = useAppBrandingQuery(clientId)

  // A response belongs only to the client that requested it: the key carries
  // the client and no placeholder is kept, so the previous application's
  // name/logo never flashes into the next authorization prompt.
  return clientId ? (query.data ?? null) : null
}

function useAppBrandingQuery(clientId: string | null) {
  return useQuery({
    queryKey: ["public-branding", clientId],
    queryFn: ({ signal }) => fetchAppBranding(clientId!, signal),
    enabled: Boolean(clientId),
    staleTime: 5 * 60 * 1000,
    retry: false,
  })
}

/**
 * Whether the client id names an application the server serves sign-in pages
 * for, from the same answer as `useAppBranding`: true once it answered, false
 * for an unknown or inactive one and without a client, undefined while it is
 * asked and after a failure, which says neither.
 */
export function useAppKnown(clientId: string | null): boolean | undefined {
  const query = useAppBrandingQuery(clientId)
  if (!clientId) return false
  if (query.data === undefined) return undefined
  return query.data !== null
}

/**
 * The application's own appearance, from the same answer as `useAppBranding`:
 * null when the platform's shows (switched off, or none saved, or an unknown or
 * inactive application), undefined while it is not known. A failed request
 * leaves it unknown: the page keeps what it shows, and the application's cached
 * copy is not forgotten for a failure, which says nothing about its appearance.
 */
export function useAppTheme(clientId: string | null): ApplicationAppearance | null | undefined {
  const query = useAppBrandingQuery(clientId)
  if (!clientId) return null
  if (query.data === undefined) return undefined
  return query.data?.appearance ?? null
}

/**
 * What the application puts on the browser tab, from the same answer as `useAppBranding`:
 * undefined while it is asked; null for an unknown or inactive application, and after a
 * failed request, when the page's header is the platform's and so is its tab.
 */
export function useAppTab(clientId: string | null): ApplicationTab | null | undefined {
  const query = useAppBrandingQuery(clientId)
  if (!clientId || query.isLoadingError) return null
  if (!query.data) return query.data
  const { name, faviconUrl, logoUrl, logoUrlDark } = query.data
  return { name, faviconUrl, logoUrl, logoUrlDark }
}

/**
 * The sign-in page design the panel of the application's pages shows, from the
 * same answer as `useAppBranding`: the application's active design, else the
 * platform's, or null for none (and for an unknown or inactive application,
 * whose pages `useFlowBranding` gives the platform's design instead).
 * Undefined while it is not known. A failed request is null, not unknown: the
 * panel stays plain rather than waiting on an answer that is not coming. One that
 * fails after an answer changes nothing: read as "no design", the panel would go, and
 * be remembered as gone, where the administrator hid the platform's.
 */
export function useAppLoginDesign(clientId: string | null): LoginDesignRef | null | undefined {
  const query = useAppBrandingQuery(clientId)
  if (!clientId) return null
  if (query.isLoadingError) return null
  if (query.data === undefined) return undefined
  return query.data?.loginDesign ?? null
}

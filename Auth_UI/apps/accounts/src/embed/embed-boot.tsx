import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import * as React from "react"

import { initI18n } from "@authsystem/i18n"
import { setHiddenLanguages } from "@authsystem/i18n/hidden-languages"
import { readCachedBranding, writeCachedBranding } from "@authsystem/ui/branding-cache"
import { applyCachedTheme, readCachedTheme, writeCachedTheme } from "@authsystem/ui/theme/apply-theme"
import { applyCachedFonts, applyPlatformFonts, fontUrlsFrom } from "@authsystem/ui/theme/platform-fonts"
import { HEADER_ICON_SIZE_PX, toApplicationAppearance, toThemeConfig } from "@authsystem/ui/theme/theme-config"
import { applicationPlan, applyPlan, type ThemePlan } from "@authsystem/ui/theme/theme-plan"

import {
  fetchApplicationBranding,
  fetchPlatformBranding,
  type ApplicationBranding,
  type PlatformBranding,
} from "./embed-api"
import { EmbedProviders } from "./embed-root"
import { hostClient, hostLanguage, readParentOrigin } from "./protocol"

/**
 * The appearance the frames wear (OI-324): the linked application's own when it has one, the
 * one its sign-in pages wear, applied and cached exactly as they do (the same key and the same
 * plan, `applicationPlan`, so neither ever overwrites the other's copy); the platform's
 * otherwise. The header icon size stays the platform's, set apart (`keepPlatformHeaderSize`).
 *
 * `application` is the application's read, or null when none was made: no application named,
 * or a panel that wears the look the bar has just cached (`cached`). A read that failed
 * keeps the application's cached look too, else the platform's, as its sign-in pages do while
 * they wait. Null keeps what is on the page: the platform's answer is not there to decide.
 */
export function embedThemePlan(
  platform: PlatformBranding | null,
  clientId: string | null,
  application: PromiseSettledResult<ApplicationBranding | null> | null
): ThemePlan | null {
  const platformTheme = platform ? toThemeConfig(platform.theme ?? null) : null
  const platformPlan: ThemePlan | null = platformTheme && { kind: "apply", config: platformTheme, scope: null }
  if (!clientId) return platformPlan
  if (application?.status === "fulfilled") {
    const appearance = toApplicationAppearance(application.value?.theme, application.value?.themeOwnChoices)
    return appearance ? applicationPlan(clientId, appearance, platformTheme) : platformPlan
  }
  return { kind: "cached", scope: clientId, fallback: platformPlan ?? { kind: "keep" } }
}

/**
 * The platform's header icon size over whatever appearance is on (OI-324), for a frame that
 * may wear an application's, whose appearance always holds the default size (theme-config.ts).
 * On the document element, so it outranks the appearance stylesheet; set through the CSSOM,
 * which style-src does not govern. `theme` is the platform's appearance, or undefined while it
 * is not known (the default size, the shipped preset's).
 */
export function keepPlatformHeaderSize(theme: PlatformBranding["theme"] | undefined): void {
  const size = HEADER_ICON_SIZE_PX[toThemeConfig(theme ?? null).headerIconSize]
  const style = document.documentElement.style
  style.setProperty("--header-icon", `${size.icon / 16}rem`)
  style.setProperty("--header-button", `${size.button / 16}rem`)
}

/**
 * The platform's fonts, hidden languages and, under an application's look, header icon size,
 * as soon as the platform answers; then the appearance `embedThemePlan` picks, once the
 * application's read (made by the bar, side by side with the platform's) has answered too. A
 * panel reads the application only where the bar could leave it nothing to wear: without the
 * platform's appearance the bar caches no look. Exported for its test.
 */
export async function applyBranding(clientId: string | null, isPanel: boolean): Promise<void> {
  const platformRead = fetchPlatformBranding()
  const applicationRead = clientId && !isPanel ? fetchApplicationBranding(clientId) : null
  const platformApplied = platformRead.then(
    (branding) => {
      writeCachedBranding(branding)
      setHiddenLanguages(branding.hiddenLanguages ?? [])
      void applyPlatformFonts(fontUrlsFrom(branding.fonts))
      if (clientId) keepPlatformHeaderSize(branding.theme)
    }
  )
  const [platform, application, applied] = await Promise.allSettled([
    platformRead,
    applicationRead ?? Promise.resolve(null),
    platformApplied,
  ])
  if (applied.status === "rejected") {
    // The cached appearance (or the shipped preset) stays, which is cosmetic.
    console.error("[account-bar] branding failed", applied.reason)
  }
  // An application now known to wear the platform's appearance: its cached one must not
  // paint the next first frame (BrandingProvider forgets it the same way).
  if (clientId && applicationRead && application.status === "fulfilled" && !application.value?.theme) {
    writeCachedTheme(null, clientId)
  }
  // The copy this browser keeps stands in for a read that failed, as on the sign-in pages.
  const known = platform.status === "fulfilled" ? platform.value : (readCachedBranding() ?? null)
  const bare = clientId && isPanel && !known && !readCachedTheme(clientId)
  const [panelRead] = bare ? await Promise.allSettled([fetchApplicationBranding(clientId)]) : [null]
  const plan = embedThemePlan(known, clientId, applicationRead ? application : panelRead)
  if (plan) applyPlan(plan)
}

/**
 * Boots a frame: nothing at all unless a linked application framed it (`readParentOrigin`),
 * then the cached look before the first paint, the language bundle, and the frame. The
 * language is the application page's when it names one (`hostLanguage`), else the person's:
 * one bundle either way, shown and never stored. The look is the application's own when the
 * page names it (`hostClient`) and this browser has seen it, else the platform's.
 */
export async function bootEmbed(render: () => React.ReactNode): Promise<void> {
  const parentOrigin = readParentOrigin()
  if (!parentOrigin) return

  const clientId = hostClient()
  applyCachedTheme(clientId)
  if (clientId) keepPlatformHeaderSize(readCachedBranding()?.theme)
  await Promise.allSettled([initI18n(hostLanguage()), applyCachedFonts()])
  void applyBranding(clientId, new URLSearchParams(window.location.search).has("panel"))

  const queryClient = new QueryClient({
    defaultOptions: {
      // One retry: a refusal at the edge (429) is not worth hammering, and a failed read
      // draws nothing rather than a wrong Sign in.
      queries: { retry: 1, refetchOnWindowFocus: false, staleTime: 30_000 },
    },
  })

  const { createRoot } = await import("react-dom/client")
  createRoot(document.getElementById("root")!).render(
    <React.StrictMode>
      <QueryClientProvider client={queryClient}>
        <EmbedProviders parentOrigin={parentOrigin}>{render()}</EmbedProviders>
      </QueryClientProvider>
    </React.StrictMode>
  )
}

import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import * as React from "react"

import { initI18n } from "@authsystem/i18n"
import { setHiddenLanguages } from "@authsystem/i18n/hidden-languages"
import { writeCachedBranding } from "@authsystem/ui/branding-cache"
import { applyCachedTheme, writeCachedTheme } from "@authsystem/ui/theme/apply-theme"
import { applyCachedFonts, applyPlatformFonts, fontUrlsFrom } from "@authsystem/ui/theme/platform-fonts"
import { toThemeConfig } from "@authsystem/ui/theme/theme-config"
import { applyPlan, type ThemePlan } from "@authsystem/ui/theme/theme-plan"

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
 * one its sign-in pages wear, cached under its code as they cache it; the platform's
 * otherwise. The header icon size stays the platform's either way: an application's
 * appearance always holds the default (theme-config.ts). Null keeps what is on the page: the
 * platform's answer decides that size, and without it the cached look stays, as before.
 *
 * `application` is the application's read, or null when the page names no application; a
 * read that failed keeps the application's cached look, else the platform's, as its sign-in
 * pages do while they wait.
 */
export function embedThemePlan(
  platform: PlatformBranding | null,
  clientId: string | null,
  application: PromiseSettledResult<ApplicationBranding | null> | null
): ThemePlan | null {
  if (!platform) return null
  const platformTheme = toThemeConfig(platform.theme ?? null)
  const platformPlan: ThemePlan = { kind: "apply", config: platformTheme, scope: null }
  if (!clientId || !application) return platformPlan
  if (application.status === "rejected") return { kind: "cached", scope: clientId, fallback: platformPlan }
  const theme = application.value?.theme
  if (!theme) return platformPlan
  return {
    kind: "apply",
    config: { ...toThemeConfig(theme), headerIconSize: platformTheme.headerIconSize },
    scope: clientId,
  }
}

/**
 * The platform's fonts and hidden languages, as BrandingProvider applies them, and the
 * appearance `embedThemePlan` picks. The two reads run side by side.
 */
async function applyBranding(clientId: string | null): Promise<void> {
  const [platform, application] = await Promise.allSettled([
    fetchPlatformBranding(),
    clientId ? fetchApplicationBranding(clientId) : Promise.resolve(null),
  ])
  if (platform.status === "fulfilled") {
    writeCachedBranding(platform.value)
    setHiddenLanguages(platform.value.hiddenLanguages ?? [])
    void applyPlatformFonts(fontUrlsFrom(platform.value.fonts))
  } else {
    // The cached appearance (or the shipped preset) stays, which is cosmetic.
    console.error("[account-bar] branding failed", platform.reason)
  }
  // An application now known to wear the platform's appearance: its cached one must not
  // paint the next first frame (BrandingProvider forgets it the same way).
  if (clientId && application.status === "fulfilled" && !application.value?.theme) {
    writeCachedTheme(null, clientId)
  }
  const plan = embedThemePlan(
    platform.status === "fulfilled" ? platform.value : null,
    clientId,
    clientId ? application : null
  )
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
  await Promise.allSettled([initI18n(hostLanguage()), applyCachedFonts()])
  void applyBranding(clientId)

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

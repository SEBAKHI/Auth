import * as React from "react"
import { ShieldCheck } from "lucide-react"
import { Trans } from "react-i18next"

import { LanguageToggle } from "@authsystem/ui/common/language-toggle"
import { ThemeToggle } from "@authsystem/ui/common/theme-toggle"
import { Card, CardContent } from "@authsystem/ui/card"
import { useBranding, type LoginDesignRef } from "@authsystem/ui/branding"
import type { DesignFrameState } from "@authsystem/ui/login-design/design-frame"
import LoginDesignPanel from "@authsystem/ui/login-design/login-design-panel"
import {
  forgetPanellessApplication,
  readPanellessApplication,
  rememberPanellessApplication,
} from "@authsystem/ui/panelless-applications"
import { LOGO_HEIGHT, LOGO_MAX_ASPECT, LogoMark, PlatformMark, resolveLogoHeight } from "@authsystem/ui/logo-mark"
import { pickLogo } from "@authsystem/ui/theme/pick-logo"
import { useResolvedTheme } from "@authsystem/ui/theme-provider"
import { cn } from "@authsystem/ui/utils"

// Imported with the page, not as a chunk of its own: it is 2 KB, and a lazy component put
// a round trip in front of the design on a first visit and, on every visit, React's hold
// of up to 300 ms before revealing what a Suspense boundary was waiting for (measured on
// a deployed instance, 2026-10-30). It is still mounted only where the panel shows and a design
// is named, so nothing of a design is fetched elsewhere.

/** The panel is shown from the `lg` breakpoint (1024px) up. */
const PANEL_QUERY = "(min-width: 1024px)"

function subscribePanel(onStoreChange: () => void) {
  const query = window.matchMedia(PANEL_QUERY)
  query.addEventListener("change", onStoreChange)
  return () => query.removeEventListener("change", onStoreChange)
}

/** Whether the panel is on screen: nothing of a design is fetched where it is not. */
function usePanelShown() {
  return React.useSyncExternalStore(
    subscribePanel,
    () => window.matchMedia(PANEL_QUERY).matches,
    () => false
  )
}

/**
 * The design on a page of an application's flow: the application (its client id) and the
 * design its public branding named — its own active design, else the platform's; null for
 * the plain panel; undefined while the branding is not known, so the panel shows no guess.
 *
 * `panelShown` is false when the application's pages go without the panel, whatever its
 * design; undefined while its answer is not known, and after a request that failed.
 * `platformLogoShown` is its choice for the platform's logo on those pages, and counts there
 * only: with a panel, the design's own choice decides.
 */
export type FlowLoginDesign = {
  clientId: string
  design: LoginDesignRef | null | undefined
  panelShown: boolean | undefined
  platformLogoShown: boolean | undefined
}

/**
 * The page shared by all unauthenticated auth screens, in two halves.
 *
 * The half on the inline-start side is the platform's: its mark in the corner,
 * the screen's title and form, and the trust marker. The other half is the
 * panel, shown from the `lg` breakpoint up; it is a plain surface until a
 * design fills it. The administrator may hide it: the page is then the form
 * half alone, except where an application's own design still fills it. An
 * application may hide it on its own pages, and its own design with it.
 *
 * Each logo has one place. The platform's mark is in the corner, at the height
 * the administrator chose for it, on every page. Behind a pending authorize
 * request the application is where the visitor is going, so its logo sits above
 * the title, at the height chosen for it, with its name spelled out under it; the
 * trust marker below names the platform. An application's design may hide the
 * platform's mark, and so may the application where it hides the panel: the
 * corner is then empty, and nothing moves into it. The
 * panel never carries the visitor's bearings: under `lg` it is gone, and the form
 * half has to say on its own which application this is.
 */
export function AuthLayout({
  title,
  subtitle,
  children,
  footer,
  pageFooter,
  appName,
  appLogoUrl,
  appLogoUrlDark,
  appLogoHeightPx,
  continueTo,
  showPlatformLogo,
  securedBy,
  loginDesign,
}: {
  title: string
  subtitle?: string
  children: React.ReactNode
  footer?: React.ReactNode
  /**
   * Page-level footer at the bottom of the form half, visually detached from
   * the auth card — for ambient links (privacy policy) that must not compete
   * with the card's own actions.
   */
  pageFooter?: React.ReactNode
  /**
   * Display name of the application behind a pending authorize request.
   * When set, the page shows that application's logo above the title and the
   * persistent `securedBy` trust marker. Must come from the public-branding
   * endpoint — never from URL parameters.
   */
  appName?: string | null
  /** Logo of that application. */
  appLogoUrl?: string | null
  /**
   * Its dark-mode logo, shown while the dark theme is active; the light one
   * stands in for it when absent (and the other way round), as for the
   * platform's own logos.
   */
  appLogoUrlDark?: string | null
  /**
   * The height the application's logo is drawn at, in pixels, from its public
   * branding; null or left out draws it at the default (48px).
   */
  appLogoHeightPx?: number | null
  /** The line under the title naming the application, e.g. "Continue to Acme." */
  continueTo?: string | null
  /**
   * False when the application's design hides the platform's mark: only that
   * mark goes, the corner stays empty, the application's logo stays above the
   * title, and the trust marker still names the platform. Ignored without an
   * application, on the platform's own pages.
   * Left out, the design's own choice decides (shown when there is no design).
   */
  showPlatformLogo?: boolean
  /** Trust marker under the card, e.g. "Secured by Acme". */
  securedBy?: React.ReactNode
  /**
   * The design of a page of an application's flow (`useFlowBranding`). Left out, the
   * page is the platform's own and shows the platform's design.
   */
  loginDesign?: FlowLoginDesign
}) {
  const resolvedTheme = useResolvedTheme()
  const {
    loginDesign: platformDesign,
    logoUrl: platformLogo,
    logoHeightPx: platformLogoHeight,
    name: platformName,
    isPending: brandingPending,
    loginPanelShown,
    ipDataAttributionShown,
  } = useBranding()
  // The application's flow names its design (its own, else the platform's, decided by the
  // server); the platform's own pages show the platform's.
  const design = loginDesign ? loginDesign.design : platformDesign
  const designClientId = loginDesign?.clientId ?? null
  // Hidden by the application, the panel goes on its pages, and its own design with it.
  const hiddenByApplication = loginDesign?.panelShown === false
  // Hidden by the administrator, the panel goes and the form takes the whole page. A design
  // the page still names is an application's own (the server offers the platform's nowhere
  // then), and it keeps its panel. Kept while either answer is unknown: no guess removes it.
  const answeredPanel = !(hiddenByApplication || (loginPanelShown === false && design === null))
  // Whether both answers that decide it are in. Until then, a browser that last saw this
  // application without a panel draws the page that way from its first frame.
  const panelAnswered =
    hiddenByApplication ||
    (loginDesign?.panelShown === true && (Boolean(design) || loginPanelShown !== undefined))
  const lastSeen = React.useMemo(
    () => (designClientId ? readPanellessApplication(designClientId) : null),
    [designClientId]
  )
  const remembered = panelAnswered ? null : lastSeen
  const hasPanel = answeredPanel && !remembered
  const panelShown = usePanelShown()
  const panelKey = design && panelShown ? `${designClientId ?? ""}|${design.id}|${design.contentHash}` : null
  // The state belongs to one design: another design starts again from "pending".
  const [panel, setPanel] = React.useState<{ key: string | null; state: DesignFrameState }>({
    key: null,
    state: "pending",
  })
  const panelState = panel.key === panelKey ? panel.state : "pending"
  const keepsPlatformLogo =
    showPlatformLogo ??
    (hiddenByApplication ? loginDesign.platformLogoShown : design?.showPlatformLogo) ??
    true
  React.useEffect(() => {
    if (!designClientId || !panelAnswered) return
    if (answeredPanel) forgetPanellessApplication(designClientId)
    else rememberPanellessApplication({ clientId: designClientId, platformLogoShown: keepsPlatformLogo })
  }, [designClientId, panelAnswered, answeredPanel, keepsPlatformLogo])
  // A logo that fails to load is dropped, not drawn as a broken image beside
  // the application name it would repeat. Kept by address, so another logo
  // (the other mode, a new upload) is tried afresh.
  const [failedLogo, setFailedLogo] = React.useState<string | null>(null)
  const pickedLogo = appName
    ? pickLogo(appLogoUrl ?? null, appLogoUrlDark ?? null, resolvedTheme)
    : null
  const appLogo = pickedLogo !== failedLogo ? pickedLogo : null
  const dropLogo = () => setFailedLogo(pickedLogo)
  // The application is named nowhere else on a page that has no "Continue to" line
  // (logout, signed out): without a usable logo there, its name is written instead.
  const appNamedAsText = Boolean(appName) && !appLogo && !continueTo
  // Hiding the platform's mark hides that mark alone: nothing takes its place. A return visit
  // waits for the answer the way it last saw the page, so a hidden mark does not flash; once a
  // request has failed (no design, not an unknown one) no application is named, and the mark is.
  const showsPlatformMark =
    remembered && design === undefined
      ? remembered.platformLogoShown
      : !appName || keepsPlatformLogo

  return (
    <div className={cn("grid min-h-svh", hasPanel && "lg:grid-cols-2")}>
      <div className="flex min-w-0 flex-col gap-6 p-4 md:p-6">
        <header className="flex items-center justify-between gap-4">
          <div className="flex min-w-0 items-center">
            {showsPlatformMark ? (
              <PlatformMark
                src={platformLogo}
                name={platformName}
                heightPx={platformLogoHeight}
                pending={brandingPending}
              />
            ) : null}
          </div>
          <div className="flex shrink-0 items-center gap-1">
            <LanguageToggle />
            <ThemeToggle />
          </div>
        </header>

        <main className="flex flex-1 flex-col items-center justify-center">
          <div className="w-full max-w-sm">
            <div className="mb-6 flex flex-col items-center gap-2 text-center">
              {appLogo ? (
                <LogoMark
                  src={appLogo}
                  alt={appName!}
                  heightPx={resolveLogoHeight(appLogoHeightPx, LOGO_HEIGHT.applicationDefault)}
                  maxAspect={LOGO_MAX_ASPECT.application}
                  onError={dropLogo}
                  className="mb-2"
                />
              ) : null}
              {appNamedAsText ? (
                // An application's name may run to 200 characters with no space.
                <p className="mb-2 max-w-full text-sm font-semibold wrap-anywhere">{appName}</p>
              ) : null}

              <h1 className="font-heading text-xl font-semibold tracking-tight">{title}</h1>
              {appName && continueTo ? (
                // An application's name may run to 200 characters with no space.
                <p className="max-w-full text-sm wrap-anywhere text-muted-foreground">
                  {continueTo}
                </p>
              ) : null}
              {subtitle ? (
                <p className="text-sm text-muted-foreground">{subtitle}</p>
              ) : null}
            </div>

            <Card>
              <CardContent>{children}</CardContent>
            </Card>

            {appName && securedBy ? (
              <div className="mt-4 flex items-center justify-center gap-1.5 text-xs text-muted-foreground">
                <ShieldCheck className="size-3.5" />
                {securedBy}
              </div>
            ) : null}

            {footer ? (
              <div className="mt-4 text-center text-sm text-muted-foreground">
                {footer}
              </div>
            ) : null}
          </div>
        </main>

        {pageFooter || ipDataAttributionShown ? (
          <footer className="flex flex-col gap-1 text-center text-xs text-muted-foreground">
            {pageFooter ? <div>{pageFooter}</div> : null}
            {ipDataAttributionShown ? <IpDataAttribution /> : null}
          </footer>
        ) : null}
      </div>

      {/* Plain until a design has rendered in it, which is also when it starts to count for
          assistive technology: the design may hold links. */}
      {hasPanel ? (
        <div
          aria-hidden={panelState === "rendered" ? undefined : true}
          data-slot="auth-panel"
          data-design-state={panelKey ? panelState : undefined}
          className="relative hidden overflow-hidden bg-muted lg:block"
        >
          {design && panelKey ? (
            <div className="absolute inset-0">
              <LoginDesignPanel
                key={panelKey}
                clientId={designClientId}
                design={design}
                onStateChange={(state) => setPanel({ key: panelKey, state })}
              />
            </div>
          ) : null}
        </div>
      ) : null}
    </div>
  )
}

/** DB-IP's page, which its licence asks the attribution to link to. */
const IP_DATA_PROVIDER_URL = "https://db-ip.com"

/** The licence of DB-IP's Lite data. */
const IP_DATA_LICENSE_URL = "https://creativecommons.org/licenses/by/4.0/"

/**
 * The attribution the IP data's licence (CC BY 4.0) asks for wherever the data is used
 * (S25): the pages of the sign-in flow compare the sign-in's country and network while
 * the server has the data, so they say whose data that is, and only then (the public
 * branding's `ipDataAttributionShown`). In the page's footer under the privacy link, at
 * that link's size and colour, away from the form. The two names stay as published in
 * every language; only the sentence around them is translated, and neither name breaks
 * across lines (at 375px an Arabic sentence otherwise split "CC BY 4.0"). No `dir`: the
 * browser lays the Latin names out correctly inside an Arabic sentence on its own.
 */
function IpDataAttribution() {
  return (
    <p data-slot="ip-data-attribution">
      <Trans
        i18nKey="auth.ipDataAttribution"
        components={{
          provider: (
            <a
              href={IP_DATA_PROVIDER_URL}
              target="_blank"
              rel="noopener noreferrer"
              className="whitespace-nowrap underline underline-offset-4"
            />
          ),
          license: (
            <a
              href={IP_DATA_LICENSE_URL}
              target="_blank"
              rel="noopener noreferrer"
              className="whitespace-nowrap underline underline-offset-4"
            />
          ),
        }}
      />
    </p>
  )
}

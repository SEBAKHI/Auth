import { useQuery } from "@tanstack/react-query"
import * as React from "react"
import { useTranslation } from "react-i18next"

import { setHiddenLanguages } from "@authsystem/i18n/hidden-languages"
import { useTheme, type ResolvedTheme } from "@authsystem/ui/theme-provider"
import { LOGO_HEIGHT, resolveLogoHeight } from "@authsystem/ui/logo-mark"
import { pickLogo } from "@authsystem/ui/theme/pick-logo"
import { api } from "@authsystem/api/client"
import { unwrap } from "@authsystem/api/helpers"
import { API_BASE_URL } from "@authsystem/api/env"
import { platformFaviconUrl } from "@authsystem/api/platform-favicon"
import type { Schemas } from "@authsystem/api/types"
import { readCachedBranding, writeCachedBranding } from "@authsystem/ui/branding-cache"
import { applicationPlan, applyPlan, type ThemePlan } from "@authsystem/ui/theme/theme-plan"
import { applyPlatformFonts, fontUrlsFrom } from "@authsystem/ui/theme/platform-fonts"
import { writeCachedTheme } from "@authsystem/ui/theme/apply-theme"
import {
  toThemeConfig,
  type ApplicationAppearance,
  type ThemeConfig,
} from "@authsystem/ui/theme/theme-config"

export const BRANDING_QUERY_KEY = ["platform-branding"] as const

/**
 * The icon the HTML already names: the API's stable copy of the favicon, or of the product's
 * default mark when there is none.
 */
const STABLE_FAVICON = platformFaviconUrl(API_BASE_URL)

/** Which design a sign-in page shows in its panel: its id, its version, its logo choice. */
export type LoginDesignRef = Schemas["LoginDesignRefDto"]

interface BrandingValue {
  /** Platform display name (admin-configured, falls back to the app default). */
  name: string
  /**
   * Absolute logo URL for the active theme (falls back to the other theme's
   * logo), or null when no logo has been uploaded.
   */
  logoUrl: string | null
  /** Each theme's own logo, for a mark that stands on something else than the page. */
  lightLogoUrl: string | null
  darkLogoUrl: string | null
  /**
   * The height the logo is drawn at on the sign-in pages, in pixels: the one
   * the administrator chose, else the default (60px) — also while the branding
   * is unknown, so the corner's reservation has the likeliest height.
   */
  logoHeightPx: number
  /**
   * True only while the branding is genuinely unknown — no cached copy and no
   * response yet.
   *
   * Without it, "not fetched yet" was indistinguishable from "no logo
   * uploaded", so every cold load painted the default shield and the default
   * product name and then replaced both. Consumers must render a reservation
   * rather than a guess while this is set.
   */
  isPending: boolean
  /**
   * Whether the sign-in page offers "Stay signed in" (OI-165): false when the
   * administrator decides for everyone. The server applies that decision to
   * every sign-in whatever the page sends, so this only decides what is shown:
   * true when the payload lacks the field (an older API), or when the request
   * failed with no cached copy, as before the setting existed (a cached answer
   * followed by a failed refetch keeps the cached answer). Null while nothing
   * is known yet: the page then holds the box's place without showing it, so
   * the box neither flashes in and out where it is hidden nor pushes the
   * button down where it is shown. A copy cached from a previous visit may
   * answer first; the refetch corrects it. It is the deployment's setting,
   * never the person's tick.
   */
  staySignedInOffered: boolean | null
  /**
   * The sign-in page's options (OI-215): whether a code sent by email is
   * offered, which method comes first, and what a sign-up asks for. A hint for
   * what is shown, cached with the rest of the branding: the server decides every
   * request on its own settings. Null while nothing is known yet. A payload
   * without the fields (an older API, or a copy cached before them) offers no
   * code, which is the page every visitor always saw.
   */
  signInOptions: SignInOptions | null
  /**
   * The design the platform's own sign-in pages show in their panel: null for the
   * plain panel (none active, or the request failed), undefined while nothing is
   * known yet, so the panel never shows a guess.
   */
  loginDesign: LoginDesignRef | null | undefined
  /**
   * Whether the sign-in pages have the panel beside the form: false when the administrator
   * hid it, undefined while nothing is known yet (the panel keeps its place meanwhile). A
   * payload without the field (an older API, or a copy cached before it) shows the panel.
   */
  loginPanelShown: boolean | undefined
  /**
   * Whether the sign-in pages carry DB-IP's attribution under the privacy link: true only
   * when the server says so (it looks addresses up in DB-IP's data only while a folder for
   * the files is set, and its licence asks for the link on the pages that use it). False
   * while nothing is known, after a failed request, and from an older API or a copy cached
   * before the field: in each, the page shows no line.
   */
  ipDataAttributionShown: boolean
}

export type SignInMethod = "password" | "code"

export interface SignInOptions {
  /** Whether the page offers a code sent by email (email sending is on). */
  codeSignInOffered: boolean
  /**
   * Whether passkeys may run on the sign-in page (OI-280): switched on, with an
   * RP ID. The page then asks, after the address, whether it has a passkey, and
   * shapes its first screen by this at first paint. A hint: the passkey routes'
   * 404 stays the authority. Absent (an older API, or a copy cached before the
   * field) reads false, the page every visitor saw before.
   */
  passkeySignInOffered: boolean
  /** The method the page puts first; the other stays a visible link. */
  primaryMethod: SignInMethod
  /** Whether a visitor may create an account. */
  selfRegistrationOpen: boolean
  /** Whether a new account must set a password. */
  passwordAtSignUp: boolean
  /** Whether a new account must give a first and last name. */
  nameAtSignUp: boolean
}

/** What the page offers when the payload says nothing of the code sign-in. */
const PASSWORD_ONLY: SignInOptions = {
  codeSignInOffered: false,
  passkeySignInOffered: false,
  primaryMethod: "password",
  selfRegistrationOpen: true,
  passwordAtSignUp: true,
  nameAtSignUp: true,
}

export function toSignInOptions(payload: {
  codeSignInOffered?: boolean
  passkeySignInOffered?: boolean
  primaryMethod?: string
  selfRegistrationOpen?: boolean
  passwordAtSignUp?: boolean
  nameAtSignUp?: boolean
}): SignInOptions {
  // Read on its own: a payload that offers passkeys may predate nothing else.
  const passkeySignInOffered = payload.passkeySignInOffered === true
  if (payload.codeSignInOffered === undefined) {
    return { ...PASSWORD_ONLY, passkeySignInOffered }
  }
  const codeSignInOffered = payload.codeSignInOffered === true
  return {
    codeSignInOffered,
    passkeySignInOffered,
    // Never the code first where no code can be sent.
    primaryMethod:
      codeSignInOffered && payload.primaryMethod === "code" ? "code" : "password",
    selfRegistrationOpen: payload.selfRegistrationOpen !== false,
    passwordAtSignUp: payload.passwordAtSignUp !== false,
    nameAtSignUp: payload.nameAtSignUp !== false,
  }
}

const BrandingContext = React.createContext<BrandingValue | undefined>(
  undefined
)

type ThemePreviewValue = {
  /** The appearance the platform has saved. */
  savedTheme: ThemeConfig
  /** The one its pages show now: an administrator's unsaved draft, else the saved one. */
  shownTheme: ThemeConfig
  /**
   * Shows an unsaved appearance on this page only, until replaced or cleared
   * with null. Nothing is cached and no other visitor sees it.
   */
  setThemePreview: (config: ThemeConfig | null) => void
}

const ThemePreviewContext = React.createContext<ThemePreviewValue | undefined>(
  undefined
)

/**
 * Computes and applies an appearance.
 *
 * The colour registry (~40 KB) is loaded only when there is something to
 * compute. The shipped preset needs nothing — preset.css already draws it —
 * and an appearance this browser has computed before is in the cache with
 * the key it was computed from. So the sign-in pages download the registry
 * once per appearance change, not once per visit, and never on an install
 * that keeps the default (`login-payload.spec.ts` measures that).
 */
function useAppliedTheme(plan: ThemePlan) {
  // The key is the plan itself, so the effect reads it back from the key
  // rather than from a value captured in render.
  const key = JSON.stringify(plan)
  React.useEffect(() => applyPlan(JSON.parse(key) as ThemePlan), [key])
}

/** What an application puts on the browser tab, in place of the platform's name and icon. */
export type ApplicationTab = {
  name: string
  /** Its own icon; without one, its logo of the current mode stands in. */
  faviconUrl: string | null
  logoUrl: string | null
  logoUrlDark: string | null
}

/**
 * An application, as a page of its flow knows it. Its own appearance, none (null: the
 * platform's shows), or not known yet (undefined); and the same three for its tab, which
 * does not depend on the appearance's switch.
 */
export type ApplicationTheme = {
  clientId: string
  appearance: ApplicationAppearance | null | undefined
  tab: ApplicationTab | null | undefined
}

/** Null: the page names no application. */
type ApplicationThemeRegistry = (value: ApplicationTheme | null) => (() => void) | undefined

const ApplicationThemeContext = React.createContext<ApplicationThemeRegistry | null>(null)

/**
 * Puts the application's own appearance on the page in place of the
 * platform's, which shows through in each choice left to it
 * (`mergeAppearance`), and its name and icon on the browser tab, for as long as the
 * calling component is mounted. A no-op outside a BrandingProvider that takes
 * applications' appearances (the console's, which is never an application's page).
 */
export function useApplicationTheme(
  clientId: string | null,
  appearance: ApplicationAppearance | null | undefined,
  tab: ApplicationTab | null | undefined
) {
  const register = React.useContext(ApplicationThemeContext)
  // A part not known yet is left out of the key, and so reads back as undefined.
  const key = JSON.stringify({ appearance, tab })
  React.useEffect(() => {
    if (!register) return
    return register(clientId ? { clientId, ...(JSON.parse(key) as Omit<ApplicationTheme, "clientId">) } : null)
  }, [register, clientId, key])
}

/** Uploads are served by the API host; resolve relative keys against it. */
function toAbsolute(url: string | null | undefined): string | null {
  if (!url) return null
  return url.startsWith("/") ? `${API_BASE_URL}${url}` : url
}

/** Uploaded images are WebP, the HTML's stable copy PNG: the browser reads the type from the file. */
function setTabIcon(href: string | null) {
  const link = document.querySelector<HTMLLinkElement>('link[rel="icon"]')
  if (!link || !href) return
  link.removeAttribute("type")
  if (link.href !== href) link.href = href
}

export { pickLogo }

/**
 * Fetches the public platform branding (anonymous endpoint) and applies it to
 * the browser tab (title + favicon), which it alone writes. Screens read the name/logo via
 * `useBranding` — the sidebar header and the auth layout both do.
 *
 * `applicationScope` turns on applications' own appearances (the accounts
 * app): a page of an application's flow then shows that application's
 * appearance in place of the platform's (`useApplicationTheme`). Its value is
 * the application the first frame was painted for (`applyCachedTheme`), or
 * null. Left out (the console), applications' appearances never apply.
 *
 * `requestInHistory`: the page this document opened on holds its request in the history
 * entry, not in its address (a reload of the second step), so its application is not known
 * before the page stands. The tab waits for the page, as it does under `applicationScope`.
 *
 * `fresh` asks the server on every read, past the browser's own copy of the
 * answer (`max-age=60`, OI-325). The console sets it: it saves the branding and
 * reads it back at once, and a reused copy would put the old values back on
 * screen and in the stored copy. The sign-in pages leave it out and reuse it.
 */
export function BrandingProvider({
  children,
  applicationScope,
  requestInHistory = false,
  fresh = false,
}: {
  children: React.ReactNode
  applicationScope?: string | null
  requestInHistory?: boolean
  fresh?: boolean
}) {
  const { t } = useTranslation()
  const { resolvedTheme } = useTheme()

  const query = useQuery({
    queryKey: BRANDING_QUERY_KEY,
    queryFn: () =>
      unwrap(
        fresh
          ? api.GET("/api/v1/Platform/branding", { cache: "no-cache" })
          : api.GET("/api/v1/Platform/branding")
      ),
    staleTime: 5 * 60 * 1000,
    initialData: readCachedBranding,
    // The cache is of unknown age, so it seeds the first paint but must never
    // suppress the refetch: stamping it as already-stale makes this
    // show-cached-then-revalidate rather than trust-cached-for-five-minutes.
    initialDataUpdatedAt: 0,
  })

  const isPending = query.data === undefined
  const name = query.data?.platformName || t("common.appName")
  const lightLogoUrl = toAbsolute(query.data?.logoUrl)
  const darkLogoUrl = toAbsolute(query.data?.logoUrlDark)
  const logoUrl = pickLogo(lightLogoUrl, darkLogoUrl, resolvedTheme)
  // Dedicated square favicon when uploaded; wordmark logos are illegible at
  // tab-icon size, so admins can set a distinct mark. Falls back to the logo.
  const faviconUrl = toAbsolute(query.data?.faviconUrl) ?? logoUrl
  const logoHeightPx = resolveLogoHeight(query.data?.logoHeightPx, LOGO_HEIGHT.platformDefault)

  React.useEffect(() => {
    if (query.data) writeCachedBranding(query.data)
  }, [query.data])

  // The languages the menus leave out, keyed on the list: the language store keeps its own
  // copy for the next load, and moves this page to English if its language was just hidden.
  // A payload without the field (an older API) hides none.
  const hiddenLanguagesKey = query.data ? JSON.stringify(query.data.hiddenLanguages ?? []) : null
  React.useEffect(() => {
    if (hiddenLanguagesKey) setHiddenLanguages(JSON.parse(hiddenLanguagesKey) as string[])
  }, [hiddenLanguagesKey])

  // The platform's fonts, keyed on their addresses: a refetch that changes nothing applies
  // nothing. Applied before React mounts from the cached copy (applyCachedFonts); this puts
  // the current answer in place, and takes a removed font away.
  const fontsKey = query.data ? JSON.stringify(fontUrlsFrom(query.data.fonts)) : null
  React.useEffect(() => {
    if (fontsKey) void applyPlatformFonts(JSON.parse(fontsKey))
  }, [fontsKey])

  const staySignedInOffered = query.data
    ? query.data.staySignedInOffered !== false
    : query.isError
      ? true
      : null

  // Keyed on the options themselves, not the payload object, so a refetch that
  // changes nothing keeps the same value (as the saved theme below).
  const signInOptionsKey = query.data
    ? JSON.stringify(toSignInOptions(query.data))
    : query.isError
      ? JSON.stringify(PASSWORD_ONLY)
      : null
  const signInOptions = React.useMemo<SignInOptions | null>(
    () => (signInOptionsKey ? JSON.parse(signInOptionsKey) : null),
    [signInOptionsKey]
  )

  // A payload without the field (an older API, or a copy cached before it) has no design.
  const loginDesignKey = query.data
    ? JSON.stringify(query.data.loginDesign ?? null)
    : query.isError
      ? "null"
      : undefined
  const loginDesign = React.useMemo<LoginDesignRef | null | undefined>(
    () => (loginDesignKey === undefined ? undefined : (JSON.parse(loginDesignKey) as LoginDesignRef | null)),
    [loginDesignKey]
  )

  const loginPanelShown = query.data ? query.data.loginPanelShown !== false : query.isError ? true : undefined

  const ipDataAttributionShown = query.data?.ipDataAttributionShown === true

  const value = React.useMemo<BrandingValue>(
    () => ({
      name,
      logoUrl,
      lightLogoUrl,
      darkLogoUrl,
      logoHeightPx,
      isPending,
      staySignedInOffered,
      signInOptions,
      loginDesign,
      loginPanelShown,
      ipDataAttributionShown,
    }),
    [
      name,
      logoUrl,
      lightLogoUrl,
      darkLogoUrl,
      logoHeightPx,
      isPending,
      staySignedInOffered,
      signInOptions,
      loginDesign,
      loginPanelShown,
      ipDataAttributionShown,
    ]
  )

  // Unknown until the branding arrives: applying the default meanwhile would
  // replace a returning visitor's cached colours with the shipped ones.
  const savedThemeKey = query.data ? JSON.stringify(query.data.theme ?? null) : null
  const savedTheme = React.useMemo(
    () => toThemeConfig(savedThemeKey ? JSON.parse(savedThemeKey) : null),
    [savedThemeKey]
  )
  const [preview, setThemePreview] = React.useState<ThemeConfig | null>(null)

  // The application of the page's flow, latest registration first. Until a
  // page says which one it names, or none, the application the first frame was painted for
  // (`applicationScope`) stands in, so the platform's colours do not replace
  // its cached ones before its flow says what it shows.
  const [registrations, setRegistrations] = React.useState<{ id: number; value: ApplicationTheme }[]>([])
  const [registered, setRegistered] = React.useState(false)
  const nextId = React.useRef(0)
  const registry = React.useMemo<ApplicationThemeRegistry | null>(() => {
    if (applicationScope === undefined) return null
    return (value) => {
      setRegistered(true)
      if (!value) return
      const id = ++nextId.current
      setRegistrations((current) => [...current, { id, value }])
      return () => setRegistrations((current) => current.filter((entry) => entry.id !== id))
    }
  }, [applicationScope])
  const application: ApplicationTheme | null =
    registrations.at(-1)?.value ??
    (!registered && applicationScope
      ? { clientId: applicationScope, appearance: undefined, tab: undefined }
      : null)

  // The browser tab, the application's or the platform's. Undefined leaves it as it is: while
  // it is not known whose page this is, no name is written that the next moment corrects. And
  // while the platform's answer is pending, `name` is the compiled-in product name: the
  // document's own title is the better placeholder.
  const applicationTab = application ? application.tab : !registered && requestInHistory ? undefined : null
  const platformTab = isPending ? undefined : { name, icon: faviconUrl ?? STABLE_FAVICON }
  const tab = applicationTab
    ? {
        name: applicationTab.name,
        icon:
          toAbsolute(applicationTab.faviconUrl) ??
          pickLogo(toAbsolute(applicationTab.logoUrl), toAbsolute(applicationTab.logoUrlDark), resolvedTheme) ??
          faviconUrl ??
          STABLE_FAVICON,
      }
    : applicationTab === null
      ? platformTab
      : undefined
  const tabName = tab?.name
  const tabIcon = tab?.icon
  const tabClientId = applicationTab && application ? application.clientId : null
  const [documentTitle] = React.useState(() => document.title)

  // An application's name leaves the tab with its page, whatever comes next: until the next
  // page's is known, the document's own title stands, as on a page just opened.
  React.useEffect(() => {
    if (tabName === undefined) return
    document.title = tabName
    if (tabClientId) return () => void (document.title = documentTitle)
  }, [tabName, tabClientId, documentTitle])

  // The HTML names the platform's icon already (favicon-link.ts), so its first paint is right.
  // This follows a change made while the page is open: the uploaded image by its own address,
  // which a new upload changes, where the stable copy may sit in the browser's cache for an hour.
  React.useEffect(() => {
    if (!tabIcon) return
    setTabIcon(tabIcon)
    if (tabClientId) return () => setTabIcon(STABLE_FAVICON)
  }, [tabIcon, tabClientId])

  // An application now known to show the platform's appearance: its cached
  // one must not paint its next first frame.
  const forgetClientId = application?.appearance === null ? application.clientId : null
  React.useEffect(() => {
    if (forgetClientId) writeCachedTheme(null, forgetClientId)
  }, [forgetClientId])

  const platformPlan: ThemePlan =
    savedThemeKey === null ? { kind: "keep" } : { kind: "apply", config: savedTheme, scope: null }
  const platformTheme = savedThemeKey !== null ? savedTheme : query.isError ? null : undefined
  const plan: ThemePlan = preview
    ? { kind: "apply", config: preview }
    : application?.appearance
      ? applicationPlan(application.clientId, application.appearance, platformTheme)
      : application && application.appearance === undefined
        ? { kind: "cached", scope: application.clientId, fallback: platformPlan }
        : platformPlan
  useAppliedTheme(plan)

  const previewValue = React.useMemo<ThemePreviewValue>(
    () => ({ savedTheme, shownTheme: preview ?? savedTheme, setThemePreview }),
    [savedTheme, preview]
  )

  return (
    <BrandingContext.Provider value={value}>
      <ThemePreviewContext.Provider value={previewValue}>
        <ApplicationThemeContext.Provider value={registry}>
          {children}
        </ApplicationThemeContext.Provider>
      </ThemePreviewContext.Provider>
    </BrandingContext.Provider>
  )
}

/** The saved appearance, and a way to preview another one on this page. */
export function useThemePreview(): ThemePreviewValue {
  const context = React.useContext(ThemePreviewContext)
  if (!context) {
    throw new Error("useThemePreview must be used within a BrandingProvider")
  }
  return context
}

export function useBranding(): BrandingValue {
  const context = React.useContext(BrandingContext)
  if (!context) {
    throw new Error("useBranding must be used within a BrandingProvider")
  }
  return context
}

/**
 * Square platform logo mark: the uploaded logo when set, otherwise the given
 * fallback (the default shield icon), in a preset-styled tile.
 *
 * While the branding is still unknown neither is drawn. The fallback is a
 * statement — "this platform has no logo" — and asserting it before the answer
 * arrives is what made the default shield flash on every cold load. An empty
 * element carrying the same classes holds the height so the real mark does not
 * shove the page when it lands.
 */
export function BrandingLogo({
  fallback,
  className,
  on,
}: {
  /** Shown when no logo is uploaded; a function receives the platform's name. */
  fallback: React.ReactNode | ((name: string) => React.ReactNode)
  className?: string
  /** The mode of what the logo stands on, where that is not the page. */
  on?: ResolvedTheme
}) {
  const branding = useBranding()
  const { name, isPending } = branding
  const logoUrl = on
    ? pickLogo(branding.lightLogoUrl, branding.darkLogoUrl, on)
    : branding.logoUrl

  if (isPending) {
    return <div aria-hidden className={className ?? "size-8"} />
  }

  return logoUrl ? (
    <img
      src={logoUrl}
      alt={name}
      className={className ?? "size-8 rounded-lg object-cover"}
    />
  ) : (
    <>{typeof fallback === "function" ? fallback(name) : fallback}</>
  )
}

/**
 * The sign-in options alone (OI-215), for a page that only adjusts to them: null
 * while unknown, and outside a BrandingProvider, where the caller falls back to
 * what every deployment did before the options existed.
 */
export function useSignInOptions(): SignInOptions | null {
  return React.useContext(BrandingContext)?.signInOptions ?? null
}

/**
 * Whether the sign-in pages have the panel beside the form, for a screen that only describes
 * it: undefined while unknown, and outside a BrandingProvider.
 */
export function useLoginPanelShown(): boolean | undefined {
  return React.useContext(BrandingContext)?.loginPanelShown
}

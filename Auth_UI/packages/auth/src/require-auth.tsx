import { Navigate, Outlet, useLocation } from "react-router-dom"

import { Spinner } from "@authsystem/ui/spinner"

import { useAuth } from "./auth-context"
import {
  PASSKEY_OFFER_PATH,
  isPasskeyOfferPath,
  pendingPasskeyOfferNavigation,
} from "./passkey/passkey-offer"
import { getValidReturnTo } from "./return-to"
import {
  FORGOT_PASSWORD_PATH,
  pendingSignOutToPasswordReset,
} from "./sign-out-to-reset"

/**
 * Full-screen loading state shown while the session is being established, and
 * while the sign-in page hands a skipped sign-in over to the set-up page.
 */
export function FullScreenLoader() {
  return (
    <div className="flex min-h-svh items-center justify-center">
      <Spinner className="size-6 text-muted-foreground" />
    </div>
  )
}

/**
 * Route guard for authenticated areas. Redirects unauthenticated users to the
 * login page, preserving the attempted location for post-login return.
 */
export function RequireAuth() {
  const { status } = useAuth()
  const location = useLocation()

  if (status === "loading") return <FullScreenLoader />

  if (status === "unauthenticated") {
    // A sign-out on its way to the reset form (the forced password change):
    // this guard takes the person there, with the address, in router state.
    const reset = pendingSignOutToPasswordReset()
    if (reset) {
      return (
        <Navigate
          to={FORGOT_PASSWORD_PATH}
          replace
          state={reset.email ? { email: reset.email } : undefined}
        />
      )
    }
    return <Navigate to="/login" replace state={{ from: location }} />
  }

  return <Outlet />
}

/** Inverse guard: keeps already-authenticated users out of auth pages. */
export function RequireAnonymous() {
  const { status } = useAuth()
  const location = useLocation()

  if (status === "loading") return <FullScreenLoader />
  if (status === "authenticated") {
    // A pending authorize request outranks the guard, and the page must be
    // SHOWN rather than resumed. Being authenticated here is not the same as
    // holding a valid IdP session — the two have separate lifetimes — and the
    // authorize endpoint only bounced the browser back because it found no
    // usable one. Redirecting to the pending request would therefore be sent
    // straight back here, forever; rendering the form lets the interactive
    // sign-in mint the session that ends the flow. The same is true of a
    // step-up demand, where re-authenticating is the entire point.
    if (getValidReturnTo(location.search)) return <Outlet />

    // The page's completion is on its way to the offer to add a passkey (OI-280 PR B), a lazy
    // route whose navigation is still loading: this guard follows it, or its own navigation
    // below would replace it and the offer would never show. The spinner is for that wait: the
    // page under the navigation stays on screen until the chunk arrives (REVIEW 160 F11).
    const offer = pendingPasskeyOfferNavigation()
    if (offer) {
      return (
        <>
          <Navigate to={PASSKEY_OFFER_PATH} replace state={offer.state} />
          <FullScreenLoader />
        </>
      )
    }
    // Honor the post-login return target; this guard races the login page's
    // own navigate(from) once the session flips to authenticated, so both
    // must agree on the destination (including the query string and the fragment).
    const state = location.state as {
      from?: { pathname?: string; search?: string; hash?: string }
    } | null
    const from = state?.from?.pathname
    const to =
      from && !isPasskeyOfferPath(from)
        ? from + (state?.from?.search ?? "") + (state?.from?.hash ?? "")
        : "/"
    return <Navigate to={to} replace />
  }

  return <Outlet />
}

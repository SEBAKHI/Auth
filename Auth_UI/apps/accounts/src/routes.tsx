import { createBrowserRouter } from "react-router-dom"

import { RequireAnonymous, RequireAuth } from "@authsystem/auth/require-auth"
import { RequireMfaSatisfied } from "@authsystem/auth/require-mfa-satisfied"
import { crumb } from "@authsystem/ui/crumbs"
import { NotFoundPage } from "@authsystem/ui/error-pages/not-found"
import { RouteErrorBoundary } from "@authsystem/ui/error-pages/route-error"
import { lazyRoute, RouteFallback } from "@authsystem/ui/lazy-route"

import { AccountsLoginPage } from "./pages/auth/login"

/**
 * Every page except the login screen is loaded on demand, the shell included.
 *
 * The app previously imported all of them statically, so signing in downloaded the
 * organization pages, the deletion wizard and the seven-language privacy policy
 * before rendering a single field. Login stays eager because it is the first thing
 * most visitors see.
 */
export const router = createBrowserRouter([
  {
    // Pathless root purely to own the hydrate fallback, so a cold load of any lazy
    // route shows a spinner instead of nothing. Matching is unaffected.
    HydrateFallback: RouteFallback,
    // Every descendant bubbles its errors here. Without it a chunk that a deploy
    // removed took the whole tab blank, silently.
    errorElement: <RouteErrorBoundary />,
    children: [
  {
    element: <RequireAnonymous />,
    children: [
      { path: "/login", element: <AccountsLoginPage /> },
      {
        path: "/register",
        lazy: lazyRoute(() => import("./pages/auth/register"), (m) => m.RegisterPage),
      },
      {
        path: "/register/verify",
        lazy: lazyRoute(
          () => import("./pages/auth/register-verify"),
          (m) => m.RegisterVerifyPage
        ),
      },
      {
        path: "/forgot-password",
        lazy: lazyRoute(
          () => import("@authsystem/auth/pages/forgot-password"),
          (m) => m.ForgotPasswordPage
        ),
      },
      // Public no-login deletion wizard (compliance surface).
      {
        path: "/delete-account",
        lazy: lazyRoute(
          () => import("./pages/delete-account"),
          (m) => m.DeleteAccountPage
        ),
      },
    ],
  },
  {
    element: <RequireAuth />,
    children: [
      {
        // A platform administrator whose session has not proved a second factor
        // (S08). Outside the guard below: it is where that guard sends them.
        path: "/two-factor/required",
        lazy: lazyRoute(
          () => import("@authsystem/auth/pages/two-factor-required"),
          (m) => m.TwoFactorRequiredPage
        ),
      },
      {
        // The offer to add a passkey after a sign-in (OI-280 PR B), which the
        // completion rule opens once nothing else claims the sign-in. Beside the
        // set-up page, outside the guard below, and lazy: the sign-in page carries
        // none of it.
        path: "/passkey/offer",
        lazy: lazyRoute(
          () => import("@authsystem/auth/pages/passkey-offer"),
          (m) => m.PasskeyOfferPage
        ),
      },
      {
        // While the server withholds a platform administrator's authority for a
        // missing second factor, every page but the profile sends them to
        // /two-factor/required (S08). Not re-indented below, to keep the diff to
        // the guard itself.
        element: <RequireMfaSatisfied />,
        children: [
      {
        // Lazy for the same reason as the console's: the shell is the signed-in
        // interface, and the sign-in screen should not carry it.
        lazy: lazyRoute(
          () => import("./components/account-shell"),
          (m) => m.AccountShell
        ),
        children: [
          {
            // Home (UI batch item 12): the applications this person can open.
            // The landing page of the app, so signing in arrives here.
            index: true,
            lazy: lazyRoute(
              () => import("@authsystem/account/pages/home/my-applications-page"),
              (m) => m.MyApplicationsPage
            ),
            handle: crumb("home", "/"),
          },
          {
            path: "profile",
            lazy: lazyRoute(
              () => import("@authsystem/account/pages/profile/profile-page"),
              (m) => () => <m.ProfilePage showDangerZone />
            ),
            // Reachable while a second factor is still to be proved: enrolment
            // and the security tab live here.
            handle: { ...crumb("profile", "/profile"), mfaExempt: true },
          },
          {
            path: "organizations",
            lazy: lazyRoute(
              () => import("@authsystem/account/pages/organizations/organizations-page"),
              (m) => m.OrganizationsPage
            ),
            handle: crumb("organizations", "/organizations"),
          },
          {
            path: "organizations/:id",
            lazy: lazyRoute(
              () =>
                import(
                  "@authsystem/account/pages/organizations/organization-detail-page"
                ),
              (m) => m.OrganizationDetailPage
            ),
            handle: crumb("organizations", "/organizations", true),
          },
        ],
      },
        ],
      },
    ],
  },
  // The former third sign-up screen (OI-215): its fields are now asked on the
  // code screen once the code matched, so a link or a reload here goes back to
  // the code, the pending authorize request with it.
  {
    path: "/register/complete",
    lazy: lazyRoute(
      () => import("./pages/auth/register-verify"),
      (m) => m.RegisterCompleteRedirect
    ),
  },
  // Top-level on purpose: the authorize endpoint sends a user here who holds a
  // single sign-on session, which this app's own guards cannot see (the two
  // sessions are separate). The page guards itself: its calls authenticate
  // with the SSO cookie, and a lost session goes to /login with the same
  // returnTo. Not /organizations/new, which organizations/:id would match.
  {
    path: "/create-organization",
    lazy: lazyRoute(
      () => import("./pages/create-organization"),
      (m) => m.CreateOrganizationPage
    ),
  },
  // Top-level for the same reason (OI-293 P5): authorize sends here a person who
  // holds a single sign-on session, before an application that acts for its users
  // in other applications gets its first code for this program. The page guards
  // itself the same way, and a lost session goes to /login with the same request.
  {
    path: "/delegation-consent",
    lazy: lazyRoute(
      () => import("./pages/delegation-consent"),
      (m) => m.DelegationConsentPage
    ),
  },
  // Top-level on purpose: the user holds a 2FA challenge but no tokens yet,
  // so the page belongs under neither RequireAnonymous nor RequireAuth.
  {
    path: "/two-factor",
    lazy: lazyRoute(
      () => import("./pages/auth/two-factor"),
      (m) => m.AccountsTwoFactorPage
    ),
  },
  // Top-level on purpose: a sign-in whose account owes a new password has no
  // session until it is chosen here (OI-318), so the page belongs under neither
  // RequireAnonymous nor RequireAuth.
  {
    path: "/force-password-change",
    lazy: lazyRoute(
      () => import("@authsystem/auth/pages/force-password-change"),
      (m) => m.ForcePasswordChangePage
    ),
  },
  // Top-level on purpose: reached right after registration (no session yet) and
  // from the login page for an unconfirmed email; verifying signs the user in,
  // so it belongs under neither RequireAnonymous nor RequireAuth.
  {
    path: "/verify-email",
    lazy: lazyRoute(
      () => import("@authsystem/auth/pages/verify-email-page"),
      (m) => m.VerifyEmailPage
    ),
  },
  // Top-level on purpose: the page serves both anonymous invitees (register /
  // sign-in-to-accept) and already-authenticated users (one-click accept), so
  // it must live under neither RequireAnonymous nor RequireAuth.
  {
    path: "/accept-invitation",
    lazy: lazyRoute(
      () => import("@authsystem/auth/pages/accept-invitation"),
      (m) => m.AcceptInvitationPage
    ),
  },
  // Top-level on purpose: the link is emailed, and the person who opens it may
  // already be signed in here - a Google-created account following the "set a
  // password" card from Profile > Security is exactly that case. Under
  // RequireAnonymous they were redirected to "/" and the token in the query
  // string was swallowed without a word, which reads as a broken email link.
  // With no token the page renders its own invalid-link state, so exposing it
  // to a signed-in visitor leaks nothing.
  {
    path: "/reset-password",
    lazy: lazyRoute(
      () => import("@authsystem/auth/pages/reset-password"),
      (m) => m.ResetPasswordPage
    ),
  },
  // Top-level on purpose: the user arrives unauthenticated but recovering
  // signs them in, so it belongs under neither RequireAnonymous nor RequireAuth.
  {
    path: "/account-recovery",
    lazy: lazyRoute(
      () => import("./pages/account-recovery"),
      (m) => m.AccountRecoveryPage
    ),
  },
  // Top-level on purpose: shown right after the session is revoked by a
  // deletion request; it must render while fully signed out.
  {
    path: "/deletion-scheduled",
    lazy: lazyRoute(
      () => import("./pages/deletion-scheduled"),
      (m) => m.DeletionScheduledPage
    ),
  },
  // Both top-level and unguarded for the same reason as the route above, and
  // one more: they are reached mid-logout, when the local token state may not
  // have caught up yet and RequireAnonymous would bounce an apparently
  // still-authenticated visitor away from the page confirming their exit.
  {
    path: "/logout",
    lazy: lazyRoute(
      () => import("./pages/logout"),
      (m) => m.LogoutConfirmPage
    ),
  },
  {
    path: "/signed-out",
    lazy: lazyRoute(
      () => import("./pages/signed-out"),
      (m) => m.SignedOutPage
    ),
  },
  // Top-level and unguarded for the same reason: where a pending sign-in
  // request ends when its handle can no longer be resumed (OI-145). It renders
  // whether or not this app has a session, and resumes nothing.
  {
    path: "/sign-in-expired",
    lazy: lazyRoute(
      () => import("./pages/sign-in-expired"),
      (m) => m.SignInExpiredPage
    ),
  },
  // No /privacy route. Publishing writes complete HTML to the persistent IIS
  // virtual directory, so the notice survives frontend deploys and API outages
  // and needs no script to be readable. Links to it are plain anchors built
  // with privacyPolicyUrl(); IIS serves the path on the Accounts origin.
  { path: "*", element: <NotFoundPage /> },
    ],
  },
])

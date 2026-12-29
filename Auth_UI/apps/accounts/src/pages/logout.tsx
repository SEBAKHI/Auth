import * as React from "react"
import { useTranslation } from "react-i18next"
import { Link, useSearchParams } from "react-router-dom"

import { endBrowserSignIn } from "@authsystem/api/client"
import { API_BASE_URL } from "@authsystem/api/env"
import {
  SIGN_OUT_ANSWER_AWAITED_MS,
  SIGN_OUT_RETRY_MS,
} from "@authsystem/api/tab-sync"
import { signOutSignal } from "@authsystem/api/token-store"
import { useAuth } from "@authsystem/auth/auth-context"
import { useFlowBranding } from "@authsystem/auth/flow-branding"
import { useReloadOnRestore } from "@authsystem/auth/reload-on-restore"
import { AuthLayout } from "@authsystem/ui/auth-layout"
import { Button } from "@authsystem/ui/button"
import { Spinner } from "@authsystem/ui/spinner"

/** A sign-out under way, from the click on. */
interface SignOut {
  /** Aborted when somebody signs in here, in this tab or another. */
  over: AbortSignal
  /** This app's own sign-out, once it is over, whatever the answer. False only when it threw here. */
  ownSession: Promise<boolean>
}

/**
 * Asks whether to end the single sign-on session, after a relying party sent
 * the browser here, and stays until the server has confirmed that it ended.
 *
 * The confirmation is not politeness. Ending the session on the incoming GET
 * would mean any page anywhere could sign our users out by putting that URL in
 * an image tag, and we cannot tell a real relying party from that page: the
 * proof would be an `id_token_hint`, and this provider issues no id tokens. So
 * the person holding the browser decides.
 *
 * The application's name and logo come from the public-branding endpoint keyed
 * by client_id — never from the URL, which anyone can write. With them come its
 * appearance and its design, from the one hook every such page reads.
 *
 * When the application registered where to come back to after signing out
 * (`post_logout_redirect_uri`), the URL names that address by its hash, in
 * `plr`, and never carries it: a web application firewall may refuse a page
 * whose query holds a whole address. Only once the server has confirmed the
 * session ended does the browser go back, through the end-session endpoint,
 * which resolves the hash against the application's own list; without such an
 * address it goes to the signed-out page. Cancel never goes back.
 *
 * Until that confirmation neither the application nor the person is told that the
 * session ended (OI-184): the page says that the sign-out is not finished, asks
 * again by itself and at the button, and leaves when it is done.
 *
 * If the confirmation answered 204 but ended nothing, the server sends the
 * browser back here WITHOUT the hash, so the next confirmation ends on the
 * signed-out page instead of going round again. That rule is the server's; the
 * page keeps no memory of earlier sign-outs.
 */
export function LogoutConfirmPage() {
  const { t } = useTranslation()
  const [params] = useSearchParams()
  const clientId = params.get("client_id")
  const state = params.get("state")
  const returnHash = readReturnHash(params)
  const { layout } = useFlowBranding({ clientId })
  const { status, logout } = useAuth()
  const [signOut, setSignOut] = React.useState<SignOut | null>(null)
  const [asking, setAsking] = React.useState(false)
  const [unfinished, setUnfinished] = React.useState(false)
  // How many requests ended without the confirmation. Counted, not flagged: the
  // next one is due after each of them, also when it failed too soon to be drawn.
  const [refusals, setRefusals] = React.useState(0)
  useReloadOnRestore()

  const appName = layout.appName

  /** Asks the server to end the SSO session, and leaves once it has confirmed it. */
  const ask = React.useCallback(
    async ({ over, ownSession }: SignOut) => {
      setAsking(true)
      const timer = window.setTimeout(
        () => setUnfinished(true),
        SIGN_OUT_ANSWER_AWAITED_MS
      )
      const ended = await endBrowserSignIn(over)
      window.clearTimeout(timer)
      if (over.aborted) return
      if (!ended) {
        setUnfinished(true)
        setAsking(false)
        setRefusals((count) => count + 1)
        return
      }

      // Back to the application only on the server's word that the session
      // ended. The end-session endpoint checks that again before it redirects.
      // Only then is the answer to this app's own sign-out waited for: a request
      // still on its way may go with the page, and the signed-out page, of this same
      // app, finishes it (completePendingLogout) where the application would not.
      const returnUrl =
        clientId && returnHash && (await ownSession)
          ? endSessionReturnUrl(clientId, state, returnHash)
          : null
      if (over.aborted) return
      window.location.assign(returnUrl ?? signedOutPath(clientId, state))
    },
    [clientId, state, returnHash]
  )

  const confirm = () => {
    const over = signOutSignal()
    // First this account app's OWN session, whenever there is one: it is over in
    // this browser at the click, whatever comes of the requests. Ending only the
    // SSO session would leave the visitor signed in right here while being told
    // they had been signed out — and would bounce them off /login on the next
    // screen, straight back into the profile they just left.
    const ownSession =
      status === "unauthenticated"
        ? Promise.resolve(true)
        : logout({ untilAnswered: true }).then(
            () => true,
            (error: unknown) => {
              console.error("[auth] sign-out failed", error)
              return false
            }
          )

    // In the same step as the click, and waiting for neither: closing the page
    // right after does not stop it.
    const begun = { over, ownSession }
    setSignOut(begun)
    void ask(begun)
  }

  // Asked again while the page is open, one request at a time.
  React.useEffect(() => {
    if (!signOut || asking || refusals === 0) return
    const timer = window.setTimeout(() => void ask(signOut), SIGN_OUT_RETRY_MS)
    return () => window.clearTimeout(timer)
  }, [signOut, asking, refusals, ask])

  // Somebody signed in here since: their session is not the one to end. The page
  // starts again, and asks the question about the session that is there now.
  React.useEffect(() => {
    if (!signOut) return
    const again = () => window.location.reload()
    signOut.over.addEventListener("abort", again)
    return () => signOut.over.removeEventListener("abort", again)
  }, [signOut])

  return (
    <AuthLayout
      title={
        unfinished
          ? t("auth.signOutUnfinishedTitle")
          : appName
            ? t("auth.signOutTitle", { name: appName })
            : t("auth.signOutTitleNoApp")
      }
      {...layout}
    >
      <div className="flex flex-col gap-4">
        {/* A title that changes is not read aloud: this says it all by itself. */}
        <p aria-live="polite" className="text-sm text-muted-foreground">
          {unfinished ? t("auth.signOutUnfinishedBody") : t("auth.signOutBody")}
        </p>
        {signOut && unfinished ? (
          <Button
            onClick={() => void ask(signOut)}
            disabled={asking}
            className="w-full"
          >
            {/* Hidden, or it would be announced at every turn. */}
            {asking ? <Spinner data-icon="inline-start" aria-hidden /> : null}
            {t("errors.feedback.retry")}
          </Button>
        ) : (
          <>
            <Button
              onClick={confirm}
              disabled={signOut !== null}
              className="w-full"
            >
              {signOut ? <Spinner /> : t("auth.signOutConfirm")}
            </Button>
            {signOut ? (
              <Button variant="outline" disabled className="w-full">
                {t("auth.signOutCancel")}
              </Button>
            ) : (
              <Button asChild variant="outline" className="w-full">
                <Link to="/profile">{t("auth.signOutCancel")}</Link>
              </Button>
            )}
          </>
        )}
      </div>
    </AuthLayout>
  )
}

/**
 * The internal parameter the end-session endpoint names a registered return
 * address by (`PostLogoutReturnHash.Parameter` on the server).
 */
const RETURN_HASH_PARAM = "plr"

/** The lowercase hex SHA-256 the server writes, and nothing else. */
const RETURN_HASH_RE = /^[0-9a-f]{64}$/

function readReturnHash(params: URLSearchParams): string | null {
  const value = params.get(RETURN_HASH_PARAM)
  return value && RETURN_HASH_RE.test(value) ? value : null
}

function signedOutPath(clientId: string | null, state: string | null): string {
  const query = new URLSearchParams()
  if (clientId) query.set("client_id", clientId)
  if (state) query.set("state", state)

  const search = query.toString()
  return search ? `/signed-out?${search}` : "/signed-out"
}

/**
 * The end-session endpoint again, now with no session left: it sends the
 * browser to the address registered for `clientId` whose hash this is, with
 * `state`. The address itself is never on this side.
 */
function endSessionReturnUrl(
  clientId: string,
  state: string | null,
  returnHash: string
): string {
  const query = new URLSearchParams({ client_id: clientId })
  if (state) query.set("state", state)
  query.set(RETURN_HASH_PARAM, returnHash)
  return `${API_BASE_URL}/api/v1/auth/end-session?${query.toString()}`
}

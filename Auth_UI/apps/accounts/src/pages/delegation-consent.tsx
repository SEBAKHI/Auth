import { useQuery } from "@tanstack/react-query"
import * as React from "react"
import { useTranslation } from "react-i18next"
import { Link, Navigate, useLocation, useNavigate } from "react-router-dom"
import { toast } from "sonner"

import { api } from "@authsystem/api/client"
import {
  getErrorFeedback,
  getErrorMessage,
  getErrorStatus,
} from "@authsystem/api/errors"
import { unwrap } from "@authsystem/api/helpers"
import { useFlowBranding } from "@authsystem/auth/flow-branding"
import { useReloadOnRestore } from "@authsystem/auth/reload-on-restore"
import {
  getReturnToClientId,
  getReturnToHandle,
  getValidReturnTo,
  withConsentRefused,
} from "@authsystem/auth/return-to"
import { Alert, AlertDescription } from "@authsystem/ui/alert"
import { AuthLayout } from "@authsystem/ui/auth-layout"
import { Button } from "@authsystem/ui/button"
import { Skeleton } from "@authsystem/ui/skeleton"
import { Spinner } from "@authsystem/ui/spinner"

import { signInPath } from "./create-organization-flow"

/**
 * The consent page (OI-293 P5, owner decision Q4 (a)). An application that acts for its users in
 * other applications (it holds a delegation key) sent the person here through authorize, before
 * the first code for this program: the page names the program by the origin of its registered
 * redirect URI, says it will act in the person's name with all their permissions in the listed
 * applications, and asks. Allow keeps the agreement and resumes the request; No resumes it with
 * `deny_consent=true`, and the program receives `access_denied`.
 *
 * Top-level and self-guarded, like the organization step: both calls authenticate with the single
 * sign-on cookie (never this app's bearer) and name the stored request, whatever the handle
 * switch says, since authorize always stores it for this page. A 401 (no session, a request that
 * is no longer live, a sign-in too old for a request that demanded one) signs in again for the
 * same request, which then comes back to authorize and is decided again. Back reloads the page
 * rather than reviving it, so the server decides that too.
 *
 * Never framed: the accounts site refuses framing on every page that has no policy of its own, and
 * this page has none.
 */
export function DelegationConsentPage() {
  useReloadOnRestore()
  const { search } = useLocation()
  const returnTo = React.useMemo(() => getValidReturnTo(search), [search])
  const clientId = getReturnToClientId(returnTo)
  const authRequest = getReturnToHandle(returnTo)
  const refuseUrl = returnTo ? withConsentRefused(returnTo) : null

  if (!returnTo || !clientId || !authRequest || !refuseUrl) return <NothingWaiting />

  return (
    <Consent
      returnTo={returnTo}
      clientId={clientId}
      authRequest={authRequest}
      refuseUrl={refuseUrl}
    />
  )
}

/**
 * Reached without a stored sign-in request: no program is waiting for an answer, so nothing is
 * asked, and the page points at the person's account instead.
 */
function NothingWaiting() {
  const { t } = useTranslation()

  return (
    <AuthLayout title={t("auth.delegationConsentTitle")}>
      <div className="flex flex-col gap-4">
        <p className="text-sm text-muted-foreground">
          {t("auth.delegationConsentNoReturn")}
        </p>
        <Button asChild className="w-full">
          <Link to="/">{t("auth.delegationConsentGoToAccount")}</Link>
        </Button>
      </div>
    </AuthLayout>
  )
}

function Consent({
  returnTo,
  clientId,
  authRequest,
  refuseUrl,
}: {
  returnTo: string
  clientId: string
  authRequest: string
  refuseUrl: string
}) {
  const { t } = useTranslation()
  const navigate = useNavigate()
  // A step of the application's flow: its header, appearance, panel design and trust marker
  // come from the one hook every such screen reads.
  const { layout } = useFlowBranding({ returnTo })

  // A latch, not the pending flag: the flag reaches the buttons a frame after the click, and a
  // second click inside that frame would post or navigate again.
  const answering = React.useRef(false)
  const [pending, setPending] = React.useState<"allow" | "deny" | null>(null)

  const stateQuery = useQuery({
    queryKey: ["delegation-consent", clientId, authRequest],
    queryFn: () =>
      unwrap(
        api.GET("/api/v1/Auth/delegation-consent", {
          params: { query: { clientId, authRequest } },
        })
      ),
    retry: false,
  })

  const allow = async () => {
    if (answering.current) return
    answering.current = true
    setPending("allow")
    try {
      await unwrap(
        api.POST("/api/v1/Auth/delegation-consent", {
          body: { clientId, authRequest },
        })
      )
      // A full navigation, not a router one: the resume endpoint is on the API origin and needs
      // the single sign-on cookie to ride along.
      window.location.assign(returnTo)
    } catch (error) {
      answering.current = false
      setPending(null)
      if (getErrorStatus(error) === 401) {
        navigate(signInPath(returnTo), { replace: true })
        return
      }
      toast.error(getErrorMessage(error))
      void stateQuery.refetch()
    }
  }

  // Nothing is written: the request ends at the consent step and the program is told no.
  const refuse = () => {
    if (answering.current) return
    answering.current = true
    setPending("deny")
    window.location.assign(refuseUrl)
  }

  if (stateQuery.isError && getErrorStatus(stateQuery.error) === 401) {
    return <Navigate replace to={signInPath(returnTo)} />
  }

  const state = stateQuery.data
  const applications = state?.applications ?? []

  const refuseButton = (
    <Button
      variant="outline"
      className="w-full"
      disabled={pending !== null}
      onClick={refuse}
    >
      {pending === "deny" ? <Spinner data-icon="inline-start" /> : null}
      {t("auth.delegationConsentDeny")}
    </Button>
  )

  return (
    <AuthLayout title={t("auth.delegationConsentTitle")} {...layout} continueTo={null}>
      <div className="flex flex-col gap-6">
        {stateQuery.isPending ? (
          <Skeleton className="h-40 w-full" />
        ) : stateQuery.isError || !state ? (
          // Broken, or refused by policy: say which, offer to ask again (a passing failure, such as
          // a dropped connection, needs no reload by hand), and keep the way back to the program.
          <>
            <Alert variant="destructive">
              <AlertDescription>
                {getErrorFeedback(stateQuery.error).description}
              </AlertDescription>
            </Alert>
            <div className="flex flex-col gap-2">
              <Button
                className="w-full"
                disabled={pending !== null || stateQuery.isFetching}
                onClick={() => void stateQuery.refetch()}
              >
                {stateQuery.isFetching ? <Spinner data-icon="inline-start" /> : null}
                {t("common.retry")}
              </Button>
              {refuseButton}
            </div>
          </>
        ) : (
          <>
            <p className="text-sm text-muted-foreground">
              {t("auth.delegationConsentSignedInAs", { email: state.email })}
            </p>
            <div className="flex flex-col gap-2">
              <p className="text-sm">
                {t("auth.delegationConsentIntro", { app: state.applicationName })}
              </p>
              {/* The program, by the address only the platform administrator registers. Its own
                  paragraph, aligned with the page, and the address isolated (<bdi>) rather than
                  given a direction: an address ending in a neutral ("http://[::1]") keeps its
                  last character in place in a right-to-left page. */}
              <p className="text-sm font-medium break-all" data-testid="program-origin">
                <bdi>{state.programOrigin}</bdi>
              </p>
            </div>
            <div className="flex flex-col gap-2">
              <p className="text-sm">
                {applications.length > 0
                  ? t("auth.delegationConsentApplications")
                  : t("auth.delegationConsentNoApplications")}
              </p>
              {applications.length > 0 ? (
                <ul className="flex list-disc flex-col gap-1 ps-5 text-sm">
                  {applications.map((application) => (
                    <li key={application.code}>{application.name}</li>
                  ))}
                </ul>
              ) : null}
            </div>
            <Alert>
              <AlertDescription className="flex flex-col gap-2">
                <span>{t("auth.delegationConsentAskFirst")}</span>
                <span>{t("auth.delegationConsentLater")}</span>
              </AlertDescription>
            </Alert>
            <div className="flex flex-col gap-2">
              <Button
                className="w-full"
                disabled={pending !== null}
                onClick={() => void allow()}
              >
                {pending === "allow" ? (
                  <>
                    <Spinner data-icon="inline-start" />
                    {t("auth.delegationConsentAllowing")}
                  </>
                ) : (
                  t("auth.delegationConsentAllow")
                )}
              </Button>
              {refuseButton}
            </div>
          </>
        )}
      </div>
    </AuthLayout>
  )
}

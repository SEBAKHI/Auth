import * as React from "react"
import { useTranslation } from "react-i18next"

import { needsRecentProof } from "@authsystem/api/errors"

import { useAuth } from "./auth-context"
import type { ReauthenticateDialog } from "./reauthenticate-dialog"
import { RecentProofContext, type WithRecentProof } from "./recent-proof"

/**
 * One window for a whole app, so a screen says only which request may need it. What is
 * refused was refused before anything was done, which is why sending it again is safe.
 *
 * Several requests refused together share one window and one answer. The window is fetched
 * when it is first needed; if it cannot be, the request fails with the refusal it met.
 */
export function RecentProofProvider({
  children,
}: {
  children: React.ReactNode
}) {
  const { t } = useTranslation()
  const { status } = useAuth()
  const [asking, setAsking] = React.useState<{
    Dialog: typeof ReauthenticateDialog
    answer: (proved: boolean) => void
  } | null>(null)
  const waiting = React.useRef<Promise<boolean> | null>(null)

  // The window is drawn above the routes, so the sign-in page does not take its place: a session
  // that ends, by the window's own "Sign in again" too, ends the question with it.
  React.useEffect(() => {
    if (status === "unauthenticated") asking?.answer(false)
  }, [status, asking])

  const withRecentProof = React.useCallback<WithRecentProof>(async (send) => {
    const prove = async (): Promise<boolean> => {
      const { ReauthenticateDialog: Dialog } =
        await import("./reauthenticate-dialog")
      return new Promise((resolve) =>
        setAsking({
          Dialog,
          answer: (proved) => {
            setAsking(null)
            resolve(proved)
          },
        })
      )
    }

    try {
      return await send()
    } catch (error) {
      if (!needsRecentProof(error)) throw error
      waiting.current ??= prove()
        .catch(() => false)
        .finally(() => {
          waiting.current = null
        })
      if (!(await waiting.current)) throw error
    }
    return send()
  }, [])

  return (
    <RecentProofContext value={withRecentProof}>
      {children}
      {asking ? (
        <asking.Dialog
          open
          signInAgainBody={t("auth.reauthenticateActBody")}
          onProved={() => asking.answer(true)}
          onOpenChange={(open) => {
            // The window closes first and hands the proof over right after, in the same
            // turn: a close is an answer only when no proof followed it.
            if (!open) queueMicrotask(() => asking.answer(false))
          }}
        />
      ) : null}
    </RecentProofContext>
  )
}

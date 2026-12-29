import { CloudOff, RefreshCw } from "lucide-react"
import * as React from "react"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"

import { getErrorFeedback } from "@authsystem/api/errors"
import { Button } from "@authsystem/ui/button"
import {
  Empty,
  EmptyContent,
  EmptyDescription,
  EmptyHeader,
  EmptyMedia,
  EmptyTitle,
} from "@authsystem/ui/empty"
import { Spinner } from "@authsystem/ui/spinner"

import { useAuth } from "./auth-context"

/**
 * Shown by RequireAuth in place of the page that was asked for, while a session
 * is held and its account cannot be read (S14). The address stays, so "Try
 * again" opens that page. It never asks by itself. Kept in the entry file: a
 * piece loaded on demand would have to come from the server that is not
 * answering.
 */
export function SessionUnavailable() {
  const { t } = useTranslation()
  const { accountFailure, refreshUser, logout } = useAuth()
  const [pending, setPending] = React.useState<"retry" | "signOut" | null>(null)
  const { description, actionLabel } = getErrorFeedback(accountFailure)

  // The screen itself says the first failure. One that follows looks the same,
  // so it is said aloud, and seen, as news.
  const said = React.useRef(accountFailure)
  React.useEffect(() => {
    if (accountFailure === said.current) return
    said.current = accountFailure
    toast.error(getErrorFeedback(accountFailure).description)
  }, [accountFailure])

  const run = async (kind: "retry" | "signOut", act: () => Promise<void>) => {
    setPending(kind)
    try {
      await act()
    } finally {
      setPending(null)
    }
  }

  return (
    <main className="flex min-h-svh">
      <Empty>
        <EmptyHeader>
          <EmptyMedia variant="icon">
            <CloudOff />
          </EmptyMedia>
          <EmptyTitle role="heading" aria-level={1}>
            {t("auth.accountUnavailableTitle")}
          </EmptyTitle>
          <EmptyDescription role="alert">{description}</EmptyDescription>
        </EmptyHeader>
        <EmptyContent>
          <Button
            disabled={pending !== null}
            onClick={() => void run("retry", refreshUser)}
          >
            {pending === "retry" ? (
              <Spinner data-icon="inline-start" />
            ) : (
              <RefreshCw data-icon="inline-start" />
            )}
            {actionLabel}
          </Button>
          <Button
            variant="outline"
            disabled={pending !== null}
            onClick={() => void run("signOut", logout)}
          >
            {pending === "signOut" ? (
              <Spinner data-icon="inline-start" />
            ) : null}
            {t("common.signOut")}
          </Button>
        </EmptyContent>
      </Empty>
    </main>
  )
}

import * as React from "react"
import { useTranslation } from "react-i18next"

import { ApplicationTiles } from "@authsystem/ui/common/application-tiles"
import { useMyApplications } from "@authsystem/ui/common/my-applications"
import { PageHeader } from "@authsystem/ui/common/page-header"

import { PasskeySuggestionCard } from "./passkey-suggestion-card"

/**
 * Home (UI batch item 12): the applications the signed-in person can open, as
 * large tiles with the name under the logo. Mounted at `/` in the accounts app
 * and as "My applications" in the console.
 *
 * The server lists only applications the sign-in gate admits this person to and
 * that offer a way in (owner decision D9), each with its launch address. The
 * tiles, and the rule that drops a row whose address is not an https web
 * address, are the ones the header's grid button opens (`ApplicationTiles`).
 *
 * Under them, for an account with no passkey, the suggestion to add one (OI-357): the applications
 * are what the page is for, and a card that arrives late above them would move them.
 */
export function MyApplicationsPage() {
  const { t } = useTranslation()
  const state = useMyApplications()
  const headerRef = React.useRef<HTMLDivElement>(null)
  const focusHeader = React.useCallback(() => headerRef.current?.focus(), [])

  return (
    <div className="flex flex-col gap-6">
      {/* Takes the focus when the card that had it is gone. */}
      <div ref={headerRef} tabIndex={-1} role="group" aria-label={t("myApplications.title")}>
        <PageHeader
          title={t("myApplications.title")}
          description={t("myApplications.description")}
        />
      </div>
      <ApplicationTiles state={state} label={t("myApplications.title")} />
      <PasskeySuggestionCard onGone={focusHeader} />
    </div>
  )
}

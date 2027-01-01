import { useQuery, useQueryClient } from "@tanstack/react-query"
import { KeyRound } from "lucide-react"
import * as React from "react"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"

import { api } from "@authsystem/api/client"
import { unwrap } from "@authsystem/api/helpers"
import { usePasskeyAddition } from "@authsystem/auth/passkey/add-passkey"
import {
  mayAddFirstPasskey,
  useDeviceCanMakePasskey,
} from "@authsystem/auth/passkey/first-passkey"
import {
  declinePasskeyOffer,
  notePasskeysOff,
  passkeyOfferDeclined,
  usePasskeysAnsweredOff,
} from "@authsystem/auth/passkey/passkey-offer"
import { PasskeyOnlyNotice } from "@authsystem/auth/passkey/passkey-only-notice"
import { Alert, AlertDescription } from "@authsystem/ui/alert"
import { useSignInOptions } from "@authsystem/ui/branding"
import { Button } from "@authsystem/ui/button"
import {
  Card,
  CardContent,
  CardDescription,
  CardFooter,
  CardHeader,
  CardTitle,
} from "@authsystem/ui/card"
import { Spinner } from "@authsystem/ui/spinner"

/**
 * Suggests a first passkey from inside the account (OI-357): an account's first sign-in is
 * followed by no offer, so the suggestion waits here, in the offer's own words. It asks what the
 * offer's page asks, the cheap questions first, and shows nothing while one is unknown, failed or
 * answered no: the page is then what it was, with no request more.
 *
 * Once «Add» was pressed the card stays until the passkey is added or the page is left: the
 * account read again meanwhile never takes away a dialog or a sentence the person is using.
 * «Don't ask again on this device» is the offer's own flag: pressed on either, neither comes back.
 */
export function PasskeySuggestionCard({
  onGone,
}: {
  /** The card went, added or declined, and the focus with it: the page gives it a place. */
  onGone: () => void
}) {
  const { t } = useTranslation()
  const queryClient = useQueryClient()
  const addButtonRef = React.useRef<HTMLButtonElement>(null)
  const [declined] = React.useState(passkeyOfferDeclined)
  const [adding, setAdding] = React.useState(false)
  const [gone, setGone] = React.useState(false)
  const [message, setMessage] = React.useState<string | null>(null)

  const passkeysOffered = useSignInOptions()?.passkeySignInOffered === true
  const answeredOff = usePasskeysAnsweredOff()
  const worthAsking = passkeysOffered && !answeredOff && !declined && !gone
  const asks = useDeviceCanMakePasskey(worthAsking) === true && worthAsking
  // The header's menu reads the account under the same key: what it read serves until something
  // invalidates it, and an invalidated answer is not known again before the next one. One this
  // card knew serves while it is read again: a theme chosen in the header must not blink the card.
  const { data: me, isStale, isFetching } = useQuery({
    queryKey: ["me"],
    queryFn: () => unwrap(api.GET("/api/v1/Users/me")),
    enabled: asks,
    staleTime: Infinity,
  })
  const [known, setKnown] = React.useState<typeof me>()
  // A query that does not ask yet calls any answer fresh, an invalidated one too.
  if (asks && !isStale && me !== known) setKnown(me)
  const isKnown = known !== undefined && (!isStale || isFetching)
  const suggested = asks && isKnown && mayAddFirstPasskey(known)

  // After the commit that removed the card, and its dialog with it: an open dialog keeps the focus.
  React.useEffect(() => {
    if (gone) onGone()
  }, [gone, onGone])

  // After the closed window's own focus return.
  const focusAdd = () => window.setTimeout(() => addButtonRef.current?.focus(), 0)
  const addition = usePasskeyAddition({
    passkeyOnly: false,
    onMessage: setMessage,
    onAdded: () => {
      toast.success(t("auth.passkeyOffer.added"))
      setGone(true)
      // Everything read under "me": the account, and the security page's list.
      void queryClient.invalidateQueries({ queryKey: ["me"] })
    },
    onClosed: focusAdd,
    onReauthenticationClosed: focusAdd,
    onUnavailable: notePasskeysOff,
  })

  if (gone || !(suggested || adding)) return null

  return (
    <Card data-testid="passkey-suggestion">
      <CardHeader>
        <CardTitle>{t("auth.passkeyOffer.title")}</CardTitle>
        <CardDescription>{t("auth.passkeyOffer.body")}</CardDescription>
      </CardHeader>
      <CardContent className="flex flex-col gap-3 empty:hidden">
        {message ? (
          <Alert data-testid="passkey-suggestion-message">
            <AlertDescription>{message}</AlertDescription>
          </Alert>
        ) : null}
        <PasskeyOnlyNotice totpEnabled={me?.totpEnabled} role="note" />
      </CardContent>
      <CardFooter className="flex-wrap gap-2">
        <Button
          ref={addButtonRef}
          disabled={addition.starting}
          onClick={() => {
            setAdding(true)
            void addition.begin()
          }}
        >
          {addition.starting ? (
            <Spinner data-icon="inline-start" />
          ) : (
            <KeyRound data-icon="inline-start" />
          )}
          {t("auth.passkeyOffer.add")}
        </Button>
        <Button
          variant="ghost"
          onClick={() => {
            declinePasskeyOffer()
            setGone(true)
          }}
        >
          {t("auth.passkeyOffer.dontAsk")}
        </Button>
      </CardFooter>
      {addition.dialogs}
    </Card>
  )
}

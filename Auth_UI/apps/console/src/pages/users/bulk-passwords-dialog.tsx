import * as React from "react"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"

import { Button } from "@authsystem/ui/button"
import { CopyButton } from "@authsystem/ui/common/copy-button"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@authsystem/ui/dialog"
import {
  Item,
  ItemActions,
  ItemContent,
  ItemDescription,
  ItemGroup,
  ItemTitle,
} from "@authsystem/ui/item"

/**
 * The accounts the manual entry added, each with the password the administrator
 * hands over, shown once: closing the dialog drops the only copy the console
 * kept. "Copy all" gives one line per person, the address and the password
 * separated by a tab, which a spreadsheet splits into two columns.
 */
export function BulkPasswordsDialog({
  accounts,
  onClose,
}: {
  accounts: Array<{ email: string; password: string }>
  onClose: () => void
}) {
  const { t } = useTranslation()
  const all = React.useMemo(
    () => accounts.map(({ email, password }) => `${email}\t${password}`).join("\n"),
    [accounts]
  )
  return (
    // Closing drops the only copy of these passwords, so a stray Escape or click outside does not
    // close it, and there is no corner button: the footer's buttons do.
    <Dialog open>
      <DialogContent
        size="xl"
        showCloseButton={false}
        onInteractOutside={(event) => event.preventDefault()}
        onEscapeKeyDown={(event) => event.preventDefault()}
      >
        <DialogHeader>
          <DialogTitle>{t("users.bulkCreate.passwordsTitle")}</DialogTitle>
          <DialogDescription>
            {t("users.bulkCreate.passwordsDescription")}
          </DialogDescription>
        </DialogHeader>
        {/* Items, not a table: on a phone a table hid the passwords behind a sideways scroll. */}
        <ItemGroup className="gap-2" role="list" aria-label={t("users.bulkCreate.passwordsTitle")}>
          {accounts.map(({ email, password }) => (
            <Item key={email} variant="outline" size="sm" role="listitem">
              <ItemContent className="min-w-0">
                <ItemTitle className="wrap-anywhere">
                  <span dir="auto">{email}</span>
                </ItemTitle>
                <ItemDescription>
                  {/* Read out character by character: a symbol at either end keeps its side. */}
                  <code dir="ltr" className="font-mono text-foreground">
                    {password}
                  </code>
                </ItemDescription>
              </ItemContent>
              <ItemActions>
                <CopyButton
                  value={password}
                  label={t("users.bulkCreate.copyPasswordOf", { email })}
                />
              </ItemActions>
            </Item>
          ))}
        </ItemGroup>
        <DialogFooter>
          <CopyButtonWithText value={all} />
          <Button onClick={onClose}>{t("common.close")}</Button>
        </DialogFooter>
      </DialogContent>
    </Dialog>
  )
}

function CopyButtonWithText({ value }: { value: string }) {
  const { t } = useTranslation()
  const [copied, setCopied] = React.useState(false)
  return (
    <Button
      variant="outline"
      onClick={async () => {
        try {
          await navigator.clipboard.writeText(value)
          setCopied(true)
        } catch {
          setCopied(false)
          toast.error(t("users.bulkCreate.copyAllFailed"))
        }
      }}
    >
      {copied ? t("users.bulkCreate.copiedAll") : t("users.bulkCreate.copyAll")}
    </Button>
  )
}

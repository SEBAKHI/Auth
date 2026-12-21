import { keepPreviousData, useQuery } from "@tanstack/react-query"
import { CircleAlert, Info, X } from "lucide-react"
import * as React from "react"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"

import { api } from "@authsystem/api/client"
import { getErrorMessage } from "@authsystem/api/errors"
import { toNumber, unwrap } from "@authsystem/api/helpers"
import type { Schemas } from "@authsystem/api/types"
import { useAuth } from "@authsystem/auth/auth-context"
import { Alert, AlertDescription, AlertTitle } from "@authsystem/ui/alert"
import { Badge } from "@authsystem/ui/badge"
import { Button } from "@authsystem/ui/button"
import { Checkbox } from "@authsystem/ui/checkbox"
import {
  DatePicker,
  endOfPickedDay,
  monthsFromNow,
} from "@authsystem/ui/common/date-picker"
import { EntityAvatar } from "@authsystem/ui/common/entity-avatar"
import { FilterMenu } from "@authsystem/ui/common/filter-menu"
import { SearchInput } from "@authsystem/ui/common/search-input"
import {
  Dialog,
  DialogContent,
  DialogDescription,
  DialogFooter,
  DialogHeader,
  DialogTitle,
} from "@authsystem/ui/dialog"
import { Field, FieldGroup, FieldLabel } from "@authsystem/ui/field"
import { fullName, userStatusMeta } from "@authsystem/ui/format"
import { useDebouncedValue } from "@authsystem/ui/hooks/use-debounced-value"
import { useDirtyClose } from "@authsystem/ui/hooks/use-dirty-close"
import { Skeleton } from "@authsystem/ui/skeleton"
import { Spinner } from "@authsystem/ui/spinner"

import { PERMISSIONS } from "@/lib/constants"

import {
  ACCOUNT_TYPE_CODES,
  ACCOUNT_TYPES,
  type AccountTypeKey,
} from "./account-type"
import { ApplicationFilter } from "./user-filter-bar"

type UserDto = Schemas["UserDto"]

/** What one request takes, and so the most one step can choose (`User.BulkSelectionOutOfRange`). */
const MAX_PEOPLE = 100

export interface BulkSelection {
  userIds: string[]
  expiresAt: string | null
}

/** Refusals that say the person already has it: what was asked for is the case. */
const ALREADY_HELD: readonly string[] = [
  "User.RoleAlreadyAssigned",
  "Permission.AlreadyGranted",
]

interface ChosenPerson {
  name: string
  email: string
}

/** Names repeat; the address does not. */
function fullLabel({ name, email }: ChosenPerson): string {
  return email && email !== name ? `${name} (${email})` : name
}

function nameOf(user: UserDto): string {
  return (
    user.displayName?.trim() ||
    fullName(user.firstName, user.lastName, user.email ?? "")
  )
}

function personOf(user: UserDto): ChosenPerson {
  return { name: nameOf(user), email: user.email ?? "" }
}

/**
 * Chooses people to give one role or one permission to, from that role's or
 * permission's own page.
 *
 * The choice is kept across searches, so several people can be gathered one
 * search at a time, and what is chosen stays listed while the search shows
 * something else. The server decides per person: whoever it refuses is named
 * here with the reason, and stays chosen, while the others are done.
 */
export function AddUsersDialog(props: {
  open: boolean
  onOpenChange: (open: boolean) => void
  title: string
  description: string
  /** Said before anyone is chosen: what giving it here means, when that is not obvious. */
  notice?: string
  /**
   * Who is listed at first; both types unless it says. Something of the platform is for the team,
   * and starting with everybody buries a colleague among the people who use the applications.
   */
  defaultAccountType?: AccountTypeKey
  /** Leaves out who already has it, which the server would refuse. */
  without: { withoutRoleId?: string; withoutPermissionId?: string }
  submit: (
    selection: BulkSelection
  ) => Promise<Schemas["BulkAssignmentResponse"]>
  /** After any of them was added, also when others were refused. */
  onApplied: () => void
}) {
  return props.open ? <OpenAddUsersDialog {...props} /> : null
}

/** A fresh choice each time: unmounting on close drops the last one. */
function OpenAddUsersDialog({
  open,
  onOpenChange,
  title,
  description,
  notice,
  defaultAccountType,
  without,
  submit,
  onApplied,
}: React.ComponentProps<typeof AddUsersDialog>) {
  const { t } = useTranslation()
  const { hasPermission } = useAuth()
  const [searchInput, setSearchInput] = React.useState("")
  const search = useDebouncedValue(searchInput)
  const [applicationId, setApplicationId] = React.useState("")
  const [accountType, setAccountType] = React.useState<AccountTypeKey | "">(
    defaultAccountType ?? ""
  )
  const [expiresAt, setExpiresAt] = React.useState("")
  const [chosen, setChosen] = React.useState<ReadonlyMap<string, ChosenPerson>>(
    new Map()
  )
  const [refused, setRefused] = React.useState<
    { id: string; label: string; reason: string }[]
  >([])
  const refusedRef = React.useRef<HTMLDivElement>(null)
  const [pending, setPending] = React.useState(false)
  // `pending` reaches the button a render later; a double click is faster.
  const inFlight = React.useRef(false)

  const { requestOpenChange, discardDialog } = useDirtyClose({
    isDirty: chosen.size > 0,
    onOpenChange,
  })

  // The refusals are added at the top of a dialog scrolled to its end, by a
  // button that was disabled while the request ran and so lost the focus.
  React.useEffect(() => {
    if (refused.length > 0) refusedRef.current?.focus()
  }, [refused])

  const query = useQuery({
    queryKey: [
      "users",
      "bulk-picker",
      { search, applicationId, accountType, ...without },
    ],
    // The list stays up while the next search runs, instead of blinking.
    placeholderData: keepPreviousData,
    queryFn: () =>
      unwrap(
        api.GET("/api/v1/Users", {
          params: {
            query: {
              pageNumber: 1,
              pageSize: MAX_PEOPLE,
              searchTerm: search || undefined,
              sortBy: "name",
              applicationId: applicationId || undefined,
              accountType: accountType
                ? ACCOUNT_TYPE_CODES[accountType]
                : undefined,
              withoutRoleId: without.withoutRoleId,
              withoutPermissionId: without.withoutPermissionId,
            },
          },
        })
      ),
  })
  const people = (query.data?.users ?? []).filter(
    (user): user is UserDto & { id: string } => Boolean(user.id)
  )
  const total = toNumber(query.data?.totalCount)
  // The rows still on screen answer an earlier search, or none at all.
  const outdated =
    searchInput !== search || query.isPlaceholderData || query.isError

  const full = chosen.size >= MAX_PEOPLE
  const allShown =
    people.length > 0 && people.every((user) => chosen.has(user.id))

  const names = [...chosen.values()].map((person) => person.name)
  const repeatedNames = new Set(
    names.filter((name, index) => names.indexOf(name) !== index)
  )

  const toggle = (user: UserDto & { id: string }) =>
    setChosen((current) => {
      const next = new Map(current)
      if (!next.delete(user.id) && next.size < MAX_PEOPLE) {
        next.set(user.id, personOf(user))
      }
      return next
    })

  const toggleAll = () =>
    setChosen((current) => {
      const next = new Map(current)
      for (const user of people) {
        if (allShown) next.delete(user.id)
        else if (next.size < MAX_PEOPLE) next.set(user.id, personOf(user))
      }
      return next
    })

  const add = async () => {
    if (inFlight.current) return
    inFlight.current = true
    setPending(true)
    try {
      const result = await submit({
        userIds: [...chosen.keys()],
        expiresAt: expiresAt ? endOfPickedDay(expiresAt) : null,
      })
      // Someone else may have added a person first, or this is a second try
      // after a request that broke off part way. They have it: that is done.
      const failures = result.failures.filter(
        (failure) => !ALREADY_HELD.includes(failure.code)
      )
      const done =
        toNumber(result.succeededCount) +
        (result.failures.length - failures.length)
      if (done > 0) {
        toast.success(t("users.bulkAdd.done", { count: done }))
      }
      onApplied()
      if (failures.length === 0) {
        // Done, and closing: the latch stays set, so nothing is sent again.
        onOpenChange(false)
        return
      }
      inFlight.current = false
      const personFor = (id: string) =>
        chosen.get(id) ?? { name: id, email: "" }
      setRefused(
        failures.map((failure) => ({
          id: failure.userId,
          label: fullLabel(personFor(failure.userId)),
          reason: failure.detail ?? t("errors.feedback.unknown"),
        }))
      )
      setChosen(
        new Map(
          failures.map((failure) => [failure.userId, personFor(failure.userId)])
        )
      )
    } catch (error) {
      inFlight.current = false
      toast.error(getErrorMessage(error))
      // A request that broke off may have reached some of them already.
      onApplied()
    } finally {
      setPending(false)
    }
  }

  return (
    // Not while the request runs: its answer names who was refused, and closing
    // would throw that away. The fields are inert for as long, because a person
    // chosen then would not be sent.
    <Dialog
      open={open}
      onOpenChange={(next) => {
        if (!pending) requestOpenChange(next)
      }}
    >
      <DialogContent size="xl">
        <DialogHeader>
          <DialogTitle>{title}</DialogTitle>
          <DialogDescription>{description}</DialogDescription>
        </DialogHeader>

        <FieldGroup inert={pending}>
          {refused.length > 0 ? (
            <Alert variant="destructive" ref={refusedRef} tabIndex={-1}>
              <CircleAlert />
              <AlertTitle>
                {t("users.bulkAdd.failedTitle", { count: refused.length })}
              </AlertTitle>
              <AlertDescription>
                <ul className="flex max-h-32 w-full flex-col gap-1 overflow-y-auto">
                  {refused.map((entry) => (
                    <li key={entry.id}>
                      {entry.label}: {entry.reason}
                    </li>
                  ))}
                </ul>
              </AlertDescription>
            </Alert>
          ) : null}

          {notice ? (
            <Alert>
              <Info />
              <AlertDescription>{notice}</AlertDescription>
            </Alert>
          ) : null}

          <Field>
            <div className="flex flex-wrap items-center gap-2">
              <SearchInput
                autoFocus
                value={searchInput}
                onChange={setSearchInput}
                placeholder={t("users.searchPlaceholder")}
                className="min-w-48 flex-1"
              />
              <FilterMenu
                title={t("users.accountType")}
                multiple={false}
                options={ACCOUNT_TYPES.map((type) => ({
                  value: type,
                  label: t(`users.accountTypes.${type}`),
                }))}
                selected={accountType ? [accountType] : []}
                onChange={([next = ""]) =>
                  setAccountType(next as AccountTypeKey | "")
                }
              />
              {hasPermission(PERMISSIONS.applications.read) ? (
                <ApplicationFilter
                  value={applicationId}
                  onChange={setApplicationId}
                />
              ) : null}
            </div>

            <div className="rounded-lg border">
              <label className="flex items-center gap-3 border-b px-3 py-2 text-sm font-medium has-disabled:opacity-50">
                <Checkbox
                  // Ticked only for all of them: the shared checkbox draws a
                  // partial choice with the same tick.
                  checked={allShown}
                  disabled={people.length === 0 || outdated}
                  onCheckedChange={toggleAll}
                />
                {t("users.bulkAdd.selectAll", { count: people.length })}
              </label>
              <div
                className="h-64 overflow-y-auto"
                aria-busy={query.isFetching}
              >
                {query.isLoading ||
                (people.length === 0 && outdated && !query.isError) ? (
                  <div className="flex flex-col gap-3 p-3">
                    {Array.from({ length: 5 }).map((_, index) => (
                      <Skeleton key={index} className="h-8 w-full" />
                    ))}
                  </div>
                ) : query.isError ? (
                  <div className="flex flex-col items-center gap-3 p-6 text-center text-sm text-muted-foreground">
                    {getErrorMessage(query.error)}
                    <Button
                      variant="outline"
                      size="sm"
                      onClick={() => void query.refetch()}
                    >
                      {t("errors.feedback.retry")}
                    </Button>
                  </div>
                ) : people.length === 0 ? (
                  <div className="flex flex-col items-center gap-3 p-6 text-center text-sm text-muted-foreground">
                    {t("users.bulkAdd.empty")}
                    {accountType ? (
                      <Button
                        variant="outline"
                        size="sm"
                        onClick={() => setAccountType("")}
                      >
                        {t("users.bulkAdd.everyAccount")}
                      </Button>
                    ) : null}
                  </div>
                ) : (
                  <ul>
                    {people.map((user) => (
                      <PersonRow
                        key={user.id}
                        user={user}
                        checked={chosen.has(user.id)}
                        disabled={full && !chosen.has(user.id)}
                        onToggle={() => toggle(user)}
                      />
                    ))}
                  </ul>
                )}
              </div>
            </div>
            {total > people.length ? (
              <p className="text-sm text-muted-foreground">
                {t("users.bulkAdd.shown", { shown: people.length, total })}
              </p>
            ) : null}
            {full ? (
              <p className="text-sm text-muted-foreground" role="status">
                {t("users.bulkAdd.limit", { max: MAX_PEOPLE })}
              </p>
            ) : null}
          </Field>

          {chosen.size > 0 ? (
            <Field>
              <div className="flex items-center justify-between gap-2">
                <FieldLabel>
                  {t("common.selectedCount", { count: chosen.size })}
                </FieldLabel>
                <Button
                  variant="ghost"
                  size="sm"
                  onClick={() => setChosen(new Map())}
                >
                  {t("users.bulkAdd.clear")}
                </Button>
              </div>
              <div className="flex max-h-20 flex-wrap gap-2 overflow-y-auto">
                {[...chosen].map(([id, person]) => (
                  <Badge key={id} variant="secondary" className="gap-1 pe-1">
                    {repeatedNames.has(person.name)
                      ? fullLabel(person)
                      : person.name}
                    <button
                      type="button"
                      className="rounded-full p-0.5 hover:bg-foreground/10"
                      aria-label={`${t("common.remove")}: ${fullLabel(person)}`}
                      onClick={() =>
                        setChosen((current) => {
                          const next = new Map(current)
                          next.delete(id)
                          return next
                        })
                      }
                    >
                      <X className="size-3" />
                    </button>
                  </Badge>
                ))}
              </div>
            </Field>
          ) : null}

          <Field>
            <FieldLabel htmlFor="bulk-add-until">
              {t("users.bulkAdd.until")}
            </FieldLabel>
            <DatePicker
              id="bulk-add-until"
              value={expiresAt}
              onChange={(value) => setExpiresAt(value ?? "")}
              minDate={new Date()}
              maxDate={monthsFromNow(10)}
              placeholder={t("common.expiresAt")}
            />
          </Field>
        </FieldGroup>

        <DialogFooter>
          <Button
            variant="outline"
            onClick={() => requestOpenChange(false)}
            disabled={pending}
          >
            {t("common.cancel")}
          </Button>
          <Button
            onClick={() => void add()}
            disabled={pending || chosen.size === 0}
          >
            {pending ? <Spinner data-icon="inline-start" /> : null}
            {t("users.bulkAdd.submit", { count: chosen.size })}
          </Button>
        </DialogFooter>
        {discardDialog}
      </DialogContent>
    </Dialog>
  )
}

function PersonRow({
  user,
  checked,
  disabled,
  onToggle,
}: {
  user: UserDto
  checked: boolean
  disabled: boolean
  onToggle: () => void
}) {
  const { t } = useTranslation()
  const name = nameOf(user)
  const status = userStatusMeta(user.status)

  return (
    <li>
      <label className="flex cursor-pointer items-center gap-3 px-3 py-2 hover:bg-muted has-disabled:cursor-not-allowed has-disabled:opacity-50">
        <Checkbox
          checked={checked}
          disabled={disabled}
          onCheckedChange={onToggle}
        />
        {/* The name follows in words; its initials would be read out before it. */}
        <span aria-hidden>
          <EntityAvatar src={user.profileImageUrl} name={name} size="sm" />
        </span>
        <span className="flex min-w-0 flex-1 flex-col">
          <span className="truncate text-sm font-medium">{name}</span>
          <span className="truncate text-xs text-muted-foreground">
            {user.email}
          </span>
        </span>
        {status.key === "active" ? null : (
          <Badge variant={status.variant}>{t(`common.${status.key}`)}</Badge>
        )}
      </label>
    </li>
  )
}

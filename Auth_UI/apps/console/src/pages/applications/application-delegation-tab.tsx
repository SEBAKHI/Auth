import { zodResolver } from "@hookform/resolvers/zod"
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { Users } from "lucide-react"
import * as React from "react"
import { useForm } from "react-hook-form"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"
import { z } from "zod"

import { Alert, AlertDescription } from "@authsystem/ui/alert"
import { Button } from "@authsystem/ui/button"
import { FormDialog } from "@authsystem/ui/common/form-dialog"
import {
  Empty,
  EmptyDescription,
  EmptyHeader,
  EmptyMedia,
  EmptyTitle,
} from "@authsystem/ui/empty"
import {
  Field,
  FieldContent,
  FieldDescription,
  FieldGroup,
  FieldLabel,
  FieldLegend,
  FieldSet,
} from "@authsystem/ui/field"
import {
  FormControl,
  FormDescription,
  FormField,
  FormItem,
  FormLabel,
  FormMessage,
} from "@authsystem/ui/form"
import { numberLocale } from "@authsystem/ui/format"
import {
  InputGroup,
  InputGroupAddon,
  InputGroupInput,
  InputGroupText,
} from "@authsystem/ui/input-group"
import { Skeleton } from "@authsystem/ui/skeleton"
import { Switch } from "@authsystem/ui/switch"
import { api } from "@authsystem/api/client"
import { getErrorCodes, getErrorMessage } from "@authsystem/api/errors"
import { toNumber, unwrap } from "@authsystem/api/helpers"
import type { Schemas } from "@authsystem/api/types"
import { useAuth } from "@authsystem/auth/auth-context"
import { PERMISSIONS } from "@/lib/constants"

type DelegationActorDto = Schemas["DelegationActorDto"]

const delegationActorsQueryKey = (appId: string) =>
  ["applications", appId, "delegation-actors"] as const

/**
 * A pair's rate limit (OI-309), as `ApplicationDelegationGrant.cs` states it:
 * requests per minute per person, from the least to the greatest, and the
 * value a pair opens with (owner decision D-309-1 (b)). The server enforces
 * the range; these only spare a round trip and word the hints. The tab's test
 * reads the C# file and holds the two sides equal.
 */
export const REQUESTS_PER_MINUTE_MIN = 1
export const REQUESTS_PER_MINUTE_MAX = 100_000
export const REQUESTS_PER_MINUTE_DEFAULT = 60

const formatCount = (value: number) => value.toLocaleString(numberLocale())

/** The characters of a count that are not ASCII, built from their code points. */
const ARABIC_INDIC_ZERO = 0x0660
const PERSIAN_ZERO = 0x06f0
const ARABIC_GROUP = String.fromCharCode(0x066c)
const SPACES = [" ", String.fromCharCode(0x00a0), String.fromCharCode(0x202f)]
const nativeDigits = (zero: number) =>
  new RegExp(`[${String.fromCharCode(zero)}-${String.fromCharCode(zero + 9)}]`, "g")
const escapeRegExp = (text: string) => text.replace(/[.*+?^${}()|[\]\\]/g, "\\$&")

/**
 * A count as typed in any of the console's languages, read the way the hints
 * write it: Arabic-Indic and Persian digits as Latin ones, and either plain
 * digits or digits grouped by threes with the language's own group separator
 * ("100.000" in Turkish, "100 000" in French, "6,000" in English; the Arabic
 * group separator too). Anything else is null, so a mistyped decimal ("2.5"
 * in Turkish, "1,5" in English) is refused, never read ten times higher.
 */
function parseCount(value: string): number | null {
  const group =
    new Intl.NumberFormat(numberLocale()).formatToParts(1000).find((part) => part.type === "group")
      ?.value ?? ","
  // A language that groups with a space accepts any of the spaces people type.
  const separators = /\s/.test(group) ? [group, ARABIC_GROUP, ...SPACES] : [group, ARABIC_GROUP]
  const separator = `(?:${separators.map(escapeRegExp).join("|")})`
  const digits = value
    .trim()
    .replace(nativeDigits(ARABIC_INDIC_ZERO), (digit) => String(digit.charCodeAt(0) - ARABIC_INDIC_ZERO))
    .replace(nativeDigits(PERSIAN_ZERO), (digit) => String(digit.charCodeAt(0) - PERSIAN_ZERO))
  const plainOrGrouped = new RegExp(`^(?:\\d+|\\d{1,3}(?:${separator}\\d{3})+)$`)
  return plainOrGrouped.test(digits) ? Number(digits.replace(/\D/g, "")) : null
}

/** The row's rate limit, or null for none (the API omits the member then). */
function rateLimitOf(actor: DelegationActorDto): number | null {
  const value = actor.requestsPerMinutePerPerson
  return value === null || value === undefined ? null : toNumber(value)
}

/**
 * Delegated access (OI-293, OAuth token exchange): which applications may act
 * here for the people signed in to them, each with exactly their own
 * permissions in this application. One switch per actor application, closed
 * until an administrator opens it; changed by whoever may edit applications,
 * read by whoever may read them. The server is the gate either way.
 *
 * While this application demands a recent sign-in (its re-authentication
 * window), it cannot be opened (owner decision Q6 (a)): the switches that are
 * off stay off, and those that are on can still be turned off. A row whose
 * application can no longer act (its delegation key revoked, the application
 * switched off or deleted) is listed only while it is still open, so that it
 * can be closed.
 *
 * An open row shows its rate limit (OI-309): how many requests the acting
 * application's server may send here for one person in one minute. The acting
 * server counts and refuses the extra ones; whoever may edit applications
 * changes or removes it in a dialog of its own, which never opens a pair.
 */
export function ApplicationDelegationTab({
  appId,
  reauthenticationWindowSet,
}: {
  appId: string
  reauthenticationWindowSet: boolean
}) {
  const { t } = useTranslation()
  const { hasPermission } = useAuth()
  const queryClient = useQueryClient()
  const canChange = hasPermission(PERMISSIONS.applications.update)

  const query = useQuery({
    queryKey: delegationActorsQueryKey(appId),
    queryFn: () =>
      unwrap(
        api.GET("/api/v1/applications/{applicationId}/delegation-actors", {
          params: { path: { applicationId: appId } },
        })
      ),
  })

  // A switch flipped twice before the first answer would send PUT then DELETE
  // in a race; the latch is set synchronously, `isPending` one render later.
  const inFlight = React.useRef(false)
  const mutation = useMutation({
    mutationFn: async ({ actor, open }: { actor: DelegationActorDto; open: boolean }) => {
      const params = {
        params: { path: { applicationId: appId, actorId: actor.applicationId ?? "" } },
      }
      const { error } = open
        ? await api.PUT("/api/v1/applications/{applicationId}/delegation-actors/{actorId}", params)
        : await api.DELETE("/api/v1/applications/{applicationId}/delegation-actors/{actorId}", params)
      if (error) throw error
    },
    onSuccess: (_, { actor, open }) => {
      toast.success(
        t(open ? "applications.delegation.opened" : "applications.delegation.closed", {
          name: actor.name ?? actor.code ?? "",
        })
      )
    },
    onError: (error) => toast.error(getErrorMessage(error)),
    onSettled: () => {
      inFlight.current = false
      // The stored state, whatever this request did: another administrator
      // may have changed the same switch meanwhile. Returned, so the mutation
      // stays pending, and the switches disabled, until the list is read again:
      // no click lands on the state from before the change.
      return queryClient.invalidateQueries({ queryKey: delegationActorsQueryKey(appId) })
    },
  })

  const toggle = (actor: DelegationActorDto, open: boolean) => {
    if (inFlight.current) return
    inFlight.current = true
    mutation.mutate({ actor, open })
  }

  // The row whose rate limit is being changed, with a count of openings so each
  // opening mounts a fresh form seeded from the row as it was then.
  const [limitTarget, setLimitTarget] = React.useState<
    { actor: DelegationActorDto; seq: number } | null
  >(null)
  const limitSeq = React.useRef(0)
  const openLimit = (actor: DelegationActorDto) => {
    limitSeq.current += 1
    setLimitTarget({ actor, seq: limitSeq.current })
  }

  return (
    <div className="flex flex-col gap-4">
      <p className="text-sm text-muted-foreground">
        {t("applications.delegation.subtitle")}
      </p>
      {reauthenticationWindowSet ? (
        <Alert>
          <AlertDescription>
            {t("applications.delegation.windowNotice")}
          </AlertDescription>
        </Alert>
      ) : null}

      {query.isLoading ? (
        <div className="flex flex-col gap-3">
          <Skeleton className="h-10 w-full" />
          <Skeleton className="h-10 w-full" />
        </div>
      ) : query.isError ? (
        <Alert variant="destructive">
          <AlertDescription className="flex flex-col items-start gap-2">
            {getErrorMessage(query.error)}
            <Button variant="outline" size="sm" onClick={() => void query.refetch()}>
              {t("common.retry")}
            </Button>
          </AlertDescription>
        </Alert>
      ) : (query.data ?? []).length === 0 ? (
        <Empty>
          <EmptyHeader>
            <EmptyMedia variant="icon">
              <Users />
            </EmptyMedia>
            <EmptyTitle>{t("applications.delegation.emptyTitle")}</EmptyTitle>
            <EmptyDescription>
              {t("applications.delegation.emptyDescription")}
            </EmptyDescription>
          </EmptyHeader>
        </Empty>
      ) : (
        <FieldSet>
          <FieldLegend variant="label">{t("applications.delegation.tab")}</FieldLegend>
          {canChange ? null : (
            <FieldDescription>{t("applications.delegation.readOnly")}</FieldDescription>
          )}
          <FieldGroup>
            {(query.data ?? []).map((actor) => {
              const id = `delegation-actor-${actor.applicationId}`
              const open = actor.isOpen === true
              const name = actor.name ?? actor.code ?? ""
              const limit = rateLimitOf(actor)
              // Closing is always allowed; opening only to an actor application,
              // and never while this application demands a recent sign-in.
              const canOpen = actor.isActor === true && !reauthenticationWindowSet
              return (
                <Field
                  key={actor.applicationId}
                  orientation="horizontal"
                  data-disabled={!canChange || (!open && !canOpen) ? true : undefined}
                >
                  <FieldContent>
                    <FieldLabel htmlFor={id}>
                      {t("applications.delegation.switchLabel", { name })}
                    </FieldLabel>
                    <FieldDescription>
                      {actor.isActor === false
                        ? t("applications.delegation.notActor")
                        : t("applications.delegation.switchHint", {
                            limit: formatCount(REQUESTS_PER_MINUTE_DEFAULT),
                          })}
                    </FieldDescription>
                    {open ? (
                      <div className="flex flex-wrap items-center gap-2">
                        <FieldDescription>
                          {limit === null
                            ? t("applications.delegation.noRateLimit")
                            : t("applications.delegation.rateLimit", {
                                limit: formatCount(limit),
                              })}
                        </FieldDescription>
                        {canChange ? (
                          <Button
                            type="button"
                            variant="outline"
                            size="xs"
                            aria-label={t("applications.delegation.changeRateLimitFor", { name })}
                            disabled={mutation.isPending}
                            onClick={() => openLimit(actor)}
                          >
                            {t("applications.delegation.changeRateLimit")}
                          </Button>
                        ) : null}
                      </div>
                    ) : null}
                  </FieldContent>
                  <Switch
                    id={id}
                    checked={open}
                    disabled={!canChange || mutation.isPending || (!open && !canOpen)}
                    onCheckedChange={(next) => toggle(actor, next)}
                  />
                </Field>
              )
            })}
          </FieldGroup>
        </FieldSet>
      )}

      {limitTarget ? (
        <RequestLimitDialog
          key={`request-limit-${limitTarget.actor.applicationId}-${limitTarget.seq}`}
          appId={appId}
          actor={limitTarget.actor}
          // Closes only the dialog that asked: a save still pending when its dialog
          // was dismissed must not close the next one when it lands.
          onClose={() =>
            setLimitTarget((current) => (current?.seq === limitTarget.seq ? null : current))
          }
          onSaved={() =>
            queryClient.invalidateQueries({ queryKey: delegationActorsQueryKey(appId) })
          }
        />
      ) : null}
    </div>
  )
}

/**
 * Changes or removes one open row's rate limit (OI-309). Mounted afresh for
 * each opening (its `key`), seeded from the row as it was when the dialog
 * opened. Empty means no limit. Saving never opens a pair: the server answers
 * `Application.DelegationNotOpen` for a pair another administrator closed
 * meanwhile, shown here, and the list is read again either way.
 */
function RequestLimitDialog({
  appId,
  actor,
  onClose,
  onSaved,
}: {
  appId: string
  actor: DelegationActorDto
  onClose: () => void
  onSaved: () => Promise<unknown>
}) {
  const { t } = useTranslation()
  const name = actor.name ?? actor.code ?? ""
  const initial = rateLimitOf(actor)

  const schema = z.object({
    limit: z
      .string()
      .trim()
      .refine(
        (value) => {
          if (value === "") return true
          const count = parseCount(value)
          return count !== null && count >= REQUESTS_PER_MINUTE_MIN && count <= REQUESTS_PER_MINUTE_MAX
        },
        {
          message: t("applications.delegation.rateLimitInvalid", {
            min: formatCount(REQUESTS_PER_MINUTE_MIN),
            max: formatCount(REQUESTS_PER_MINUTE_MAX),
          }),
        }
      ),
  })
  type Values = z.infer<typeof schema>

  const form = useForm<Values>({
    resolver: zodResolver(schema),
    defaultValues: { limit: initial === null ? "" : String(initial) },
  })

  // Submit is not idempotent in its effect on the audit trail: one request per
  // click, latched before `isPending` renders.
  const inFlight = React.useRef(false)
  const mutation = useMutation({
    mutationFn: async (limit: number | null) => {
      const { error } = await api.PUT(
        "/api/v1/applications/{applicationId}/delegation-actors/{actorId}/request-limit",
        {
          params: { path: { applicationId: appId, actorId: actor.applicationId ?? "" } },
          body: { requestsPerMinutePerPerson: limit },
        }
      )
      if (error) throw error
    },
    // Each path reads the list again before the dialog closes, and the mutation
    // stays pending (Save disabled) until it has: no click lands on the state
    // from before the change, and a reopened dialog shows the stored value.
    onSuccess: async () => {
      toast.success(t("applications.delegation.rateLimitSaved", { name }))
      await onSaved()
      onClose()
    },
    onError: async (error) => {
      toast.error(getErrorMessage(error))
      // The stored state, whatever this request did: another administrator may
      // have changed the limit or closed the pair meanwhile.
      await onSaved()
      // A pair closed meanwhile: this dialog can only fail again, and the list
      // now shows the row closed.
      if (getErrorCodes(error).includes("Application.DelegationNotOpen")) onClose()
    },
    onSettled: () => {
      inFlight.current = false
    },
  })

  const submit = (values: Values) => {
    if (inFlight.current) return
    inFlight.current = true
    mutation.mutate(values.limit === "" ? null : parseCount(values.limit))
  }

  return (
    <FormDialog
      open
      onOpenChange={(open) => {
        if (!open) onClose()
      }}
      form={form}
      formId="delegation-request-limit-form"
      title={t("applications.delegation.rateLimitTitle", { name })}
      description={t("applications.delegation.rateLimitDescription", { name })}
      onSubmit={submit}
      submitLabel={t("common.save")}
      pending={mutation.isPending}
    >
      <FormField
        control={form.control}
        name="limit"
        render={({ field }) => (
          <FormItem>
            <FormLabel>{t("applications.delegation.rateLimitField")}</FormLabel>
            <InputGroup>
              <FormControl>
                <InputGroupInput
                  {...field}
                  inputMode="numeric"
                  autoComplete="off"
                  placeholder={t("applications.delegation.noRateLimit")}
                />
              </FormControl>
              <InputGroupAddon align="inline-end">
                <InputGroupText>{t("applications.delegation.rateLimitUnit")}</InputGroupText>
              </InputGroupAddon>
            </InputGroup>
            <FormDescription>
              {t("applications.delegation.rateLimitHint", {
                min: formatCount(REQUESTS_PER_MINUTE_MIN),
                max: formatCount(REQUESTS_PER_MINUTE_MAX),
              })}
            </FormDescription>
            <FormMessage />
          </FormItem>
        )}
      />
    </FormDialog>
  )
}

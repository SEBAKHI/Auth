import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import { Users } from "lucide-react"
import * as React from "react"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"

import { Alert, AlertDescription } from "@authsystem/ui/alert"
import { Button } from "@authsystem/ui/button"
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
import { Skeleton } from "@authsystem/ui/skeleton"
import { Switch } from "@authsystem/ui/switch"
import { api } from "@authsystem/api/client"
import { getErrorMessage } from "@authsystem/api/errors"
import { unwrap } from "@authsystem/api/helpers"
import type { Schemas } from "@authsystem/api/types"
import { useAuth } from "@authsystem/auth/auth-context"
import { PERMISSIONS } from "@/lib/constants"

type DelegationActorDto = Schemas["DelegationActorDto"]

const delegationActorsQueryKey = (appId: string) =>
  ["applications", appId, "delegation-actors"] as const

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
                      {t("applications.delegation.switchLabel", {
                        name: actor.name ?? actor.code ?? "",
                      })}
                    </FieldLabel>
                    <FieldDescription>
                      {actor.isActor === false
                        ? t("applications.delegation.notActor")
                        : t("applications.delegation.switchHint")}
                    </FieldDescription>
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
    </div>
  )
}

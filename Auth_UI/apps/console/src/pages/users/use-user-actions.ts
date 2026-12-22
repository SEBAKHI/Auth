import { useMutation, useQueryClient } from "@tanstack/react-query"
import { useTranslation } from "react-i18next"
import { toast } from "sonner"

import { api } from "@authsystem/api/client"
import { getErrorMessage } from "@authsystem/api/errors"
import type { Schemas } from "@authsystem/api/types"
import { useRecentProof } from "@authsystem/auth/recent-proof"
import { userStatusMeta } from "@authsystem/ui/format"

import { ACCOUNT_TYPE_CODES, type AccountTypeKey } from "./account-type"

export type UserStatusAction = "lock" | "unlock" | "activate" | "deactivate"

/**
 * Whether the welcome message may be sent again: an active account with no
 * password whose owner never signed in, which is who the message is for.
 */
export function awaitsWelcome(
  user:
    | Pick<Schemas["UserDto"], "hasPassword" | "lastLoginAt" | "status" | "isDeleted">
    | undefined
): boolean {
  return Boolean(
    user &&
      user.hasPassword === false &&
      !user.lastLoginAt &&
      !user.isDeleted &&
      userStatusMeta(user.status).key === "active"
  )
}

/**
 * Whether the API would accept `action` on this account from the signed-in
 * administrator, as the user reads computed it: never the system account, only
 * by an administrator who holds every platform permission the account holds,
 * never leaving the platform without a full administrator. A missing answer (an
 * older API) means allowed, so a new console on an old API shows every control
 * as before — and the API still refuses.
 */
export function allowsAction(
  user: Pick<Schemas["UserDto"], "allowedActions"> | undefined,
  action: keyof Schemas["UserAllowedActionsDto"]
): boolean {
  return user?.allowedActions?.[action] !== false
}

/**
 * Shared user account mutations (lock/unlock/activate/deactivate, the move
 * between the team and the people who use the applications, and delete),
 * used by both the users list page and the user detail page.
 */
export function useUserActions(options?: {
  onStatusChanged?: () => void
  onDeleted?: () => void
  onHardDeleted?: () => void
}) {
  const { t } = useTranslation()
  const queryClient = useQueryClient()
  const withRecentProof = useRecentProof()

  const invalidateUsers = () =>
    queryClient.invalidateQueries({ queryKey: ["users"] })

  const statusAction = useMutation({
    mutationFn: async (input: {
      id: string
      action: UserStatusAction
      reason?: string
    }): Promise<string> => {
      const path = { id: input.id }
      switch (input.action) {
        case "lock": {
          const { error } = await api.POST("/api/v1/Users/{id}/lock", {
            params: { path },
            body: { reason: input.reason ?? "" },
          })
          if (error) throw error
          return "users.locked"
        }
        case "unlock": {
          const { error } = await api.POST("/api/v1/Users/{id}/unlock", {
            params: { path },
          })
          if (error) throw error
          return "users.unlocked"
        }
        case "activate": {
          const { error } = await api.POST("/api/v1/Users/{id}/activate", {
            params: { path },
          })
          if (error) throw error
          return "users.activated"
        }
        case "deactivate": {
          const { error } = await api.POST("/api/v1/Users/{id}/deactivate", {
            params: { path },
          })
          if (error) throw error
          return "users.deactivated"
        }
      }
    },
    // Convention: close UI state first, then invalidate — the dialog close
    // must never be gated behind cache work.
    onSuccess: (successKey) => {
      options?.onStatusChanged?.()
      void invalidateUsers()
      toast.success(t(successKey))
    },
    onError: (error) => toast.error(getErrorMessage(error)),
  })

  const accountTypeMutation = useMutation({
    mutationFn: async (input: { id: string; accountType: AccountTypeKey }) => {
      const { error } = await api.PUT("/api/v1/Users/{id}/account-type", {
        params: { path: { id: input.id } },
        body: { accountType: ACCOUNT_TYPE_CODES[input.accountType] },
      })
      if (error) throw error
    },
    onSuccess: (_, { accountType }) => {
      void invalidateUsers()
      toast.success(t(`users.movedTo.${accountType}`))
    },
    onError: (error) => toast.error(getErrorMessage(error)),
  })

  const deleteMutation = useMutation({
    mutationFn: (id: string) =>
      withRecentProof(async () => {
        const { error } = await api.DELETE("/api/v1/Users/{id}", {
          params: { path: { id } },
        })
        if (error) throw error
      }),
    onSuccess: () => {
      options?.onDeleted?.()
      void invalidateUsers()
      toast.success(t("users.deleted"))
    },
    onError: (error) => toast.error(getErrorMessage(error)),
  })

  const hardDeleteMutation = useMutation({
    mutationFn: (id: string) =>
      withRecentProof(async () => {
        const { error } = await api.DELETE("/api/v1/Users/{id}/permanent", {
          params: { path: { id } },
        })
        if (error) throw error
      }),
    onSuccess: () => {
      options?.onHardDeleted?.()
      void invalidateUsers()
      toast.success(t("users.permanentlyDeleted"))
    },
    onError: (error) => toast.error(getErrorMessage(error)),
  })

  const welcomeMutation = useMutation({
    mutationFn: async (id: string) => {
      const { error } = await api.POST("/api/v1/Users/{id}/welcome", {
        params: { path: { id } },
      })
      if (error) throw error
    },
    onSuccess: () => toast.success(t("users.welcomeSent")),
    onError: (error) => toast.error(getErrorMessage(error)),
  })

  return {
    statusAction,
    accountTypeMutation,
    deleteMutation,
    hardDeleteMutation,
    welcomeMutation,
  }
}

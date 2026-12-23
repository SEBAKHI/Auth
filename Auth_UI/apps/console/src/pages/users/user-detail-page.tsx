import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import type { ColumnDef, ColumnFiltersState } from "@tanstack/react-table"
import {
  ArrowRightLeft,
  KeyRound,
  LockKeyhole,
  LockKeyholeOpen,
  Mail,
  MailCheck,
  Pencil,
  Send,
  ShieldCheck,
  Trash2,
  UserCheck,
  UserX,
} from "lucide-react"
import * as React from "react"
import { useTranslation } from "react-i18next"
import { useNavigate, useParams } from "react-router-dom"
import { toast } from "sonner"

import { AvatarMenu } from "@authsystem/ui/common/avatar-menu"
import { ConfirmDialog } from "@authsystem/ui/common/confirm-dialog"
import { DetailList } from "@authsystem/ui/common/detail-list"
import { EntityAvatar } from "@authsystem/ui/common/entity-avatar"
import {
  PageActionSurface,
  type PageAction,
} from "@authsystem/ui/common/page-action-surface"
import { PageHeader } from "@authsystem/ui/common/page-header"
import { RecordLink } from "@authsystem/ui/common/record-link"
import { avatarColumn } from "@authsystem/ui/data-table/columns"
import { DataTable } from "@authsystem/ui/data-table/data-table"
import { Badge } from "@authsystem/ui/badge"
import { Button } from "@authsystem/ui/button"
import { Field, FieldLabel } from "@authsystem/ui/field"
import { Input } from "@authsystem/ui/input"
import { Skeleton } from "@authsystem/ui/skeleton"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@authsystem/ui/tabs"
import { api } from "@authsystem/api/client"
import { toSortParams, unwrap, toNumber } from "@authsystem/api/helpers"
import { useProfileImage } from "@authsystem/api/use-profile-image"
import { useAuth } from "@authsystem/auth/auth-context"
import { ReauthenticateDialog } from "@authsystem/auth/reauthenticate-dialog"
import { usePageBreadcrumb } from "@authsystem/ui/crumbs"
import { PERMISSIONS, DEFAULT_PAGE_SIZE } from "@/lib/constants"
import { SORTABLE_COLUMNS } from "@/lib/sortable-columns"
import {
  applicationHref,
  organizationHref,
  permissionHref,
  roleHref,
} from "@/lib/record-hrefs"
import { getErrorCodes, getErrorMessage } from "@authsystem/api/errors"
import { formatDateTime, fullName, userStatusMeta } from "@authsystem/ui/format"
import {
  enumUrlFilter,
  stringArrayUrlFilter,
  useListUrlState,
  type ListUrlStateOptions,
} from "@authsystem/ui/hooks/use-search-query"
import { useTabParam } from "@authsystem/ui/hooks/use-tab-param"
import type { Schemas } from "@authsystem/api/types"
import { VerifyEmailDialog } from "@authsystem/ui/common/verify-email-dialog"
import type { AuditLogColumnId } from "@/pages/audit-logs/audit-log-columns"
import { AuditLogExportMenu } from "@/pages/audit-logs/audit-log-export"
import { AuditLogFilterRow } from "@/pages/audit-logs/audit-log-filter-row"
import {
  AUDIT_LOG_FILTER_SCHEMA,
  toAuditLogQuery,
  type AuditLogFilters,
} from "@/pages/audit-logs/audit-log-filters"
import {
  AUDIT_PARTICIPANT_ROLES,
  participantRoleParam,
  type AuditParticipantRole,
} from "@/pages/audit-logs/audit-log-participant"
import { AuditLogTable } from "@/pages/audit-logs/audit-log-table"
import {
  ActorBoundaryNotice,
  AuditParticipantFilter,
} from "@/pages/audit-logs/audit-participant-filter"
import { accountTypeOf, moveAction, otherAccountType } from "./account-type"
import { allowsAction, awaitsWelcome, useUserActions } from "./use-user-actions"
import { UserFormDialog } from "./user-form-dialog"
import { OrganizationHeldRoles } from "./organization-held-roles"
import { useAssignmentScopeLabel } from "./scoped-assignment-key"
import { UserPermissionsDialog } from "./user-permissions-dialog"
import { UserRolesDialog } from "./user-roles-dialog"

type UserDto = Schemas["UserDto"]

type UserAuditUrlFilters = AuditLogFilters & {
  entityTypes: string[]
  role: AuditParticipantRole | ""
}

const USER_AUDIT_URL_OPTIONS = {
  namespace: "audit",
  defaultPageSize: DEFAULT_PAGE_SIZE,
  sortableColumns: SORTABLE_COLUMNS.auditLogs,
  defaultSorting: [{ id: "timestamp", desc: true }],
  filters: {
    ...AUDIT_LOG_FILTER_SCHEMA,
    entityTypes: stringArrayUrlFilter({ param: "entityType" }),
    role: enumUrlFilter(AUDIT_PARTICIPANT_ROLES),
  },
} satisfies ListUrlStateOptions<UserAuditUrlFilters>

/**
 * The application is narrowed on the SERVER here too, now that the tab has the
 * same filter row.
 *
 * It used to be a faceted chip over `applicationName`, which read its options
 * out of the loaded page and narrowed only that page — beside a paginated total
 * counting the whole history. Keeping both would have put two controls over one
 * concept on one screen, disagreeing about scope, which is the trap the full
 * page documents. The server-side select is the stronger of the two, so the
 * facet goes.
 */
const TAB_SERVER_FILTERED: readonly AuditLogColumnId[] = ["applicationName"]

/**
 * What this tab opens on, when the URL does not say.
 *
 * "Either" is what a reader means by a person's audit log — everything they
 * touched, from both sides. It is also the only default that does not make the
 * heading a promise the rows break.
 */
const DEFAULT_PARTICIPANT_ROLE: AuditParticipantRole = "either"

/**
 * Asking only about what happened TO this user pins the subject to one value,
 * so the column repeating it down every row starts hidden. Under either of the
 * other two readings the rows can be about anyone, and that column becomes the
 * thing that tells them apart — so the hiding follows the question, not the
 * screen.
 *
 * Hidden, never undefined: the definition is what keeps `userId`, `userName`
 * and `userEmail` from coming back as three raw columns.
 */
const SUBJECT_HIDDEN: readonly AuditLogColumnId[] = ["subject"]
const NOTHING_HIDDEN: readonly AuditLogColumnId[] = []

const USER_DETAIL_TABS = [
  "organizations",
  "applications",
  "roles",
  "permissions",
] as const
const USER_DETAIL_TABS_WITH_AUDIT = [...USER_DETAIL_TABS, "audit"] as const

function UserOrganizationsTab({ userId }: { userId: string }) {
  const { t } = useTranslation()

  const query = useQuery({
    queryKey: ["users", userId, "organizations"],
    queryFn: () =>
      unwrap(
        api.GET("/api/v1/Users/{id}/organizations", {
          params: { path: { id: userId } },
        })
      ),
  })

  const columns: ColumnDef<Schemas["OrganizationSummaryDto"], unknown>[] = [
    avatarColumn<Schemas["OrganizationSummaryDto"]>({
      getSrc: (row) => row.logoUrl,
      getName: (row) => row.name,
      fit: "contain",
      covers: ["logoUrl"],
    }),
    {
      id: "name",
      accessorFn: (row) => row.name ?? "",
      header: t("common.name"),
      meta: { label: t("common.name"), covers: ["code"] },
      cell: ({ row }) => (
        <RecordLink
          href={organizationHref(row.original.id)}
          className="min-w-0 text-start"
        >
          <p className="truncate font-medium">{row.original.name}</p>
          <p className="truncate text-xs text-muted-foreground">
            {row.original.code}
          </p>
        </RecordLink>
      ),
    },
    {
      id: "userRole",
      accessorFn: (row) => row.userRole ?? "",
      filterFn: "faceted",
      header: t("common.role"),
      meta: { label: t("common.role"), filterVariant: "faceted" },
    },
    {
      id: "memberCount",
      accessorFn: (row) => toNumber(row.memberCount),
      header: t("organizations.memberCount"),
      meta: { label: t("organizations.memberCount") },
      cell: ({ row }) => (
        <span className="text-sm tabular-nums">
          {toNumber(row.original.memberCount)}
        </span>
      ),
    },
    {
      id: "status",
      accessorFn: (row) => (row.isActive ? "active" : "inactive"),
      filterFn: "faceted",
      header: t("common.status"),
      meta: {
        label: t("common.status"),
        covers: ["isActive"],
        filterVariant: "faceted",
        filterOptions: [
          { value: "active", label: t("common.active") },
          { value: "inactive", label: t("common.inactive") },
        ],
      },
      cell: ({ row }) => (
        <Badge variant={row.original.isActive ? "default" : "secondary"}>
          {row.original.isActive ? t("common.active") : t("common.inactive")}
        </Badge>
      ),
    },
  ]

  return (
    <DataTable
      tableId="user-orgs"
      globalSearch
      columns={columns}
      data={query.data ?? []}
      isLoading={query.isLoading}
      error={query.isError ? query.error : undefined}
      onRetry={() => query.refetch()}
      enableRowDetail={false}
    />
  )
}

function UserApplicationsTab({ userId }: { userId: string }) {
  const { t } = useTranslation()

  const query = useQuery({
    queryKey: ["users", userId, "applications"],
    queryFn: () =>
      unwrap(
        api.GET("/api/v1/Users/{id}/applications", {
          params: { path: { id: userId } },
        })
      ),
  })

  const columns: ColumnDef<Schemas["UserApplicationDto"], unknown>[] = [
    avatarColumn<Schemas["UserApplicationDto"]>({
      getSrc: (row) => row.logoUrl,
      getDarkSrc: (row) => row.logoUrlDark,
      getName: (row) => row.name,
      fit: "contain",
      bare: true,
      covers: ["logoUrl", "logoUrlDark"],
    }),
    {
      id: "name",
      accessorFn: (row) => row.name ?? "",
      header: t("common.name"),
      meta: { label: t("common.name"), covers: ["code"] },
      cell: ({ row }) => (
        <RecordLink
          href={applicationHref(row.original.applicationId)}
          className="min-w-0 text-start"
        >
          <p className="truncate font-medium">{row.original.name}</p>
          <p className="truncate text-xs text-muted-foreground">
            {row.original.code}
          </p>
        </RecordLink>
      ),
    },
    {
      id: "accessSource",
      accessorFn: (row) => row.accessSource ?? "",
      filterFn: "faceted",
      header: t("users.accessSource"),
      meta: { label: t("users.accessSource"), filterVariant: "faceted" },
      cell: ({ row }) => (
        <Badge variant="outline">
          {t(`users.access.${row.original.accessSource ?? "direct"}`)}
        </Badge>
      ),
    },
    {
      id: "status",
      accessorFn: (row) => (row.isActive ? "active" : "inactive"),
      filterFn: "faceted",
      header: t("common.status"),
      meta: {
        label: t("common.status"),
        covers: ["isActive"],
        filterVariant: "faceted",
        filterOptions: [
          { value: "active", label: t("common.active") },
          { value: "inactive", label: t("common.inactive") },
        ],
      },
      cell: ({ row }) => (
        <Badge variant={row.original.isActive ? "default" : "secondary"}>
          {row.original.isActive ? t("common.active") : t("common.inactive")}
        </Badge>
      ),
    },
  ]

  return (
    <DataTable
      tableId="user-apps"
      globalSearch
      columns={columns}
      data={query.data ?? []}
      isLoading={query.isLoading}
      error={query.isError ? query.error : undefined}
      onRetry={() => query.refetch()}
      enableRowDetail={false}
    />
  )
}

function UserRolesTab({ userId }: { userId: string }) {
  const { t } = useTranslation()
  const scopeLabel = useAssignmentScopeLabel()

  const query = useQuery({
    queryKey: ["users", userId, "roles"],
    queryFn: () =>
      unwrap(
        api.GET("/api/v1/Users/{id}/roles", {
          params: { path: { id: userId } },
        })
      ),
  })

  const columns: ColumnDef<Schemas["UserRoleDto"], unknown>[] = [
    {
      id: "roleName",
      accessorFn: (row) => row.roleName ?? "",
      header: t("common.role"),
      meta: { label: t("common.role"), covers: ["roleCode"] },
      cell: ({ row }) => (
        <RecordLink
          href={roleHref(row.original.roleId)}
          className="min-w-0 text-start"
        >
          <p className="truncate font-medium">{row.original.roleName}</p>
          <p className="truncate text-xs text-muted-foreground">
            {row.original.roleCode}
          </p>
        </RecordLink>
      ),
    },
    {
      // A deleted application is named and marked deleted, so its row is not
      // read as platform-wide.
      id: "applicationName",
      accessorFn: (row) => scopeLabel(row) ?? "",
      filterFn: "faceted",
      header: t("nav.applications"),
      meta: {
        label: t("nav.applications"),
        filterVariant: "faceted",
        covers: ["applicationIsDeleted"],
      },
      cell: ({ row }) => (
        <span className="text-sm text-muted-foreground">
          {scopeLabel(row.original) ?? "—"}
        </span>
      ),
    },
    {
      id: "status",
      accessorFn: (row) => (row.isActive ? "active" : "inactive"),
      filterFn: "faceted",
      header: t("common.status"),
      meta: {
        label: t("common.status"),
        covers: ["isActive"],
        filterVariant: "faceted",
        filterOptions: [
          { value: "active", label: t("common.active") },
          { value: "inactive", label: t("common.inactive") },
        ],
      },
      cell: ({ row }) => (
        <Badge variant={row.original.isActive ? "default" : "secondary"}>
          {row.original.isActive ? t("common.active") : t("common.inactive")}
        </Badge>
      ),
    },
    {
      id: "expiresAt",
      accessorFn: (row) => row.expiresAt ?? "",
      header: t("common.expiresAt"),
      meta: { label: t("common.expiresAt") },
      cell: ({ row }) => (
        <span className="text-sm text-muted-foreground">
          {formatDateTime(row.original.expiresAt)}
        </span>
      ),
    },
    {
      id: "createdAt",
      accessorFn: (row) => row.createdAt ?? "",
      header: t("common.createdAt"),
      meta: { label: t("common.createdAt") },
      cell: ({ row }) => (
        <span className="text-sm text-muted-foreground">
          {formatDateTime(row.original.createdAt)}
        </span>
      ),
    },
  ]

  // The roles held through organizations below the user's own: read-only,
  // each linking to the organization where it is removed.
  return (
    <div className="flex flex-col gap-6">
      <DataTable
        tableId="user-roles"
        globalSearch
        columns={columns}
        data={query.data ?? []}
        isLoading={query.isLoading}
        error={query.isError ? query.error : undefined}
        onRetry={() => query.refetch()}
        enableRowDetail={false}
      />
      <OrganizationHeldRoles userId={userId} />
    </div>
  )
}

function UserPermissionsTab({ userId }: { userId: string }) {
  const { t } = useTranslation()
  const scopeLabel = useAssignmentScopeLabel()

  const query = useQuery({
    queryKey: ["users", userId, "permissions"],
    queryFn: () =>
      unwrap(
        api.GET("/api/v1/Users/{id}/permissions", {
          params: { path: { id: userId } },
        })
      ),
  })

  const columns: ColumnDef<Schemas["UserPermissionDto"], unknown>[] = [
    {
      id: "permissionName",
      accessorFn: (row) => row.permissionName ?? "",
      header: t("nav.permissions"),
      meta: { label: t("nav.permissions"), covers: ["permissionCode"] },
      cell: ({ row }) => (
        <RecordLink
          href={permissionHref(row.original.permissionId)}
          className="min-w-0 text-start"
        >
          <p className="truncate font-medium">{row.original.permissionName}</p>
          <p className="truncate text-xs text-muted-foreground">
            {row.original.permissionCode}
          </p>
        </RecordLink>
      ),
    },
    {
      // A deleted application is named and marked deleted, so its row is not
      // read as platform-wide.
      id: "applicationName",
      accessorFn: (row) => scopeLabel(row) ?? "",
      filterFn: "faceted",
      header: t("nav.applications"),
      meta: {
        label: t("nav.applications"),
        filterVariant: "faceted",
        covers: ["applicationIsDeleted"],
      },
      cell: ({ row }) => (
        <span className="text-sm text-muted-foreground">
          {scopeLabel(row.original) ?? "—"}
        </span>
      ),
    },
    {
      id: "status",
      accessorFn: (row) => (row.isActive ? "active" : "inactive"),
      filterFn: "faceted",
      header: t("common.status"),
      meta: {
        label: t("common.status"),
        covers: ["isActive"],
        filterVariant: "faceted",
        filterOptions: [
          { value: "active", label: t("common.active") },
          { value: "inactive", label: t("common.inactive") },
        ],
      },
      cell: ({ row }) => (
        <Badge variant={row.original.isActive ? "default" : "secondary"}>
          {row.original.isActive ? t("common.active") : t("common.inactive")}
        </Badge>
      ),
    },
    {
      id: "expiresAt",
      accessorFn: (row) => row.expiresAt ?? "",
      header: t("common.expiresAt"),
      meta: { label: t("common.expiresAt") },
      cell: ({ row }) => (
        <span className="text-sm text-muted-foreground">
          {formatDateTime(row.original.expiresAt)}
        </span>
      ),
    },
  ]

  return (
    <DataTable
      tableId="user-perms"
      globalSearch
      columns={columns}
      data={query.data ?? []}
      isLoading={query.isLoading}
      error={query.isError ? query.error : undefined}
      onRetry={() => query.refetch()}
      enableRowDetail={false}
    />
  )
}

function UserAuditLogsTab({ userId }: { userId: string }) {
  const { hasPermission } = useAuth()
  const canExport = hasPermission(PERMISSIONS.auditLogs.export)
  const {
    pageIndex: page,
    pageSize,
    sorting,
    filters,
    setPageIndex: setPage,
    setPageSize,
    setSorting,
    setFilters,
  } = useListUrlState(USER_AUDIT_URL_OPTIONS)
  const { sortBy, sortDirection } = toSortParams(sorting)
  const role = filters.role || DEFAULT_PARTICIPANT_ROLE
  const columnFilters: ColumnFiltersState = filters.entityTypes.length
    ? [{ id: "entityType", value: filters.entityTypes }]
    : []
  const onColumnFiltersChange = (next: ColumnFiltersState) =>
    setFilters({
      entityTypes:
        (next.find((filter) => filter.id === "entityType")?.value as
          | string[]
          | undefined) ?? [],
    })

  // One object for the list, the export and the cache key. The person and the
  // side they were on are members of it rather than a side channel, so no
  // caller can send the filters and forget the pin — which on this screen would
  // be one person's page answering with the whole platform's history.
  const queryFilters = React.useMemo(
    () => ({
      ...toAuditLogQuery(filters),
      participantId: userId,
      participantRole: participantRoleParam(role),
    }),
    [filters, userId, role]
  )

  const query = useQuery({
    // Every narrowing is in the key, not only in the request. Without the role
    // "what happened to them" and "what they did" would be one cached query,
    // and switching the control would re-label the previous answer instead of
    // asking again.
    queryKey: [
      "audit-logs",
      { queryFilters, page, pageSize, sortBy, sortDirection },
    ],
    queryFn: () =>
      unwrap(
        api.GET("/api/v1/audit-logs", {
          params: {
            query: {
              pageNumber: page + 1,
              pageSize,
              ...queryFilters,
              sortBy,
              sortDirection,
            },
          },
        })
      ),
  })

  const exportFilters = React.useMemo(
    () => ({ ...queryFilters, sortBy, sortDirection }),
    [queryFilters, sortBy, sortDirection]
  )

  return (
    <div className="flex flex-col gap-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <AuditParticipantFilter
          value={role}
          // `setFilters` returns to page one on its own, which is what a change
          // of question needs: page four of the old answer means nothing in the
          // new one.
          onChange={(next) => setFilters({ role: next })}
        />
        {canExport ? (
          <AuditLogExportMenu
            filters={exportFilters}
            totalCount={toNumber(query.data?.totalCount)}
          />
        ) : null}
      </div>
      <AuditLogFilterRow filters={filters} onChange={setFilters} />
      <ActorBoundaryNotice role={role} />
      <AuditLogTable
        tableId="user-audit"
        defaultHidden={role === "subject" ? SUBJECT_HIDDEN : NOTHING_HIDDEN}
        serverFiltered={TAB_SERVER_FILTERED}
        data={query.data?.logs ?? []}
        isLoading={query.isLoading}
        error={query.isError ? query.error : undefined}
        onRetry={() => query.refetch()}
        columnFilters={columnFilters}
        onColumnFiltersChange={onColumnFiltersChange}
        sorting={sorting}
        onSortingChange={setSorting}
        pagination={{
          pageIndex: page,
          pageSize,
          pageCount: toNumber(query.data?.totalPages),
          totalCount: toNumber(query.data?.totalCount),
          onPageChange: setPage,
          onPageSizeChange: setPageSize,
        }}
      />
    </div>
  )
}

type ResetProof = "proof" | "passkey-proof" | "own-factor"

/**
 * Whether the signed-in administrator has an enabled second factor of their own:
 * the self-only status answers a count, or null without one. When a read fails,
 * the answer is yes: the "Confirm it's you" window is still a way forward, with
 * its own way out, and the next refusal asks again.
 */
async function ownProofForReset(): Promise<ResetProof> {
  try {
    const { data, error } = await api.GET("/api/v1/auth/2fa/status")
    if (error || data?.recoveryCodesRemaining != null) return "proof"
    // No authenticator app: a qualifying factor is then a passkey, which only itself proves.
    const me = await api.GET("/api/v1/Users/me")
    if (me.error || !me.data) return "proof"
    return me.data.qualifyingMfa === true ? "passkey-proof" : "own-factor"
  } catch {
    return "proof"
  }
}

export function UserDetailPage() {
  const { t } = useTranslation()
  const { id } = useParams<{ id: string }>()
  const userId = id as string
  const navigate = useNavigate()
  const queryClient = useQueryClient()
  const { hasPermission, user: signedInUser } = useAuth()

  const canUpdate = hasPermission(PERMISSIONS.users.update)
  const profileImage = useProfileImage(userId)
  const canDelete = hasPermission(PERMISSIONS.users.delete)
  const canManageRoles = hasPermission(PERMISSIONS.users.manageRoles)
  const canManagePerms = hasPermission(PERMISSIONS.users.managePermissions)
  const canManage = hasPermission(PERMISSIONS.users.manage)
  const canReadAudit = hasPermission(PERMISSIONS.auditLogs.read)
  // Never on one's own account: an administrator who lost the factor asks
  // another one (the server refuses it too).
  const canResetTwoFactor =
    hasPermission(PERMISSIONS.users.resetTwoFactor) &&
    signedInUser?.id !== userId
  const [activeTab, setActiveTab] = useTabParam(
    canReadAudit ? USER_DETAIL_TABS_WITH_AUDIT : USER_DETAIL_TABS
  )

  const [formOpen, setFormOpen] = React.useState(false)
  const [rolesOpen, setRolesOpen] = React.useState(false)
  const [permsOpen, setPermsOpen] = React.useState(false)
  const [lockOpen, setLockOpen] = React.useState(false)
  const [lockReason, setLockReason] = React.useState("")
  const [deactivateOpen, setDeactivateOpen] = React.useState(false)
  const [deleteOpen, setDeleteOpen] = React.useState(false)
  const [verifyEmailOpen, setVerifyEmailOpen] = React.useState(false)
  const [resetTwoFactorOpen, setResetTwoFactorOpen] = React.useState(false)
  // A second reset would be refused (nothing left to reset): set synchronously,
  // before the button re-renders disabled.
  const resettingTwoFactor = React.useRef(false)
  // The reset needs the administrator's own recent two-step proof. The "Confirm
  // it's you" window takes it where they stand, from someone who has a second
  // factor to prove with; one who has none is sent to set it up first — never a
  // dialog with no way forward.
  // It carries the account the administrator confirmed (REVIEW-FIXES 152 F24):
  // this page stays mounted from one account to the next, and a proof given after
  // Back resets only that account, or asks for the confirmation again.
  const [resetNeeds, setResetNeeds] = React.useState<{ kind: ResetProof; userId: string }>()

  const detailQuery = useQuery({
    queryKey: ["users", userId],
    enabled: Boolean(userId),
    queryFn: () =>
      unwrap(
        api.GET("/api/v1/Users/{id}", { params: { path: { id: userId } } })
      ),
  })
  const user: UserDto | undefined = detailQuery.data

  const { statusAction, accountTypeMutation, deleteMutation, welcomeMutation } = useUserActions({
    onStatusChanged: () => {
      setLockOpen(false)
      setLockReason("")
      setDeactivateOpen(false)
    },
    onDeleted: () => {
      setDeleteOpen(false)
      void navigate("/users")
    },
  })

  const sendPasswordReset = useMutation({
    mutationFn: async () => {
      // An administrator's request (S13, D7): users.manage, no bot check, and the
      // link goes to the account's own address, never to the administrator.
      const { error } = await api.POST("/api/v1/Users/{id}/password-reset", {
        params: { path: { id: user?.id ?? "" } },
      })
      if (error) throw error
    },
    onSuccess: () => toast.success(t("users.passwordResetSent")),
    onError: (error) => toast.error(getErrorMessage(error)),
  })

  // The server decides — the actor's own session, what the actor's authority
  // covers, whether there is anything to reset — so every refusal closes the
  // dialog: with its sentence, or with the next step when the actor's own
  // sign-in is what is missing.
  const resetTwoFactor = useMutation({
    // The account the confirmation named, never whichever one the page shows now.
    mutationFn: async (targetId: string) => {
      const { error } = await api.POST("/api/v1/Users/{id}/two-factor/reset", {
        params: { path: { id: targetId } },
      })
      if (error) throw error
    },
    onSuccess: () => toast.success(t("users.resetTwoFactorSuccess")),
    onError: async (error, targetId) => {
      if (getErrorCodes(error).includes("Auth.ReauthenticationRequired")) {
        setResetNeeds({ kind: await ownProofForReset(), userId: targetId })
        return
      }
      toast.error(getErrorMessage(error))
    },
    onSettled: (_data, _error, targetId) => {
      setResetTwoFactorOpen(false)
      void queryClient.invalidateQueries({ queryKey: ["users", targetId] })
    },
  })

  const statusKey = userStatusMeta(user?.status).key
  const isLocked = statusKey === "locked"
  const isInactive = statusKey === "inactive"
  const displayName =
    user?.displayName ||
    fullName(user?.firstName, user?.lastName, user?.email ?? "")
  // Each account action shows only when the API would accept it from this
  // administrator (the account's allowed actions): hidden, not disabled.
  const allows = (action: Parameters<typeof allowsAction>[1]) =>
    allowsAction(user, action)
  // The reset also follows the server's answer for this account: never the
  // system account, and never one holding platform permissions this
  // administrator lacks, which the server refuses after the dialog.
  const offersResetTwoFactor = canResetTwoFactor && allows("resetTwoFactor")
  // The account the page shows now, and whether it offers the reset there. A proof
  // hands back in the window's render that it started in, which the page may have
  // left since (REVIEW-FIXES 152 F35): the hand-back reads these when it lands.
  const shownRef = React.useRef({ userId, offersReset: offersResetTwoFactor })
  React.useEffect(() => {
    shownRef.current = { userId, offersReset: offersResetTwoFactor }
  }, [userId, offersResetTwoFactor])
  // Absent on an API from before account types: nothing to show, nowhere to move.
  const accountType = accountTypeOf(user)
  const moveTo = accountType && otherAccountType(accountType)
  const userActions: PageAction[] = [
    ...(canUpdate && allows("update")
      ? [
          {
            id: "edit",
            label: t("common.edit"),
            icon: Pencil,
            variant: "default" as const,
            onAction: () => setFormOpen(true),
          },
        ]
      : []),
    ...(canManageRoles
      ? [
          {
            id: "roles",
            label: t("users.manageRoles"),
            icon: ShieldCheck,
            onAction: () => setRolesOpen(true),
          },
        ]
      : []),
    ...(canManagePerms
      ? [
          {
            id: "permissions",
            label: t("users.managePermissions"),
            icon: KeyRound,
            onAction: () => setPermsOpen(true),
          },
        ]
      : []),
    ...(moveTo && canUpdate && allows(moveAction(moveTo))
      ? [
          {
            id: "account-type",
            label: t(`users.moveTo.${moveTo}`),
            icon: ArrowRightLeft,
            pending: accountTypeMutation.isPending,
            onAction: () =>
              accountTypeMutation.mutate({ id: userId, accountType: moveTo }),
          },
        ]
      : []),
    ...(hasPermission(PERMISSIONS.users.create) && awaitsWelcome(user)
      ? [
          {
            id: "welcome",
            label: t("users.resendWelcome"),
            icon: Send,
            pending: welcomeMutation.isPending,
            onAction: () => welcomeMutation.mutate(userId),
          },
        ]
      : []),
    ...(canManage
      ? [
          {
            id: "password-reset",
            label: t("users.sendPasswordReset"),
            icon: Mail,
            pending: sendPasswordReset.isPending,
            onAction: () => sendPasswordReset.mutate(),
          },
          ...(!user?.emailConfirmed
            ? [
                {
                  id: "verify-email",
                  label: t("users.resendConfirmation"),
                  icon: MailCheck,
                  onAction: () => setVerifyEmailOpen(true),
                },
              ]
            : []),
          ...(isLocked
            ? allows("unlock")
              ? [
                  {
                    id: "unlock",
                    label: t("users.unlock"),
                    icon: LockKeyholeOpen,
                    pending: statusAction.isPending,
                    onAction: () =>
                      statusAction.mutate({ id: userId, action: "unlock" }),
                  },
                ]
              : []
            : allows("lock")
              ? [
                  {
                    id: "lock",
                    label: t("users.lock"),
                    icon: LockKeyhole,
                    pending: statusAction.isPending,
                    onAction: () => setLockOpen(true),
                  },
                ]
              : []),
          ...(isInactive
            ? allows("activate")
              ? [
                  {
                    id: "activate",
                    label: t("users.activate"),
                    icon: UserCheck,
                    pending: statusAction.isPending,
                    onAction: () =>
                      statusAction.mutate({ id: userId, action: "activate" }),
                  },
                ]
              : []
            : allows("deactivate")
              ? [
                  {
                    id: "deactivate",
                    label: t("users.deactivate"),
                    icon: UserX,
                    pending: statusAction.isPending,
                    onAction: () => setDeactivateOpen(true),
                  },
                ]
              : []),
        ]
      : []),
    ...(canDelete && allows("delete")
      ? [
          {
            id: "delete",
            label: t("common.delete"),
            icon: Trash2,
            variant: "destructive" as const,
            pending: deleteMutation.isPending,
            onAction: () => setDeleteOpen(true),
          },
        ]
      : []),
  ]

  usePageBreadcrumb(user ? displayName : undefined)

  return (
    <div className="flex flex-col gap-6">
      {detailQuery.isLoading || !user ? (
        <Skeleton className="h-20 w-full" />
      ) : (
        <>
          <PageHeader
            title={displayName}
            description={user.email}
            leading={
              canUpdate && allows("profileImage") ? (
                <AvatarMenu
                  frame="photo"
                  src={user.profileImageUrl}
                  name={displayName}
                  size="xl"
                  onChange={profileImage.onChange}
                  onRemove={profileImage.onRemove}
                  pending={profileImage.pending}
                />
              ) : (
                <EntityAvatar
                  src={user.profileImageUrl}
                  name={displayName}
                  size="xl"
                />
              )
            }
            actions={
              <PageActionSurface
                actions={userActions}
                label={t("common.actions")}
              />
            }
          />
          <DetailList
            items={[
              {
                label: t("common.status"),
                value: (
                  <Badge variant={userStatusMeta(user.status).variant}>
                    {t(`common.${userStatusMeta(user.status).key}`)}
                  </Badge>
                ),
              },
              ...(accountType
                ? [
                    {
                      label: t("users.accountType"),
                      value: t(`users.accountTypes.${accountType}`),
                    },
                  ]
                : []),
              {
                label: t("users.emailConfirmed"),
                value: user.emailConfirmed ? t("common.yes") : t("common.no"),
              },
              {
                label: t("users.phoneConfirmed"),
                value: user.phoneConfirmed ? t("common.yes") : t("common.no"),
              },
              {
                label: t("users.twoFactor"),
                // The reset is offered whatever the flag says: the flag is one of
                // two sources of truth, and the server resets either. Which
                // factor, and whether it counts for a two-factor policy, apart
                // (S24, FA12): the emailed code never does.
                value: (
                  <span className="flex flex-wrap items-center gap-2">
                    {twoFactorSummary(user, t)}
                    {offersResetTwoFactor ? (
                      <Button
                        variant="outline"
                        size="sm"
                        onClick={() => setResetTwoFactorOpen(true)}
                      >
                        {t("users.resetTwoFactor")}
                      </Button>
                    ) : null}
                  </span>
                ),
              },
              { label: t("users.phoneNumber"), value: user.phoneNumber },
              {
                label: t("users.preferredLanguage"),
                value: user.preferredLanguage,
              },
              { label: t("users.timeZone"), value: user.timeZone },
              {
                label: t("users.lastLogin"),
                value: formatDateTime(user.lastLoginAt),
              },
              { label: t("users.lastLoginIp"), value: user.lastLoginIp },
              {
                label: t("users.failedLoginAttempts"),
                value: toNumber(user.failedLoginAttempts),
              },
              {
                label: t("users.lockoutEnd"),
                value: formatDateTime(user.lockoutEnd),
              },
              {
                label: t("users.passwordChangedAt"),
                value: formatDateTime(user.passwordChangedAt),
              },
              {
                label: t("users.passwordExpires"),
                value: formatDateTime(user.passwordExpiresUtc),
              },
              {
                label: t("users.mustChangePassword"),
                value: user.mustChangePassword
                  ? t("common.yes")
                  : t("common.no"),
              },
              {
                label: t("common.createdAt"),
                value: formatDateTime(user.createdAt),
              },
              { label: t("common.createdBy"), value: user.createdByName },
              {
                label: t("common.modifiedAt"),
                value: formatDateTime(user.modifiedAt),
              },
              { label: t("common.modifiedBy"), value: user.modifiedByName },
            ]}
          />
        </>
      )}

      <Tabs value={activeTab} onValueChange={setActiveTab}>
        <TabsList>
          <TabsTrigger value="organizations">
            {t("nav.organizations")}
          </TabsTrigger>
          <TabsTrigger value="applications">
            {t("nav.applications")}
          </TabsTrigger>
          <TabsTrigger value="roles">{t("nav.roles")}</TabsTrigger>
          <TabsTrigger value="permissions">{t("nav.permissions")}</TabsTrigger>
          {canReadAudit ? (
            <TabsTrigger value="audit">{t("nav.auditLogs")}</TabsTrigger>
          ) : null}
        </TabsList>
        <TabsContent value="organizations" className="mt-4">
          <UserOrganizationsTab userId={userId} />
        </TabsContent>
        <TabsContent value="applications" className="mt-4">
          <UserApplicationsTab userId={userId} />
        </TabsContent>
        <TabsContent value="roles" className="mt-4">
          <UserRolesTab userId={userId} />
        </TabsContent>
        <TabsContent value="permissions" className="mt-4">
          <UserPermissionsTab userId={userId} />
        </TabsContent>
        {canReadAudit ? (
          <TabsContent value="audit" className="mt-4">
            <UserAuditLogsTab userId={userId} />
          </TabsContent>
        ) : null}
      </Tabs>

      {user ? (
        <UserFormDialog
          open={formOpen}
          onOpenChange={setFormOpen}
          user={user}
        />
      ) : null}
      {user && rolesOpen ? (
        <UserRolesDialog
          open={rolesOpen}
          onOpenChange={setRolesOpen}
          user={user}
        />
      ) : null}
      {user && permsOpen ? (
        <UserPermissionsDialog
          open={permsOpen}
          onOpenChange={setPermsOpen}
          user={user}
        />
      ) : null}
      {user && !user.emailConfirmed ? (
        <VerifyEmailDialog
          open={verifyEmailOpen}
          onOpenChange={setVerifyEmailOpen}
          userId={userId}
          email={user.email ?? ""}
          onVerified={() =>
            void queryClient.invalidateQueries({ queryKey: ["users"] })
          }
        />
      ) : null}

      <ConfirmDialog
        open={deactivateOpen}
        onOpenChange={setDeactivateOpen}
        title={t("users.deactivateTitle")}
        description={t("users.deactivateBody", { name: displayName })}
        confirmLabel={t("users.deactivate")}
        destructive
        loading={statusAction.isPending}
        onConfirm={() =>
          statusAction.mutate({ id: userId, action: "deactivate" })
        }
      />

      <ConfirmDialog
        open={lockOpen}
        onOpenChange={(open) => {
          setLockOpen(open)
          if (!open) setLockReason("")
        }}
        title={t("users.lockTitle")}
        confirmLabel={t("users.lock")}
        destructive
        loading={statusAction.isPending}
        onConfirm={() =>
          statusAction.mutate({
            id: userId,
            action: "lock",
            reason: lockReason,
          })
        }
      >
        <Field>
          <FieldLabel htmlFor="lock-reason">{t("users.lockReason")}</FieldLabel>
          <Input
            id="lock-reason"
            value={lockReason}
            onChange={(e) => setLockReason(e.target.value)}
            placeholder={t("users.lockReasonPlaceholder")}
          />
        </Field>
      </ConfirmDialog>

      {canResetTwoFactor ? (
        <ConfirmDialog
          open={resetTwoFactorOpen}
          onOpenChange={setResetTwoFactorOpen}
          title={t("users.resetTwoFactorTitle")}
          description={t("users.resetTwoFactorDescription", {
            name: displayName,
          })}
          confirmLabel={t("users.resetTwoFactorConfirm")}
          destructive
          loading={resetTwoFactor.isPending}
          onConfirm={() => {
            if (resettingTwoFactor.current) return
            resettingTwoFactor.current = true
            resetTwoFactor.mutate(userId, {
              onSettled: () => {
                resettingTwoFactor.current = false
              },
            })
          }}
        />
      ) : null}

      <ReauthenticateDialog
        open={resetNeeds?.kind === "proof" || resetNeeds?.kind === "passkey-proof"}
        passkey={resetNeeds?.kind === "passkey-proof"}
        onOpenChange={(open) => {
          if (!open) setResetNeeds(undefined)
        }}
        description={t("users.resetTwoFactorNeedsRecentSignIn")}
        signInAgainBody={t("auth.reauthenticateActBody")}
        onProved={() => {
          const confirmed = resetNeeds?.userId
          setResetNeeds(undefined)
          // The account the administrator confirmed, while the page shows it when the proof
          // lands (F24, F35); after Back or Forward to another account, that account's own
          // confirmation first, which names it, and only where the page offers the reset: on
          // one's own page it would wait, unseen, for the next account opened (F35).
          const shown = shownRef.current
          if (confirmed === shown.userId) resetTwoFactor.mutate(confirmed)
          else if (shown.offersReset) setResetTwoFactorOpen(true)
        }}
      />

      <ConfirmDialog
        open={resetNeeds?.kind === "own-factor"}
        onOpenChange={(open) => {
          if (!open) setResetNeeds(undefined)
        }}
        title={t("users.resetTwoFactorNeedsOwnFactorTitle")}
        description={t("users.resetTwoFactorNeedsOwnFactor")}
        confirmLabel={t("users.resetTwoFactorOpenSecurity")}
        onConfirm={() => {
          setResetNeeds(undefined)
          void navigate("/profile?tab=security")
        }}
      />

      <ConfirmDialog
        open={deleteOpen}
        onOpenChange={setDeleteOpen}
        title={t("users.deleteTitle")}
        description={t("users.deleteBody", { name: displayName })}
        confirmLabel={t("common.delete")}
        destructive
        loading={deleteMutation.isPending}
        onConfirm={() => deleteMutation.mutate(userId)}
      />
    </div>
  )
}

/**
 * The account's second factor as an administrator reads it (S24, FA12): which one —
 * the authenticator app or the emailed code, and the passkeys (S20) — and whether
 * it counts for a two-factor policy, which the app and a passkey do. The account
 * flag alone answers when the API does not say which (an older build).
 */
function twoFactorSummary(
  user: {
    twoFactorEnabled?: boolean | null
    totpEnabled?: boolean | null
    emailCodeEnabled?: boolean | null
    qualifyingMfa?: boolean | null
    passkeyCount?: number | string | null
  },
  t: (key: string, options?: Record<string, unknown>) => string
): string {
  // Whether it counts is the server's answer (qualifyingMfa), never derived here.
  const standing =
    user.qualifyingMfa === true
      ? t("users.twoFactorQualifies")
      : t("users.twoFactorDoesNotQualify")
  // FA12: the passkey leg, only where the account holds one; the line of an
  // account without one reads as it always did.
  const passkeys = toNumber(user.passkeyCount ?? 0)
  const factor =
    user.totpEnabled === true
      ? t("users.twoFactorAuthenticatorApp")
      : user.emailCodeEnabled === true
        ? t("users.twoFactorEmailCode")
        : null
  if (passkeys > 0) {
    const leg = t("users.twoFactorPasskeys", { n: passkeys })
    return `${factor ? `${factor} · ` : ""}${leg} · ${standing}`
  }
  if (factor) return `${factor} · ${standing}`
  return user.twoFactorEnabled ? t("common.enabled") : t("common.disabled")
}

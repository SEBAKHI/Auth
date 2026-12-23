import {
  keepPreviousData,
  useQuery,
  useQueryClient,
} from "@tanstack/react-query"
import type { ColumnDef } from "@tanstack/react-table"
import { MoreHorizontal, Plus, UsersRound } from "lucide-react"
import * as React from "react"
import { useTranslation } from "react-i18next"
import { Link } from "react-router-dom"

import { ConfirmDialog } from "@authsystem/ui/common/confirm-dialog"
import { SearchInput } from "@authsystem/ui/common/search-input"
import { PageHeader } from "@authsystem/ui/common/page-header"
import { RecordLink } from "@authsystem/ui/common/record-link"
import { avatarColumn } from "@authsystem/ui/data-table/columns"
import { DataTable } from "@authsystem/ui/data-table/data-table"
import { Badge } from "@authsystem/ui/badge"
import { Button } from "@authsystem/ui/button"
import {
  DropdownMenu,
  DropdownMenuContent,
  DropdownMenuGroup,
  DropdownMenuItem,
  DropdownMenuSeparator,
  DropdownMenuTrigger,
} from "@authsystem/ui/dropdown-menu"
import { Field, FieldLabel } from "@authsystem/ui/field"
import { Input } from "@authsystem/ui/input"
import { Switch } from "@authsystem/ui/switch"
import { Tabs, TabsContent, TabsList, TabsTrigger } from "@authsystem/ui/tabs"
import { api } from "@authsystem/api/client"
import {
  collectAllPages,
  toSortParams,
  unwrap,
  toNumber,
} from "@authsystem/api/helpers"
import { useAuth } from "@authsystem/auth/auth-context"
import { PERMISSIONS } from "@/lib/constants"
import { userHref } from "@/lib/record-hrefs"
import {
  formatDateTime,
  fullName,
  numberLocale,
  userStatusMeta,
} from "@authsystem/ui/format"
import { useDebouncedValue } from "@authsystem/ui/hooks/use-debounced-value"
import { useListUrlState } from "@authsystem/ui/hooks/use-search-query"
import type { Schemas } from "@authsystem/api/types"
import {
  ACCOUNT_TYPE_CODES,
  ACCOUNT_TYPES,
  accountTypeOf,
  moveAction,
  otherAccountType,
  type AccountTypeKey,
} from "./account-type"
import { allowsAction, awaitsWelcome, useUserActions } from "./use-user-actions"
import { USERS_TABLE_ID, useUserListViews } from "./use-user-list-views"
import { UserFilterBar } from "./user-filter-bar"
import {
  effectiveUserFilters,
  toUserQuery,
  USERS_LIST_URL_OPTIONS,
} from "./user-filters"
import { UserFormDialog } from "./user-form-dialog"
import { UserPermissionsDialog } from "./user-permissions-dialog"
import { UserRolesDialog } from "./user-roles-dialog"
import { UserViewsMenu } from "./user-views-menu"

type UserDto = Schemas["UserDto"]

/** The names where the API sends them; an older one sends the codes alone. */
function roleNames(user: UserDto): string[] {
  return user.roleNames ?? user.roles ?? []
}

/** How many roles a row spells out before it counts the rest. */
const ROLES_IN_ROW = 2

function RoleBadges({ names }: { names: string[] }) {
  if (names.length === 0) {
    return <span className="text-sm text-muted-foreground">—</span>
  }
  const rest = names.slice(ROLES_IN_ROW)
  return (
    <div className="flex flex-wrap gap-1">
      {names.slice(0, ROLES_IN_ROW).map((name) => (
        <Badge key={name} variant="outline">
          {name}
        </Badge>
      ))}
      {rest.length > 0 ? (
        <Badge variant="secondary" title={rest.join(", ")}>
          <span aria-hidden>+{rest.length}</span>
          <span className="sr-only">{rest.join(", ")}</span>
        </Badge>
      ) : null}
    </div>
  )
}

const tabCountKey = (type: AccountTypeKey, asked: string) => [
  "users",
  "count",
  type,
  asked,
]

/**
 * What a tab holds under the search and the filters in force. Without it a
 * person looked for in the wrong tab reads as somebody with no account. Only the
 * tab that is not open is asked about: the open one's list writes its own total
 * here, and a search over a million accounts is not worth running twice.
 */
function useTabCount(
  type: AccountTypeKey,
  open: AccountTypeKey,
  /** What the count depends on, as one string: the search and the filters. */
  asked: string,
  requestPage: (
    pageNumber: number,
    size: number,
    accountType: Schemas["AccountType"]
  ) => Promise<Schemas["PagedUsersDto"]>
) {
  return useQuery({
    queryKey: tabCountKey(type, asked),
    enabled: type !== open,
    // The number stays up while the next one is counted, so the tabs do not
    // shrink and grow at every letter of a search.
    placeholderData: keepPreviousData,
    queryFn: async () =>
      toNumber((await requestPage(1, 1, ACCOUNT_TYPE_CODES[type])).totalCount),
  })
}

export function UsersPage() {
  const { t } = useTranslation()
  const { hasPermission } = useAuth()

  const {
    pageIndex: page,
    pageSize,
    search: searchInput,
    sorting,
    filters: urlFilters,
    setSearch: setSearchInput,
    setPageIndex: setPage,
    setPageSize,
    setSorting,
    setFilters,
  } = useListUrlState(USERS_LIST_URL_OPTIONS)
  const search = useDebouncedValue(searchInput)
  const { sortBy, sortDirection } = toSortParams(sorting)

  const [formOpen, setFormOpen] = React.useState(false)
  // Taken from the tab as the form opens and kept: the browser's Back changes the
  // tab behind an open form, and a default that followed it would empty the form.
  const [newAccountType, setNewAccountType] =
    React.useState<AccountTypeKey>("team")
  const [editing, setEditing] = React.useState<UserDto | undefined>()
  const [rolesUser, setRolesUser] = React.useState<UserDto | undefined>()
  const [permsUser, setPermsUser] = React.useState<UserDto | undefined>()
  const [lockUser, setLockUser] = React.useState<UserDto | undefined>()
  const [deactivateUser, setDeactivateUser] = React.useState<
    UserDto | undefined
  >()
  const [lockReason, setLockReason] = React.useState("")
  const [deleteUser, setDeleteUser] = React.useState<UserDto | undefined>()
  const [hardDeleteUser, setHardDeleteUser] = React.useState<
    UserDto | undefined
  >()
  const [hardDeleteConfirm, setHardDeleteConfirm] = React.useState("")

  const canCreate = hasPermission(PERMISSIONS.users.create)
  const canUpdate = hasPermission(PERMISSIONS.users.update)
  const canDelete = hasPermission(PERMISSIONS.users.delete)
  const canManageRoles = hasPermission(PERMISSIONS.users.manageRoles)
  const canManagePerms = hasPermission(PERMISSIONS.users.managePermissions)
  const canManage = hasPermission(PERMISSIONS.users.manage)
  const canPurge = hasPermission(PERMISSIONS.users.purge)

  // What the bar shows is what is asked: both read the same object.
  const filters = effectiveUserFilters(urlFilters, canManage)
  const views = useUserListViews(filters, sorting)
  // One object for the request, its cache key and the export, so the file holds
  // the people the table shows. Serialized, because reading the URL builds a new
  // filters object on every render.
  const filterKey = JSON.stringify(toUserQuery(filters))
  const narrowing = React.useMemo(
    () => JSON.parse(filterKey) as ReturnType<typeof toUserQuery>,
    [filterKey]
  )

  // Every key is written out, not spread: the server ignores one it does not know
  // and answers with everybody, and only a key in sight is held to the schema
  // (query-params.test.ts). One left out here is caught by users-tabs.test.tsx.
  const requestPage = React.useCallback(
    (pageNumber: number, size: number, accountType?: Schemas["AccountType"]) =>
      unwrap(
        api.GET("/api/v1/Users", {
          params: {
            query: {
              pageNumber,
              pageSize: size,
              searchTerm: search || undefined,
              sortBy,
              sortDirection,
              accountType: accountType ?? narrowing.accountType,
              includeDeleted: narrowing.includeDeleted,
              onlyDeleted: narrowing.onlyDeleted,
              status: narrowing.status,
              roleId: narrowing.roleId,
              permissionId: narrowing.permissionId,
              applicationId: narrowing.applicationId,
              organizationId: narrowing.organizationId,
              twoFactorEnabled: narrowing.twoFactorEnabled,
              hasPassword: narrowing.hasPassword,
              neverSignedIn: narrowing.neverSignedIn,
              lastLoginFrom: narrowing.lastLoginFrom,
              lastLoginBefore: narrowing.lastLoginBefore,
              createdFrom: narrowing.createdFrom,
              createdBefore: narrowing.createdBefore,
            },
          },
        })
      ),
    [search, sortBy, sortDirection, narrowing]
  )

  const queryClient = useQueryClient()
  const tab: AccountTypeKey = filters.accountType || "team"
  // The tab is not part of what is asked of both.
  const asked = JSON.stringify([
    search,
    { ...narrowing, accountType: undefined },
  ])
  const query = useQuery({
    queryKey: [
      "users",
      { page, pageSize, search, sortBy, sortDirection, ...narrowing },
    ],
    queryFn: async () => {
      const result = await requestPage(page + 1, pageSize)
      queryClient.setQueryData(
        tabCountKey(tab, asked),
        toNumber(result.totalCount)
      )
      return result
    },
  })

  const counts = {
    team: useTabCount("team", tab, asked, requestPage),
    user: useTabCount("user", tab, asked, requestPage),
  }
  const otherTab: AccountTypeKey = tab === "team" ? "user" : "team"
  // A number held over from the last search is shown, never acted on.
  const otherCount = counts[otherTab].isPlaceholderData
    ? 0
    : (counts[otherTab].data ?? 0)
  const showTab = (next: AccountTypeKey) =>
    setFilters({ accountType: next === "team" ? "" : next })

  const exportAll = React.useCallback(
    () =>
      collectAllPages<UserDto>(async (pageNumber, size) => {
        const result = await requestPage(pageNumber, size)
        return {
          items: result.users ?? [],
          totalCount: toNumber(result.totalCount),
        }
      }),
    [requestPage]
  )

  const {
    statusAction,
    accountTypeMutation,
    deleteMutation,
    hardDeleteMutation,
    welcomeMutation,
  } = useUserActions({
    onStatusChanged: () => {
      setLockUser(undefined)
      setLockReason("")
      setDeactivateUser(undefined)
    },
    onDeleted: () => setDeleteUser(undefined),
    onHardDeleted: () => {
      setHardDeleteUser(undefined)
      setHardDeleteConfirm("")
    },
  })

  const columns: ColumnDef<UserDto, unknown>[] = [
    avatarColumn<UserDto>({
      getSrc: (row) => row.profileImageUrl,
      getName: (row) =>
        row.displayName ||
        fullName(row.firstName, row.lastName, row.email ?? ""),
      covers: ["profileImageUrl"],
    }),
    {
      id: "name",
      accessorFn: (row) =>
        row.displayName ||
        fullName(row.firstName, row.lastName, row.email ?? ""),
      header: t("common.name"),
      meta: {
        label: t("common.name"),
        covers: ["displayName", "firstName", "lastName", "email"],
      },
      cell: ({ row }) => {
        const user = row.original
        const name =
          user.displayName ||
          fullName(user.firstName, user.lastName, user.email ?? "")
        // Deleted accounts have no detail page (operational reads exclude
        // them), so their name is plain text instead of a link.
        if (user.isDeleted) {
          return (
            <p className="truncate font-medium text-muted-foreground">{name}</p>
          )
        }
        return (
          <RecordLink href={userHref(user.id)} className="min-w-0 text-start">
            <p className="truncate font-medium">{name}</p>
          </RecordLink>
        )
      },
    },
    {
      accessorKey: "email",
      header: t("common.email"),
      meta: { label: t("common.email") },
    },
    {
      id: "status",
      accessorFn: (row) =>
        row.isDeleted ? "deleted" : userStatusMeta(row.status).key,
      header: t("common.status"),
      meta: { label: t("common.status"), covers: ["isDeleted"] },
      cell: ({ row }) => {
        if (row.original.isDeleted) {
          return <Badge variant="destructive">{t("users.deletedStatus")}</Badge>
        }
        const meta = userStatusMeta(row.original.status)
        return <Badge variant={meta.variant}>{t(`common.${meta.key}`)}</Badge>
      },
    },
    {
      id: "roles",
      // The API cannot order by a user's roles; offering the header would send a
      // sortBy the endpoint rejects.
      enableSorting: false,
      accessorFn: (row) => roleNames(row).join(", "),
      header: t("users.roles"),
      meta: { label: t("users.roles"), covers: ["roleNames"] },
      cell: ({ row }) => <RoleBadges names={roleNames(row.original)} />,
    },
    {
      id: "lastLoginAt",
      accessorFn: (row) => row.lastLoginAt ?? "",
      header: t("users.lastLogin"),
      meta: { label: t("users.lastLogin") },
      cell: ({ row }) => (
        <span className="text-sm text-muted-foreground">
          {formatDateTime(row.original.lastLoginAt)}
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
    ...[
      {
        id: "actions",
        enableSorting: false,
        enableHiding: false,
        // The row's allowed actions are what this column shows, by offering
        // only them; they are no column, and no detail row, of their own.
        meta: { covers: ["allowedActions"], detailHidden: true },
        header: () => <span className="sr-only">{t("common.actions")}</span>,
        cell: ({ row }) => {
          const user = row.original
          const viewHref = userHref(user.id)
          const statusKey = userStatusMeta(user.status).key
          const isLocked = statusKey === "locked"
          const isInactive = statusKey === "inactive"
          const type = accountTypeOf(user)
          const moveTo = type && otherAccountType(type)
          // Each account action shows only when the API would accept it from
          // this administrator (the row's allowed actions): hidden, not disabled.
          const allows = (action: Parameters<typeof allowsAction>[1]) =>
            allowsAction(user, action)
          const showLock = canManage && !isLocked && allows("lock")
          const showUnlock = canManage && isLocked && allows("unlock")
          const showActivate = canManage && isInactive && allows("activate")
          const showDeactivate =
            canManage && !isInactive && allows("deactivate")
          // A deleted account supports exactly one action: permanent
          // removal, which takes a permission of its own.
          if (user.isDeleted) {
            if (!canPurge || !allows("permanentDelete")) return null
            return (
              <div className="text-end">
                <DropdownMenu>
                  <DropdownMenuTrigger asChild>
                    <Button
                      variant="ghost"
                      size="icon-sm"
                      aria-label={t("common.actions")}
                    >
                      <MoreHorizontal />
                    </Button>
                  </DropdownMenuTrigger>
                  <DropdownMenuContent align="end" className="w-48">
                    <DropdownMenuGroup>
                      <DropdownMenuItem
                        variant="destructive"
                        onClick={() => {
                          setHardDeleteConfirm("")
                          setHardDeleteUser(user)
                        }}
                      >
                        {t("users.hardDelete")}
                      </DropdownMenuItem>
                    </DropdownMenuGroup>
                  </DropdownMenuContent>
                </DropdownMenu>
              </div>
            )
          }
          return (
            <div className="text-end">
              <DropdownMenu>
                <DropdownMenuTrigger asChild>
                  <Button
                    variant="ghost"
                    size="icon-sm"
                    aria-label={t("common.actions")}
                  >
                    <MoreHorizontal />
                  </Button>
                </DropdownMenuTrigger>
                <DropdownMenuContent align="end" className="w-48">
                  <DropdownMenuGroup>
                    {viewHref ? (
                      <DropdownMenuItem asChild>
                        <Link to={viewHref}>{t("common.view")}</Link>
                      </DropdownMenuItem>
                    ) : null}
                    {canUpdate && allows("update") ? (
                      <DropdownMenuItem
                        onClick={() => {
                          setEditing(user)
                          setFormOpen(true)
                        }}
                      >
                        {t("common.edit")}
                      </DropdownMenuItem>
                    ) : null}
                    {canManageRoles ? (
                      <DropdownMenuItem onClick={() => setRolesUser(user)}>
                        {t("users.manageRoles")}
                      </DropdownMenuItem>
                    ) : null}
                    {canManagePerms ? (
                      <DropdownMenuItem onClick={() => setPermsUser(user)}>
                        {t("users.managePermissions")}
                      </DropdownMenuItem>
                    ) : null}
                    {canCreate && awaitsWelcome(user) ? (
                      <DropdownMenuItem
                        onClick={() =>
                          user.id && welcomeMutation.mutate(user.id)
                        }
                      >
                        {t("users.resendWelcome")}
                      </DropdownMenuItem>
                    ) : null}
                    {moveTo && canUpdate && allows(moveAction(moveTo)) ? (
                      <DropdownMenuItem
                        onClick={() =>
                          user.id &&
                          accountTypeMutation.mutate({
                            id: user.id,
                            accountType: moveTo,
                          })
                        }
                      >
                        {t(`users.moveTo.${moveTo}`)}
                      </DropdownMenuItem>
                    ) : null}
                  </DropdownMenuGroup>
                  {showLock || showUnlock || showActivate || showDeactivate ? (
                    <>
                      <DropdownMenuSeparator />
                      <DropdownMenuGroup>
                        {showUnlock ? (
                          <DropdownMenuItem
                            onClick={() =>
                              user.id &&
                              statusAction.mutate({
                                id: user.id,
                                action: "unlock",
                              })
                            }
                          >
                            {t("users.unlock")}
                          </DropdownMenuItem>
                        ) : null}
                        {showLock ? (
                          <DropdownMenuItem onClick={() => setLockUser(user)}>
                            {t("users.lock")}
                          </DropdownMenuItem>
                        ) : null}
                        {showActivate ? (
                          <DropdownMenuItem
                            onClick={() =>
                              user.id &&
                              statusAction.mutate({
                                id: user.id,
                                action: "activate",
                              })
                            }
                          >
                            {t("users.activate")}
                          </DropdownMenuItem>
                        ) : null}
                        {/* Activating and unlocking restore access, so they act
                            on the click. Deactivating removes it - the account
                            is signed out everywhere - and a row menu is one
                            mis-aimed pointer away from the wrong person. */}
                        {showDeactivate ? (
                          <DropdownMenuItem
                            onClick={() => setDeactivateUser(user)}
                          >
                            {t("users.deactivate")}
                          </DropdownMenuItem>
                        ) : null}
                      </DropdownMenuGroup>
                    </>
                  ) : null}
                  {canDelete && allows("delete") ? (
                    <>
                      <DropdownMenuSeparator />
                      <DropdownMenuGroup>
                        <DropdownMenuItem
                          variant="destructive"
                          onClick={() => setDeleteUser(user)}
                        >
                          {t("common.delete")}
                        </DropdownMenuItem>
                      </DropdownMenuGroup>
                    </>
                  ) : null}
                </DropdownMenuContent>
              </DropdownMenu>
            </div>
          )
        },
      } satisfies ColumnDef<UserDto, unknown>,
    ],
  ]

  return (
    <div className="flex min-h-0 flex-1 flex-col gap-6">
      <PageHeader
        title={t("users.title")}
        description={t("users.subtitle")}
        actions={
          canCreate ? (
            <>
              <Button variant="outline" asChild>
                <Link
                  to={tab === "user" ? "/users/bulk?type=user" : "/users/bulk"}
                >
                  <UsersRound data-icon="inline-start" />
                  {t("users.bulkCreate.open")}
                </Link>
              </Button>
              <Button
                onClick={() => {
                  setEditing(undefined)
                  setNewAccountType(tab)
                  setFormOpen(true)
                }}
              >
                <Plus data-icon="inline-start" />
                {t("users.newUser")}
              </Button>
            </>
          ) : null
        }
      />

      <Tabs
        value={tab}
        onValueChange={(next) => showTab(next as AccountTypeKey)}
        className="min-h-0 flex-1 gap-6"
      >
        <div className="flex flex-wrap items-center justify-between gap-4">
          <TabsList aria-label={t("users.accountType")}>
            {ACCOUNT_TYPES.map((type) => (
              <TabsTrigger key={type} value={type}>
                {t(`users.tabs.${type}`)}{" "}
                {counts[type].data === undefined ? null : (
                  <span className="tabular-nums">
                    {counts[type].data.toLocaleString(numberLocale())}
                  </span>
                )}
              </TabsTrigger>
            ))}
          </TabsList>
          <UserViewsMenu views={views} />
        </div>
        <TabsContent value={tab} className="flex min-h-0 flex-1 flex-col gap-6">
          <div className="flex flex-wrap items-center justify-between gap-4">
            <SearchInput
              value={searchInput}
              onChange={setSearchInput}
              placeholder={t("users.searchPlaceholder")}
              className="w-full max-w-sm"
            />
            {canManage ? (
              <Field orientation="horizontal" className="w-auto">
                <Switch
                  id="show-deleted-users"
                  checked={filters.includeDeleted}
                  onCheckedChange={(checked) =>
                    setFilters({
                      includeDeleted: checked,
                      // "Deleted" is a choice only while they are listed; left
                      // behind, it would come back on its own with the switch.
                      status: filters.status.filter((key) => key !== "deleted"),
                    })
                  }
                />
                <FieldLabel htmlFor="show-deleted-users">
                  {t("users.showDeleted")}
                </FieldLabel>
              </Field>
            ) : null}
          </div>

          <DataTable
            fillHeight
            tableId={USERS_TABLE_ID}
            columnLayout={views.columns}
            onColumnLayoutChange={views.setColumns}
            columns={columns}
            data={query.data?.users ?? []}
            isLoading={query.isLoading || views.settling}
            error={query.isError ? query.error : undefined}
            onRetry={() => query.refetch()}
            onExportAll={exportAll}
            sorting={sorting}
            onSortingChange={setSorting}
            enableRowDetail={false}
            emptyAction={
              // Not on a page past the last one, which is empty while the tab is not.
              toNumber(query.data?.totalCount) === 0 && otherCount > 0 ? (
                <Button
                  variant="outline"
                  size="sm"
                  onClick={() => showTab(otherTab)}
                >
                  {t("users.foundInOther", {
                    tab: t(`users.tabs.${otherTab}`),
                    count: otherCount,
                  })}
                </Button>
              ) : undefined
            }
            toolbarExtras={
              <UserFilterBar filters={filters} onChange={setFilters} />
            }
            pagination={{
              pageIndex: page,
              pageSize,
              pageCount: toNumber(query.data?.totalPages),
              totalCount: toNumber(query.data?.totalCount),
              onPageChange: setPage,
              onPageSizeChange: setPageSize,
            }}
          />
        </TabsContent>
      </Tabs>

      <UserFormDialog
        open={formOpen}
        onOpenChange={setFormOpen}
        user={editing}
        defaultAccountType={newAccountType}
        canAssignRole={canManageRoles && hasPermission(PERMISSIONS.roles.read)}
      />
      {rolesUser ? (
        <UserRolesDialog
          open={Boolean(rolesUser)}
          onOpenChange={(open) => !open && setRolesUser(undefined)}
          user={rolesUser}
        />
      ) : null}
      {permsUser ? (
        <UserPermissionsDialog
          open={Boolean(permsUser)}
          onOpenChange={(open) => !open && setPermsUser(undefined)}
          user={permsUser}
        />
      ) : null}

      <ConfirmDialog
        open={Boolean(deactivateUser)}
        onOpenChange={(open) => !open && setDeactivateUser(undefined)}
        title={t("users.deactivateTitle")}
        description={t("users.deactivateBody", {
          name:
            deactivateUser?.displayName ||
            fullName(
              deactivateUser?.firstName,
              deactivateUser?.lastName,
              deactivateUser?.email ?? ""
            ),
        })}
        confirmLabel={t("users.deactivate")}
        destructive
        loading={statusAction.isPending}
        onConfirm={() =>
          deactivateUser?.id &&
          statusAction.mutate({
            id: deactivateUser.id,
            action: "deactivate",
          })
        }
      />

      <ConfirmDialog
        open={Boolean(lockUser)}
        onOpenChange={(open) => {
          if (!open) {
            setLockUser(undefined)
            setLockReason("")
          }
        }}
        title={t("users.lockTitle")}
        confirmLabel={t("users.lock")}
        destructive
        loading={statusAction.isPending}
        onConfirm={() =>
          lockUser?.id &&
          statusAction.mutate({
            id: lockUser.id,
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

      <ConfirmDialog
        open={Boolean(deleteUser)}
        onOpenChange={(open) => !open && setDeleteUser(undefined)}
        title={t("users.deleteTitle")}
        description={t("users.deleteBody", {
          name:
            deleteUser?.displayName ||
            fullName(
              deleteUser?.firstName,
              deleteUser?.lastName,
              deleteUser?.email ?? ""
            ),
        })}
        confirmLabel={t("common.delete")}
        destructive
        loading={deleteMutation.isPending}
        onConfirm={() => deleteUser?.id && deleteMutation.mutate(deleteUser.id)}
      />

      <ConfirmDialog
        open={Boolean(hardDeleteUser)}
        onOpenChange={(open) => {
          if (!open) {
            setHardDeleteUser(undefined)
            setHardDeleteConfirm("")
          }
        }}
        title={t("users.hardDeleteTitle")}
        description={t("users.hardDeleteBody", {
          name:
            hardDeleteUser?.displayName ||
            fullName(
              hardDeleteUser?.firstName,
              hardDeleteUser?.lastName,
              hardDeleteUser?.email ?? ""
            ),
        })}
        confirmLabel={t("users.hardDelete")}
        destructive
        loading={hardDeleteMutation.isPending}
        confirmDisabled={
          hardDeleteConfirm.trim().toLowerCase() !==
          (hardDeleteUser?.email ?? "").toLowerCase()
        }
        onConfirm={() =>
          hardDeleteUser?.id && hardDeleteMutation.mutate(hardDeleteUser.id)
        }
      >
        <Field>
          <FieldLabel htmlFor="hard-delete-confirm">
            {t("users.hardDeleteConfirmHint", {
              email: hardDeleteUser?.email ?? "",
            })}
          </FieldLabel>
          <Input
            id="hard-delete-confirm"
            value={hardDeleteConfirm}
            onChange={(e) => setHardDeleteConfirm(e.target.value)}
            autoComplete="off"
            spellCheck={false}
          />
        </Field>
      </ConfirmDialog>
    </div>
  )
}

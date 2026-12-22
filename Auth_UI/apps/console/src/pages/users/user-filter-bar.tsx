import { useQuery } from "@tanstack/react-query"
import { ListFilter, X } from "lucide-react"
import * as React from "react"
import { useTranslation } from "react-i18next"

import { api } from "@authsystem/api/client"
import { collectAllPages, toNumber, unwrap } from "@authsystem/api/helpers"
import type { Schemas } from "@authsystem/api/types"
import { useAuth } from "@authsystem/auth/auth-context"
import { Button } from "@authsystem/ui/button"
import { DateRangePicker } from "@authsystem/ui/common/date-range-picker"
import {
  FilterMenu,
  type FilterOption,
} from "@authsystem/ui/common/filter-menu"
import { useApplications } from "@authsystem/ui/hooks/use-applications"

import { PERMISSIONS } from "@/lib/constants"

import {
  hasSecondaryUserFilters,
  hasUserFilters,
  LAST_LOGIN_KEYS,
  NO_USER_FILTERS,
  USER_STATUS_KEYS,
  type LastLoginKey,
  type UserListFilters,
} from "./user-filters"

const LAST_LOGIN_LABELS: Record<LastLoginKey, string> = {
  never: "users.filters.lastLoginNever",
  recent: "users.filters.lastLoginRecent",
  stale: "users.filters.lastLoginStale",
}

/**
 * The users list's filters: the four people reach for in sight, the rest one
 * click away.
 *
 * A filter that is narrowing the list is always on screen, whether or not the
 * rest are: a list that is shorter than expected with nothing to say why reads
 * as missing people.
 */
export function UserFilterBar({
  filters,
  onChange,
}: {
  filters: UserListFilters
  onChange: (next: Partial<UserListFilters>) => void
}) {
  const { t } = useTranslation()
  const { hasPermission } = useAuth()
  const [expanded, setExpanded] = React.useState(false)
  const showSecondary = expanded || hasSecondaryUserFilters(filters)

  return (
    <>
      <FilterMenu
        title={t("common.status")}
        options={[
          ...USER_STATUS_KEYS.map((key) => ({
            value: key,
            label: t(`common.${key}`),
          })),
          ...(filters.includeDeleted
            ? [{ value: "deleted", label: t("users.deletedStatus") }]
            : []),
        ]}
        selected={filters.status}
        onChange={(status) =>
          onChange({ status: status as UserListFilters["status"] })
        }
      />
      {hasPermission(PERMISSIONS.roles.read) || filters.roleId ? (
        <RoleFilter
          value={filters.roleId}
          onChange={(roleId) => onChange({ roleId })}
        />
      ) : null}
      {hasPermission(PERMISSIONS.permissions.read) || filters.permissionId ? (
        <PermissionFilter
          value={filters.permissionId}
          onChange={(permissionId) => onChange({ permissionId })}
        />
      ) : null}
      {hasPermission(PERMISSIONS.applications.read) || filters.applicationId ? (
        <ApplicationFilter
          value={filters.applicationId}
          onChange={(applicationId) => onChange({ applicationId })}
        />
      ) : null}

      {showSecondary ? (
        <>
          {hasPermission(PERMISSIONS.organizations.read) ||
          filters.organizationId ? (
            <OrganizationFilter
              value={filters.organizationId}
              onChange={(organizationId) => onChange({ organizationId })}
            />
          ) : null}
          <FilterMenu
            title={t("users.filters.twoFactor")}
            multiple={false}
            options={[
              { value: "on", label: t("users.filters.twoFactorOn") },
              { value: "off", label: t("users.filters.twoFactorOff") },
            ]}
            selected={filters.twoFactor ? [filters.twoFactor] : []}
            onChange={([value = ""]) =>
              onChange({ twoFactor: value as UserListFilters["twoFactor"] })
            }
          />
          <FilterMenu
            title={t("users.filters.password")}
            multiple={false}
            options={[
              { value: "none", label: t("users.filters.passwordNone") },
              { value: "set", label: t("users.filters.passwordSet") },
            ]}
            selected={filters.password ? [filters.password] : []}
            onChange={([value = ""]) =>
              onChange({ password: value as UserListFilters["password"] })
            }
          />
          <FilterMenu
            title={t("users.filters.lastLogin")}
            multiple={false}
            options={LAST_LOGIN_KEYS.map((key) => ({
              value: key,
              label: t(LAST_LOGIN_LABELS[key]),
            }))}
            selected={filters.lastLogin ? [filters.lastLogin] : []}
            onChange={([value = ""]) =>
              onChange({ lastLogin: value as UserListFilters["lastLogin"] })
            }
          />
          <DateRangePicker
            from={filters.createdFrom || undefined}
            to={filters.createdTo || undefined}
            onChange={({ from, to }) =>
              onChange({ createdFrom: from ?? "", createdTo: to ?? "" })
            }
            name={t("users.filters.created")}
            placeholder={t("users.filters.created")}
            size="sm"
            className="w-auto border-dashed"
          />
        </>
      ) : null}

      {/* Nothing to fold while one of them is narrowing: hiding it would hide why. */}
      {hasSecondaryUserFilters(filters) ? null : (
        <Button
          variant="ghost"
          size="sm"
          aria-expanded={expanded}
          onClick={() => setExpanded((current) => !current)}
        >
          <ListFilter data-icon="inline-start" />
          {expanded ? t("users.filters.fewer") : t("users.filters.more")}
        </Button>
      )}

      {hasUserFilters(filters) ? (
        <Button
          variant="ghost"
          size="sm"
          onClick={() => onChange(NO_USER_FILTERS)}
        >
          {t("users.filters.clearAll")}
          <X data-icon="inline-end" />
        </Button>
      ) : null}
    </>
  )
}

/**
 * A filter by one record. Its choices are fetched when the menu is first opened,
 * or at once when a value is already set, whose name the button has to show.
 * (Applications are the exception: their list is shared and cached.)
 */
function useWanted(value: string) {
  const [opened, setOpened] = React.useState(false)
  return {
    wanted: opened || Boolean(value),
    onOpenChange: (open: boolean) => {
      if (open) setOpened(true)
    },
  }
}

interface RecordFilterProps {
  value: string
  onChange: (value: string) => void
}

function RecordFilter({
  title,
  options,
  query,
  value,
  onChange,
  onOpenChange,
}: RecordFilterProps & {
  title: string
  options: FilterOption[]
  query: { isLoading: boolean; isError: boolean }
  onOpenChange?: (open: boolean) => void
}) {
  return (
    <FilterMenu
      title={title}
      multiple={false}
      options={options}
      loading={query.isLoading}
      error={query.isError}
      selected={value ? [value] : []}
      onChange={([next = ""]) => onChange(next)}
      onOpenChange={onOpenChange}
    />
  )
}

function RoleFilter({ value, onChange }: RecordFilterProps) {
  const { t } = useTranslation()
  const { wanted, onOpenChange } = useWanted(value)
  const query = useQuery({
    queryKey: ["roles", "all"],
    enabled: wanted,
    queryFn: () => unwrap(api.GET("/api/v1/Roles", { params: { query: {} } })),
  })
  return (
    <RecordFilter
      title={t("users.filters.role")}
      options={(query.data ?? []).map((role) => ({
        value: role.id as string,
        label: role.name ?? "",
        description: role.applicationName ?? t("nav.platform"),
      }))}
      query={query}
      value={value}
      onChange={onChange}
      onOpenChange={onOpenChange}
    />
  )
}

function PermissionFilter({ value, onChange }: RecordFilterProps) {
  const { t } = useTranslation()
  const { wanted, onOpenChange } = useWanted(value)
  const query = useQuery({
    queryKey: ["permissions", "all"],
    enabled: wanted,
    queryFn: () =>
      unwrap(api.GET("/api/v1/Permissions", { params: { query: {} } })),
  })
  return (
    <RecordFilter
      title={t("users.filters.permission")}
      options={(query.data ?? []).map((permission) => ({
        value: permission.id as string,
        label: permission.code ?? "",
        description: permission.name ?? undefined,
      }))}
      query={query}
      value={value}
      onChange={onChange}
      onOpenChange={onOpenChange}
    />
  )
}

/** Also narrows the people picker of a role or a permission. */
export function ApplicationFilter({ value, onChange }: RecordFilterProps) {
  const { t } = useTranslation()
  const query = useApplications()
  return (
    <RecordFilter
      title={t("users.filters.application")}
      options={(query.data?.applications ?? []).map((application) => ({
        value: application.id as string,
        label: application.name ?? "",
        description: application.code ?? undefined,
      }))}
      query={query}
      value={value}
      onChange={onChange}
    />
  )
}

function OrganizationFilter({ value, onChange }: RecordFilterProps) {
  const { t } = useTranslation()
  const { wanted, onOpenChange } = useWanted(value)
  const query = useQuery({
    queryKey: ["organizations", "filter-options"],
    enabled: wanted,
    // Every organization, not the viewer's own, which is what the plain list
    // answers; walked to the end so none is missing from the menu unnoticed.
    queryFn: () =>
      collectAllPages<Schemas["OrganizationDto"]>(
        async (pageNumber, pageSize) => {
          const page = await unwrap(
            api.GET("/api/v1/Organizations/all", {
              params: { query: { pageNumber, pageSize, sortBy: "name" } },
            })
          )
          return {
            items: page.organizations ?? [],
            totalCount: toNumber(page.totalCount),
          }
        }
      ),
  })
  return (
    <RecordFilter
      title={t("users.filters.organization")}
      options={(query.data ?? []).map((organization) => ({
        value: organization.id as string,
        label: organization.name ?? "",
        description: organization.code ?? undefined,
      }))}
      query={query}
      value={value}
      onChange={onChange}
      onOpenChange={onOpenChange}
    />
  )
}

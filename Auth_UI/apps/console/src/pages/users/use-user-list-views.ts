import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query"
import type { SortingState } from "@tanstack/react-table"
import * as React from "react"
import { useTranslation } from "react-i18next"
import { useSearchParams } from "react-router-dom"
import { toast } from "sonner"

import { api } from "@authsystem/api/client"
import { getErrorMessage } from "@authsystem/api/errors"
import { unwrap } from "@authsystem/api/helpers"
import type { Schemas } from "@authsystem/api/types"
import { useAuth } from "@authsystem/auth/auth-context"
import {
  readTableLayout,
  type ColumnLayout,
} from "@authsystem/ui/data-table/storage"
import {
  readListUrlState,
  writeListUrlState,
} from "@authsystem/ui/hooks/use-search-query"

import { PERMISSIONS } from "@/lib/constants"

import { USERS_LIST_URL_OPTIONS, type UserListFilters } from "./user-filters"

/**
 * The saved views of the Users page.
 *
 * A view is a name for filters, a sort order and columns. Opening one writes its filters into
 * the address, beside `view=<id>`: the list is asked for from the address alone, so the filter
 * bar always shows what a view narrows by, and a reload, Back or a copied link keep it.
 */
export type UserListView = Schemas["UserListViewDto"]

const VIEW_PARAM = "view"
/** "No view", said out loud: an address that says nothing opens on the reader's opening view. */
const NO_VIEW = "all"
/** The table whose columns a view holds. */
export const USERS_TABLE_ID = "users"
export const USER_VIEWS_KEY = ["user-list-views"]
const OPENING_VIEW_KEY = "opening-view:users"
const OPENING_QUERY_KEY = ["ui-preferences", OPENING_VIEW_KEY]
const PREFERENCE = "/api/v1/Users/me/ui-preferences/{key}"
const EDITED_KEY = ["user-list-view-edited"]

type Fields = Schemas["SaveUserListViewRequest"]

const inAddress = (query: string) =>
  readListUrlState(new URLSearchParams(query), USERS_LIST_URL_OPTIONS)

/**
 * The filters and the sort order as one text, always written the same way, whatever the order the
 * statuses were ticked in. Not the search text: it is usually somebody's name or address, which a
 * shared view would show to everybody.
 */
export function viewQueryOf(
  filters: UserListFilters,
  sorting: SortingState
): string {
  return writeListUrlState(
    new URLSearchParams(),
    {
      search: "",
      pageIndex: 0,
      pageSize: USERS_LIST_URL_OPTIONS.defaultPageSize,
      sorting,
      filters: { ...filters, status: [...filters.status].sort() },
    },
    USERS_LIST_URL_OPTIONS
  ).toString()
}

/** A view's columns. Another person may have written them, so nothing about them is assumed. */
export function viewColumnsOf(layout: string): ColumnLayout {
  let stored: { cols?: unknown; order?: unknown } | null
  try {
    stored = JSON.parse(layout)
  } catch {
    stored = null
  }
  return {
    cols: Object.fromEntries(
      Object.entries(stored?.cols ?? {}).filter(
        (entry): entry is [string, boolean] => typeof entry[1] === "boolean"
      )
    ),
    order: Array.isArray(stored?.order)
      ? stored.order.filter((id): id is string => typeof id === "string")
      : [],
  }
}

/** The columns as one text, always written the same way. */
function layoutOf({ cols = {}, order = [] }: Partial<ColumnLayout>): string {
  return JSON.stringify({
    cols: Object.fromEntries(
      Object.entries(cols).sort(([a], [b]) => (a < b ? -1 : 1))
    ),
    order,
  })
}

export function useUserListViews(
  /** What the filter bar shows: {@link effectiveUserFilters}. */
  filters: UserListFilters,
  sorting: SortingState
) {
  const { t } = useTranslation()
  const { hasPermission } = useAuth()
  const queryClient = useQueryClient()
  const [params, setParams] = useSearchParams()
  // Columns changed under a view and not saved yet. In the cache because the changed filters are in
  // the address: a look at one user and Back keeps both, and signing out drops them.
  const { data: edited } = useQuery<{
    id: string
    columns: ColumnLayout
  } | null>({
    queryKey: EDITED_KEY,
    queryFn: () => null,
    enabled: false,
    gcTime: Infinity,
  })
  const setEdited = React.useCallback(
    (next: { id: string; columns: ColumnLayout } | null) =>
      queryClient.setQueryData(EDITED_KEY, next),
    [queryClient]
  )

  const canManage = hasPermission(PERMISSIONS.users.manage)
  const canReadApplications = hasPermission(PERMISSIONS.applications.read)

  const query = useQuery({
    queryKey: USER_VIEWS_KEY,
    queryFn: () => unwrap(api.GET("/api/v1/Users/views")),
  })
  // Asked for once: a new answer while somebody reads the list would change it under them.
  const opening = useQuery({
    queryKey: OPENING_QUERY_KEY,
    staleTime: Infinity,
    queryFn: async () => {
      const stored = (await unwrap(api.GET("/api/v1/Users/me/ui-preferences")))[
        OPENING_VIEW_KEY
      ]
      return stored ? (JSON.parse(stored) as string) : null
    },
  })

  /**
   * Whether the reader may use every filter of the view. Opened without one of them, the list
   * would be wider than the view's name says, or refused by the server.
   */
  const canOpen = React.useCallback(
    (view: UserListView) => {
      const { includeDeleted, applicationId } = inAddress(view.query).filters
      return (
        (!includeDeleted || canManage) &&
        (!applicationId || canReadApplications)
      )
    },
    [canManage, canReadApplications]
  )

  const asked = params.get(VIEW_PARAM)
  // One the reader may not open is not in force, even by its link: its name would stand over a
  // list wider than it says.
  const active = query.data?.find((view) => view.id === asked && canOpen(view))
  const savedColumns = active && viewColumnsOf(active.layout)
  const columns =
    edited && edited.id === active?.id ? edited.columns : savedColumns
  const currentQuery = viewQueryOf(filters, sorting)
  const activeState = active && inAddress(active.query)
  const changed = Boolean(
    activeState &&
    (currentQuery !== viewQueryOf(activeState.filters, activeState.sorting) ||
      layoutOf(columns ?? {}) !== layoutOf(savedColumns ?? {}))
  )

  /** Opens a view, or the whole list with `null`. Again on the one in force, it drops its changes. */
  const show = React.useCallback(
    (view: UserListView | null, options?: { replace: boolean }) => {
      setEdited(null)
      setParams((current) => {
        const next = writeListUrlState(
          current,
          {
            ...inAddress(view?.query ?? ""),
            search: "",
            pageIndex: 0,
            pageSize: readListUrlState(current, USERS_LIST_URL_OPTIONS)
              .pageSize,
          },
          USERS_LIST_URL_OPTIONS
        )
        next.set(VIEW_PARAM, view?.id ?? NO_VIEW)
        return next
      }, options)
    },
    [setEdited, setParams]
  )
  /** Names the view the list is under, and leaves the list as it is. */
  const name = React.useCallback(
    (id: string, options?: { replace: boolean }) =>
      setParams((current) => {
        const next = new URLSearchParams(current)
        next.set(VIEW_PARAM, id)
        return next
      }, options),
    [setParams]
  )

  // The opening view is for an address that asks for nothing. One that asks for something is
  // marked as being under no view, or clearing its last filter would open the view.
  const bare = params.toString() === ""
  const openingId = opening.data
  const openingView = openingId
    ? query.data?.find((view) => view.id === openingId && canOpen(view))
    : undefined
  React.useEffect(() => {
    if (!openingId || asked !== null) return
    if (!bare) name(NO_VIEW, { replace: true })
    else if (openingView) show(openingView, { replace: true })
  }, [openingId, openingView, asked, bare, name, show])

  // The list is asked for meanwhile, so waiting for these costs nothing on most visits.
  const settling = bare
    ? opening.isPending ||
      (Boolean(openingId) && (query.isPending || Boolean(openingView)))
    : asked !== null && asked !== NO_VIEW && query.isPending

  const keep = (change: (views: UserListView[]) => UserListView[]) =>
    queryClient.setQueryData<UserListView[]>(USER_VIEWS_KEY, (views) =>
      change(views ?? [])
    )
  const onSettled = () =>
    queryClient.invalidateQueries({ queryKey: USER_VIEWS_KEY })
  const onError = (error: unknown) => toast.error(getErrorMessage(error))

  const create = (fields: Fields) =>
    unwrap(api.POST("/api/v1/Users/views", { body: fields }))
  const update = async (view: UserListView, changes: Partial<Fields>) => {
    // What is not being changed comes from the server now, not from this page: another tab may
    // have renamed the view since, or stopped sharing it.
    const all = await unwrap(api.GET("/api/v1/Users/views"))
    const held = all.find(({ id }) => id === view.id) ?? view
    const { name, query, layout, isShared } = { ...held, ...changes }
    return unwrap(
      api.PUT("/api/v1/Users/views/{viewId}", {
        params: { path: { viewId: view.id } },
        body: { name, query, layout, isShared },
      })
    )
  }
  const save = useMutation({
    mutationFn: (
      request:
        | { view: UserListView; changes: Partial<Fields> }
        | { created: Pick<Fields, "name" | "isShared"> }
    ) =>
      "view" in request
        ? update(request.view, request.changes)
        : create({
            ...request.created,
            query: currentQuery,
            layout: layoutOf(columns ?? readTableLayout(USERS_TABLE_ID)),
          }),
    onSuccess: (saved, request) => {
      keep((views) =>
        [...views.filter((view) => view.id !== saved.id), saved].sort((a, b) =>
          a.name.localeCompare(b.name)
        )
      )
      if ("created" in request) {
        setEdited(null)
        name(saved.id)
      }
      toast.success(t("users.views.saved"))
    },
    onSettled,
  })

  const openOn = useMutation({
    mutationFn: async (view: UserListView | null) => {
      const path = { key: OPENING_VIEW_KEY }
      const { error } = view
        ? await api.PUT(PREFERENCE, {
            params: { path },
            body: { value: JSON.stringify(view.id) },
          })
        : await api.DELETE(PREFERENCE, { params: { path } })
      if (error) throw error
    },
    onSuccess: (_, view) =>
      queryClient.setQueryData(OPENING_QUERY_KEY, view?.id ?? null),
    onError,
  })

  const remove = useMutation({
    mutationFn: async (view: UserListView) => {
      const { error } = await api.DELETE("/api/v1/Users/views/{viewId}", {
        params: { path: { viewId: view.id } },
      })
      if (error) throw error
    },
    onSuccess: (_, { id }) => {
      keep((views) => views.filter((view) => view.id !== id))
      if (asked === id) name(NO_VIEW, { replace: true })
      if (openingId === id) openOn.mutate(null)
      toast.success(t("users.views.deleted"))
    },
    onError,
    onSettled,
  })

  return {
    query,
    active,
    changed,
    settling,
    canOpen,
    canDelete: (view: UserListView) =>
      view.isMine || (view.isShared && canManage),
    show,
    /** The columns of the view in force; undefined under none, when the table keeps its reader's. */
    columns,
    setColumns: (next: ColumnLayout) =>
      active && setEdited({ id: active.id, columns: next }),
    save,
    saveChanges: (view: UserListView) =>
      save.mutate(
        {
          view,
          changes: { query: currentQuery, layout: layoutOf(columns ?? {}) },
        },
        { onSuccess: () => setEdited(null), onError }
      ),
    remove,
    opensOn: openingId ?? null,
    openOn,
  }
}

export type UserListViews = ReturnType<typeof useUserListViews>

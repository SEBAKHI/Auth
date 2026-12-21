import * as React from "react"
import type { Column } from "@tanstack/react-table"

import { FilterMenu } from "@authsystem/ui/common/filter-menu"

interface FacetOption {
  label: string
  value: string
}

interface DataTableFacetedFilterProps<TData, TValue> {
  column: Column<TData, TValue>
  title?: string
  options?: FacetOption[]
  /**
   * How many rows carry each value, beside it. Off when the server does the
   * filtering: the table then holds one page, and its counts would pass for the
   * whole list's.
   */
  showCounts?: boolean
}

/**
 * Toolbar multi-select filter for a column with a small set of discrete values
 * (status, environment, …). Options come from `meta.filterOptions` when given,
 * otherwise they are derived from the column's faceted unique values. The
 * column must use `filterFn: "faceted"`.
 */
export function DataTableFacetedFilter<TData, TValue>({
  column,
  title,
  options,
  showCounts = true,
}: DataTableFacetedFilterProps<TData, TValue>) {
  const rawFacets = column.getFacetedUniqueValues()

  // Faceted counts are keyed by the raw accessor value; normalise to strings so
  // they match string option values (e.g. boolean `isSystem`).
  const facets = React.useMemo(() => {
    const map = new Map<string, number>()
    for (const [value, count] of rawFacets) {
      const key = String(value)
      map.set(key, (map.get(key) ?? 0) + count)
    }
    return map
  }, [rawFacets])

  const resolvedOptions = React.useMemo<FacetOption[]>(() => {
    if (options && options.length > 0) return options
    return Array.from(facets.keys())
      .filter(
        (value) => value !== "" && value !== "null" && value !== "undefined"
      )
      .sort()
      .map((value) => ({ label: value, value }))
  }, [options, facets])

  if (resolvedOptions.length === 0) return null

  return (
    <FilterMenu
      title={title ?? column.id}
      options={resolvedOptions}
      selected={(column.getFilterValue() as string[]) ?? []}
      onChange={(values) =>
        column.setFilterValue(values.length ? values : undefined)
      }
      counts={showCounts ? facets : undefined}
    />
  )
}

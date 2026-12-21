import * as React from "react"
import { defaultFilter } from "cmdk"
import { PlusCircle } from "lucide-react"
import { useTranslation } from "react-i18next"

import { Badge } from "@authsystem/ui/badge"
import { Button } from "@authsystem/ui/button"
import { Checkbox } from "@authsystem/ui/checkbox"
import {
  Command,
  CommandEmpty,
  CommandGroup,
  CommandInput,
  CommandItem,
  CommandList,
  CommandSeparator,
} from "@authsystem/ui/command"
import { Popover, PopoverContent, PopoverTrigger } from "@authsystem/ui/popover"
import { Separator } from "@authsystem/ui/separator"
import { cn } from "@authsystem/ui/utils"

export interface FilterOption {
  value: string
  label: string
  /** A second line under the label, also searchable. */
  description?: string
}

/** Past this many, the list scrolls and says so with a scrollbar. */
const SHORT_LIST = 8

/**
 * Items are told apart by their value, not by their text: two organizations may
 * share a name, and by text alone the arrow keys stop at the first. The search
 * still reads only the words on screen, passed as keywords; an id matches
 * almost anything typed.
 */
function matchWords(_value: string, search: string, words?: string[]): number {
  return defaultFilter((words ?? []).join(" "), search)
}

/**
 * One filter of a list: a dashed button that names what it filters by and shows
 * what is chosen, over a searchable menu of the values.
 *
 * Knows nothing about where the filtering happens. The shared table binds it to
 * a column; a page whose list is narrowed on the server binds it to the request.
 */
export function FilterMenu({
  title,
  options,
  selected,
  onChange,
  multiple = true,
  counts,
  loading = false,
  error = false,
  onOpenChange,
}: {
  title: string
  options: FilterOption[]
  selected: readonly string[]
  onChange: (values: string[]) => void
  /** Off for a filter that takes one value: choosing one replaces it and closes the menu. */
  multiple?: boolean
  /** How many rows each value has. Only for a list held in full: a page's own counts would mislead. */
  counts?: ReadonlyMap<string, number>
  loading?: boolean
  /** The values could not be read, which is not the same as there being none. */
  error?: boolean
  /** Lets a caller fetch the values when the menu is first opened. */
  onOpenChange?: (open: boolean) => void
}) {
  const { t } = useTranslation()
  const [open, setOpen] = React.useState(false)
  const chosen = new Set(selected)
  const changeOpen = (next: boolean) => {
    setOpen(next)
    onOpenChange?.(next)
  }

  const labels = options.filter((option) => chosen.has(option.value))
  // A value with no option here (a saved link, a list still loading) is still
  // narrowing the rows, so it is counted rather than left out.
  const summarize = labels.length > 2 || labels.length < chosen.size

  const toggle = (value: string) => {
    if (!multiple) {
      onChange(chosen.has(value) ? [] : [value])
      changeOpen(false)
      return
    }
    onChange(
      chosen.has(value)
        ? selected.filter((item) => item !== value)
        : [...selected, value]
    )
  }

  return (
    // Modal, as every searchable menu here is: opened inside a dialog, which
    // locks scrolling outside itself, a menu that is not cannot be scrolled.
    <Popover open={open} onOpenChange={changeOpen} modal>
      <PopoverTrigger asChild>
        <Button variant="outline" size="sm" className="border-dashed">
          <PlusCircle data-icon="inline-start" />
          {title}
          {chosen.size > 0 ? (
            <>
              <Separator orientation="vertical" className="mx-2 h-4" />
              {/* One value is always named; several are counted where the row is
                  too narrow to name them. */}
              {multiple ? (
                <Badge variant="secondary" className="lg:hidden">
                  {chosen.size}
                </Badge>
              ) : null}
              <div
                className={cn("gap-1", multiple ? "hidden lg:flex" : "flex")}
              >
                {summarize ? (
                  <Badge variant="secondary">
                    {t("common.selectedCount", { count: chosen.size })}
                  </Badge>
                ) : (
                  labels.map((option) => (
                    <Badge
                      variant="secondary"
                      key={option.value}
                      className="max-w-40"
                    >
                      <span className="truncate">{option.label}</span>
                    </Badge>
                  ))
                )}
              </div>
            </>
          ) : null}
        </Button>
      </PopoverTrigger>
      <PopoverContent
        className={cn("p-0", options.length > SHORT_LIST ? "w-72" : "w-52")}
        align="start"
      >
        <Command filter={matchWords}>
          <CommandInput placeholder={title} />
          {/* A handful of options in a narrow popover; a scrollbar there would
              be more chrome than the content. A long list keeps it. */}
          <CommandList
            className={options.length > SHORT_LIST ? undefined : "no-scrollbar"}
          >
            <CommandEmpty>
              {loading
                ? t("common.loading")
                : error
                  ? t("common.error")
                  : t("common.noResults")}
            </CommandEmpty>
            <CommandGroup>
              {options.map((option) => {
                const isSelected = chosen.has(option.value)
                return (
                  <CommandItem
                    key={option.value}
                    value={option.value}
                    keywords={[option.label, option.description ?? ""]}
                    // cmdk owns `aria-selected` for the keyboard highlight, so
                    // the selected state rides on `aria-checked` — without it
                    // the tick is a purely visual cue.
                    aria-checked={isSelected}
                    onSelect={() => toggle(option.value)}
                  >
                    {/* Presentational: the row itself is the control, and a
                        real checkbox nested inside it would be a second tab
                        stop announcing the same thing twice. */}
                    <Checkbox
                      checked={isSelected}
                      tabIndex={-1}
                      aria-hidden
                      className="pointer-events-none"
                    />
                    <span className="flex min-w-0 flex-col">
                      <span className="break-words">{option.label}</span>
                      {option.description ? (
                        <span className="text-xs break-words text-muted-foreground">
                          {option.description}
                        </span>
                      ) : null}
                    </span>
                    {counts?.get(option.value) ? (
                      <span className="ms-auto flex size-4 items-center justify-center font-mono text-xs text-muted-foreground">
                        {counts.get(option.value)}
                      </span>
                    ) : null}
                  </CommandItem>
                )
              })}
            </CommandGroup>
            {chosen.size > 0 ? (
              <>
                <CommandSeparator />
                <CommandGroup>
                  <CommandItem
                    onSelect={() => {
                      onChange([])
                      if (!multiple) changeOpen(false)
                    }}
                    className="justify-center text-center"
                  >
                    {t("common.clear")}
                  </CommandItem>
                </CommandGroup>
              </>
            ) : null}
          </CommandList>
        </Command>
      </PopoverContent>
    </Popover>
  )
}

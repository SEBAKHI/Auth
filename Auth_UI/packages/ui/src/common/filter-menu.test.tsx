import { render, screen } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import * as React from "react"
import { describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"
import { en } from "@authsystem/i18n/locales/en"

import { FilterMenu, type FilterOption } from "./filter-menu"

const twins: FilterOption[] = [
  { value: "aaaaaaaa-1", label: "Acme", description: "acme" },
  { value: "bbbbbbbb-2", label: "Test", description: "test-1" },
  { value: "cccccccc-3", label: "Test", description: "test-2" },
  { value: "dddddddd-4", label: "Zed", description: "zed" },
]

function Harness({
  options = twins,
  onChange = () => {},
  ...props
}: Partial<React.ComponentProps<typeof FilterMenu>>) {
  const [selected, setSelected] = React.useState<readonly string[]>([])
  return (
    <FilterMenu
      title="Organization"
      options={options}
      selected={selected}
      multiple={false}
      onChange={(values) => {
        setSelected(values)
        onChange(values)
      }}
      {...props}
    />
  )
}

const open = async () => {
  const user = userEvent.setup()
  await user.click(screen.getByRole("button", { name: /Organization/ }))
  return user
}

describe("FilterMenu", () => {
  it("reaches both of two options with one name by keyboard, and picks the one reached", async () => {
    const onChange = vi.fn()
    render(<Harness onChange={onChange} />)
    const user = await open()
    await user.keyboard("{ArrowDown}{ArrowDown}{Enter}")

    expect(onChange).toHaveBeenCalledWith(["cccccccc-3"])
  })

  it("searches the words on screen, never the id behind them", async () => {
    render(<Harness />)
    const user = await open()
    await user.type(screen.getByPlaceholderText("Organization"), "bbb")

    expect(screen.queryAllByRole("option")).toHaveLength(0)
    expect(screen.getByText(en.common.noResults)).toBeVisible()
  })

  it("replaces the value when only one can be chosen", async () => {
    const onChange = vi.fn()
    render(<Harness selected={["aaaaaaaa-1"]} onChange={onChange} />)
    const user = await open()
    await user.click(screen.getByRole("option", { name: /Zed/ }))

    expect(onChange).toHaveBeenCalledWith(["dddddddd-4"])
  })

  it("still counts a chosen value it has no name for", () => {
    render(<Harness selected={["gone"]} />)

    expect(
      screen.getByRole("button", { name: /Organization.*1/ })
    ).toBeVisible()
  })

  it("says the values could not be read, which is not that there are none", async () => {
    render(<Harness options={[]} error />)
    await open()

    expect(screen.getByText(en.common.error)).toBeVisible()
    expect(screen.queryByText(en.common.noResults)).not.toBeInTheDocument()
  })
})

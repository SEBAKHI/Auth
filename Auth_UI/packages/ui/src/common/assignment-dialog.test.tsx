import { act, render, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { beforeEach, describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"
import { en } from "@authsystem/i18n/locales/en"

import { AssignmentDialog } from "./assignment-dialog"

const onAdd = vi.fn<(draft: string) => Promise<void>>()
const onRemove = vi.fn<(key: string) => Promise<void>>()
const onOpenChange = vi.fn()

function renderEditor(confirmAdditions?: boolean) {
  render(
    <AssignmentDialog<string>
      open
      onOpenChange={onOpenChange}
      title="Roles"
      items={[{ key: "held", label: "Held" }]}
      emptyLabel="None"
      assignedLabel="Assigned"
      confirmAdditions={confirmAdditions}
      picker={({ add }) => (
        <button onClick={() => add({ key: "new", label: "New", draft: "new" })}>
          Pick
        </button>
      )}
      onAdd={onAdd}
      onRemove={onRemove}
      onApplied={() => {}}
    />
  )
  return userEvent.setup()
}
const save = (count: number) =>
  screen.getByRole("button", {
    name: en.common.saveWithCount.replace("{{count}}", String(count)),
  })

beforeEach(() => {
  onAdd.mockReset().mockResolvedValue()
  onRemove.mockReset().mockResolvedValue()
  onOpenChange.mockReset()
})

describe("AssignmentDialog", () => {
  it("saves additions without a second question", async () => {
    const user = renderEditor()
    await user.click(screen.getByText("Pick"))
    await user.click(save(1))

    expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument()
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false))
    expect(onAdd).toHaveBeenCalledTimes(1)
  })

  it("stops at the first one nobody proved who they are for, and keeps the rest to try again", async () => {
    const refused = { status: 403, code: "Auth.ReauthenticationRequired" }
    onAdd.mockRejectedValueOnce(refused)
    render(
      <AssignmentDialog<string>
        open
        onOpenChange={onOpenChange}
        title="Roles"
        items={[]}
        emptyLabel="None"
        assignedLabel="Assigned"
        picker={({ add }) =>
          ["a", "b", "c"].map((key) => (
            <button
              key={key}
              onClick={() => add({ key, label: `Role ${key}`, draft: key })}
            >
              {`Pick ${key}`}
            </button>
          ))
        }
        onAdd={onAdd}
        onRemove={onRemove}
        onApplied={() => {}}
      />
    )
    const user = userEvent.setup()
    for (const key of ["a", "b", "c"])
      await user.click(screen.getByText(`Pick ${key}`))
    await user.click(save(3))

    // One question, one answer: the window was not opened once for each.
    await waitFor(() => expect(save(3)).toBeEnabled())
    expect(onAdd.mock.calls).toEqual([["a"]])

    await user.click(save(3))
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false))
    expect(onAdd.mock.calls).toEqual([["a"], ["a"], ["b"], ["c"]])
  })

  it("asks first when something is taken away", async () => {
    const user = renderEditor()
    await user.click(screen.getByRole("button", { name: en.common.remove }))
    await user.click(save(1))

    expect(await screen.findByRole("alertdialog")).toBeVisible()
    expect(onRemove).not.toHaveBeenCalled()
  })

  it("asks before additions too, where they reach further than the dialog says", async () => {
    const user = renderEditor(true)
    await user.click(screen.getByText("Pick"))
    await user.click(save(1))

    expect(await screen.findByRole("alertdialog")).toBeVisible()
    expect(onAdd).not.toHaveBeenCalled()
  })

  it("sends an addition once, however fast the button is pressed", async () => {
    const user = renderEditor()
    await user.click(screen.getByText("Pick"))
    const button = save(1)
    // Both before React has drawn the button disabled.
    act(() => {
      button.click()
      button.click()
    })

    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false))
    expect(onAdd).toHaveBeenCalledTimes(1)
  })

  it("takes no change and does not close while a save runs", async () => {
    let finish = () => {}
    onAdd.mockReturnValue(new Promise<void>((resolve) => (finish = resolve)))
    const user = renderEditor()
    await user.click(screen.getByText("Pick"))
    await user.click(save(1))

    // jsdom does not enforce inert; the attribute is what the browser reads.
    expect(screen.getByText("Pick").closest("[inert]")).not.toBeNull()
    await user.keyboard("{Escape}")
    expect(onOpenChange).not.toHaveBeenCalled()
    expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument()

    finish()
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false))
  })
})

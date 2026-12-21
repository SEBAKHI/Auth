import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { beforeEach, describe, expect, it, vi } from "vitest"

import { en } from "@authsystem/i18n/locales/en"

import { AddUsersDialog, type BulkSelection } from "./add-users-dialog"

/**
 * Choosing several people at once, from a role's or a permission's page: what
 * is chosen outlives the search it was found by, a refusal is named beside the
 * person it is about, and nobody is sent twice.
 */

const { get } = vi.hoisted(() => ({ get: vi.fn() }))

vi.mock("@authsystem/api/client", () => ({
  api: { GET: (...args: unknown[]) => get(...args) },
}))
vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({ hasPermission: () => true }),
}))

const person = (id: string, name: string, status = "Active") => ({
  id,
  displayName: name,
  email: `${id}@example.test`,
  status,
})
const ada = person("ada", "Ada Lovelace")
const grace = person("grace", "Grace Hopper", "Locked")
const alan = person("alan", "Alan Turing")

const submit = vi.fn<(selection: BulkSelection) => Promise<unknown>>()
const onOpenChange = vi.fn()
const onApplied = vi.fn()

function answer(users: object[], totalCount = users.length) {
  get.mockImplementation((path: string) =>
    Promise.resolve({
      data:
        path === "/api/v1/Users" ? { users, totalCount } : { applications: [] },
    })
  )
}

function renderDialog(notice?: string, defaultAccountType?: "team" | "user") {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  })
  render(
    <QueryClientProvider client={client}>
      <AddUsersDialog
        open
        onOpenChange={onOpenChange}
        notice={notice}
        defaultAccountType={defaultAccountType}
        title="Assign"
        description="Choose"
        without={{ withoutRoleId: "role-1" }}
        submit={submit as never}
        onApplied={onApplied}
      />
    </QueryClientProvider>
  )
  return userEvent.setup()
}

const addButton = (count: number) =>
  screen.getByRole("button", {
    name: en.users.bulkAdd.submit.replace("{{count}}", String(count)),
  })
const selectAll = (count: number) =>
  screen.getByRole("checkbox", {
    name: en.users.bulkAdd.selectAll.replace("{{count}}", String(count)),
  })
const listQueries = () =>
  get.mock.calls
    .filter(([path]) => path === "/api/v1/Users")
    .map(([, options]) => options.params.query)

beforeEach(() => {
  get.mockReset()
  submit.mockReset().mockResolvedValue({ succeededCount: 1, failures: [] })
  onOpenChange.mockReset()
  onApplied.mockReset()
})

describe("AddUsersDialog", () => {
  it("lists only people who do not have it yet, and starts with nobody chosen", async () => {
    answer([ada, grace])
    renderDialog()

    expect(await screen.findByText("Ada Lovelace")).toBeVisible()
    expect(listQueries()[0]).toMatchObject({
      withoutRoleId: "role-1",
      pageSize: 100,
    })
    expect(addButton(0)).toBeDisabled()
    // A status that is not the ordinary one is said, so nobody is picked by mistake.
    expect(screen.getByText(en.common.locked)).toBeVisible()
  })

  it("starts with the team for something of the platform, and one click widens it to everybody", async () => {
    answer([])
    const user = renderDialog(undefined, "team")
    await user.click(
      await screen.findByRole("button", {
        name: en.users.bulkAdd.everyAccount,
      })
    )

    expect(listQueries()[0]).toMatchObject({ accountType: 1 })
    await waitFor(() =>
      expect(listQueries().at(-1).accountType).toBeUndefined()
    )
    expect(
      screen.queryByRole("button", { name: en.users.bulkAdd.everyAccount })
    ).toBeNull()
  })

  it("starts with everybody for something of an application", async () => {
    answer([ada])
    renderDialog()

    await screen.findByText("Ada Lovelace")
    expect(listQueries()[0].accountType).toBeUndefined()
  })

  it("keeps the chosen people while another search is on screen, and sends them all once", async () => {
    answer([ada, grace])
    const user = renderDialog()
    await user.click(
      await screen.findByRole("checkbox", { name: /Ada Lovelace/ })
    )

    answer([alan])
    await user.type(screen.getByRole("searchbox"), "alan")
    await user.click(
      await screen.findByRole("checkbox", { name: /Alan Turing/ })
    )

    // Ada is no longer in the list, and is still named among the chosen.
    expect(screen.queryByRole("checkbox", { name: /Ada Lovelace/ })).toBeNull()
    expect(screen.getByText("Ada Lovelace")).toBeVisible()

    await user.dblClick(addButton(2))
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false))
    expect(submit).toHaveBeenCalledTimes(1)
    expect(submit).toHaveBeenCalledWith({
      userIds: ["ada", "alan"],
      expiresAt: null,
    })
    expect(onApplied).toHaveBeenCalledTimes(1)
  })

  it("selects and clears everyone shown with one control", async () => {
    answer([ada, grace], 250)
    const user = renderDialog()
    await screen.findByText("Ada Lovelace")

    // Two of 250 are on screen, and it says so: "all" is never read as all 250.
    expect(
      screen.getByText(
        en.users.bulkAdd.shown
          .replace("{{shown}}", "2")
          .replace("{{total}}", "250")
      )
    ).toBeVisible()
    await user.click(selectAll(2))
    expect(addButton(2)).toBeEnabled()
    await user.click(selectAll(2))
    expect(addButton(0)).toBeDisabled()
  })

  it("stays open on a refusal, names the person and the reason, and keeps only them chosen", async () => {
    answer([ada, grace])
    submit.mockResolvedValue({
      succeededCount: 1,
      failures: [
        {
          userId: "grace",
          code: "Permission.CannotGrant",
          detail: "Turn on two-factor first.",
        },
      ],
    })
    const user = renderDialog()
    await screen.findByText("Ada Lovelace")
    await user.click(selectAll(2))
    await user.click(addButton(2))

    const alert = await screen.findByRole("alert")
    expect(
      within(alert).getByText(
        "Grace Hopper (grace@example.test): Turn on two-factor first."
      )
    ).toBeVisible()
    // The dialog is scrolled to its end, where the button is; the focus is what
    // brings the refusals into view, and into a screen reader.
    expect(alert).toHaveFocus()
    expect(onOpenChange).not.toHaveBeenCalled()
    expect(onApplied).toHaveBeenCalledTimes(1)
    expect(addButton(1)).toBeEnabled()
  })

  it("counts a person who already has it as done, not as refused", async () => {
    // Someone else was faster, or this is the second try after a request that
    // broke off: either way they have what was asked for.
    answer([ada, grace])
    submit.mockResolvedValue({
      succeededCount: 1,
      failures: [
        {
          userId: "ada",
          code: "User.RoleAlreadyAssigned",
          detail: "Already has it.",
        },
      ],
    })
    const user = renderDialog()
    await screen.findByText("Ada Lovelace")
    await user.click(selectAll(2))
    await user.click(addButton(2))

    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false))
    expect(screen.queryByRole("alert")).not.toBeInTheDocument()
  })

  it("keeps the choice and reads the list again when the request breaks off", async () => {
    answer([ada])
    submit.mockRejectedValue(new TypeError("connection lost"))
    const user = renderDialog()
    await user.click(
      await screen.findByRole("checkbox", { name: /Ada Lovelace/ })
    )
    await user.click(addButton(1))

    await waitFor(() => expect(onApplied).toHaveBeenCalledTimes(1))
    expect(onOpenChange).not.toHaveBeenCalled()
    expect(addButton(1)).toBeEnabled()
  })

  it("stays open until the answer is in, which names who was refused", async () => {
    answer([ada])
    let finish: (answer: unknown) => void = () => {}
    submit.mockReturnValue(new Promise((resolve) => (finish = resolve)))
    const user = renderDialog()
    await user.click(
      await screen.findByRole("checkbox", { name: /Ada Lovelace/ })
    )
    await user.click(addButton(1))
    await user.keyboard("{Escape}")

    expect(onOpenChange).not.toHaveBeenCalled()
    expect(screen.queryByRole("alertdialog")).not.toBeInTheDocument()
    finish({ succeededCount: 1, failures: [] })
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false))
  })

  it("asks before dropping a choice nobody has sent", async () => {
    answer([ada])
    const user = renderDialog()
    await user.click(
      await screen.findByRole("checkbox", { name: /Ada Lovelace/ })
    )
    await user.click(screen.getByRole("button", { name: en.common.cancel }))

    expect(onOpenChange).not.toHaveBeenCalled()
    expect(await screen.findByRole("alertdialog")).toBeVisible()
  })

  it("stops at a hundred people, which is what one request takes", async () => {
    const many = Array.from({ length: 100 }, (_, i) =>
      person(`p${i}`, `Person ${i}`)
    )
    answer(many, 300)
    const user = renderDialog()
    await screen.findByText("Person 0")
    await user.click(selectAll(100))

    answer([ada, grace])
    await user.type(screen.getByRole("searchbox"), "a")
    // A role lookup over a hundred rows is slow; the text finds the new list first.
    await screen.findByText("Ada Lovelace", {}, { timeout: 5000 })
    expect(
      screen.getByRole("checkbox", { name: /Ada Lovelace/ })
    ).toBeDisabled()
    await user.click(selectAll(2))

    expect(addButton(100)).toBeEnabled()
    expect(
      screen.getByText(en.users.bulkAdd.limit.replace("{{max}}", "100"))
    ).toBeVisible()
  }, 20_000)

  it("does not select everyone shown while they answer an earlier search", async () => {
    answer([ada, grace])
    const user = renderDialog()
    await screen.findByText("Ada Lovelace")
    expect(selectAll(2)).toBeEnabled()

    get.mockReturnValue(new Promise(() => {}))
    await user.type(screen.getByRole("searchbox"), "alan")

    expect(selectAll(2)).toBeDisabled()
  })

  it("tells two chosen people of one name apart", async () => {
    answer([person("ali1", "Mohammed Ali"), person("ali2", "Mohammed Ali")])
    const user = renderDialog()
    await screen.findAllByText("Mohammed Ali")
    await user.click(selectAll(2))

    expect(screen.getByText("Mohammed Ali (ali1@example.test)")).toBeVisible()
    await user.click(
      screen.getByRole("button", {
        name: `${en.common.remove}: Mohammed Ali (ali2@example.test)`,
      })
    )
    expect(addButton(1)).toBeEnabled()
  })

  it("narrows by application on the server", async () => {
    get.mockImplementation((path: string) =>
      Promise.resolve({
        data:
          path === "/api/v1/Users"
            ? { users: [ada], totalCount: 1 }
            : { applications: [{ id: "app-1", name: "CRM", code: "crm" }] },
      })
    )
    const user = renderDialog()
    await user.click(
      await screen.findByRole("button", { name: en.users.filters.application })
    )
    await user.click(await screen.findByRole("option", { name: /CRM/ }))

    await waitFor(() =>
      expect(listQueries().at(-1)).toMatchObject({ applicationId: "app-1" })
    )
  })

  it("sends the end of the day chosen as the end", async () => {
    answer([ada])
    const user = renderDialog()
    await user.click(
      await screen.findByRole("checkbox", { name: /Ada Lovelace/ })
    )
    await user.click(screen.getByLabelText(en.users.bulkAdd.until))
    await user.click(await screen.findByRole("button", { name: /^Today/ }))
    await user.click(addButton(1))

    await waitFor(() => expect(submit).toHaveBeenCalledTimes(1))
    const end = new Date(submit.mock.calls[0][0].expiresAt!)
    expect(end.toDateString()).toBe(new Date().toDateString())
    expect(end.getTime()).toBeGreaterThan(Date.now())
  })

  it("says what giving it here means, when the page has something to say", async () => {
    answer([ada])
    renderDialog("It applies to every organization.")

    expect(
      await screen.findByText("It applies to every organization.")
    ).toBeVisible()
  })
})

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

function renderDialog() {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  })
  render(
    <QueryClientProvider client={client}>
      <AddUsersDialog
        open
        onOpenChange={onOpenChange}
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
      within(alert).getByText("Grace Hopper: Turn on two-factor first.")
    ).toBeVisible()
    expect(onOpenChange).not.toHaveBeenCalled()
    expect(onApplied).toHaveBeenCalledTimes(1)
    expect(addButton(1)).toBeEnabled()
  })
})

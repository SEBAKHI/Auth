import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen, waitFor, within } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { beforeEach, describe, expect, it, vi } from "vitest"

import type { PasswordPolicy } from "@authsystem/api/password-policy"
import { RecentProofContext } from "@authsystem/auth/recent-proof"
import { en } from "@authsystem/i18n/locales/en"

import { UserFormDialog } from "./user-form-dialog"

const { get, post, policyState } = vi.hoisted(() => ({
  get: vi.fn(),
  post: vi.fn(),
  policyState: { current: undefined as PasswordPolicy | undefined },
}))

vi.mock("@authsystem/api/client", () => ({
  api: {
    GET: (...args: unknown[]) => get(...args),
    POST: (...args: unknown[]) => post(...args),
    PUT: vi.fn(),
  },
}))

vi.mock("@authsystem/api/password-policy", async (importOriginal) => {
  const actual =
    await importOriginal<typeof import("@authsystem/api/password-policy")>()
  return {
    ...actual,
    usePasswordPolicy: () => ({ policy: policyState.current, isPending: false }),
  }
})

const proof = vi.fn<(send: () => Promise<unknown>) => Promise<unknown>>()

const LONG_MINIMUM: PasswordPolicy = {
  minimumLength: 32,
  requireUppercase: true,
  requireLowercase: true,
  requireDigit: true,
  requireSpecialCharacter: true,
}

function renderDialog(
  canAssignRole = false,
  defaultAccountType?: "team" | "user"
) {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  })
  const onOpenChange = vi.fn()
  const tree = () => (
    <QueryClientProvider client={queryClient}>
      <RecentProofContext value={proof as never}>
        <UserFormDialog
          open
          onOpenChange={onOpenChange}
          canAssignRole={canAssignRole}
          defaultAccountType={defaultAccountType}
        />
      </RecentProofContext>
    </QueryClientProvider>
  )
  const { rerender } = render(tree())
  return { onOpenChange, queryClient, rerender: () => rerender(tree()) }
}

function passwordInput() {
  return screen.getByLabelText(en.users.password) as HTMLInputElement
}

async function fillTheRest() {
  const user = userEvent.setup()
  await user.type(screen.getByLabelText(en.common.email), "new@example.test")
  await user.type(screen.getByLabelText(en.users.firstName), "New")
  await user.type(screen.getByLabelText(en.users.lastName), "Operator")
  return user
}

function sentBody() {
  const [, options] = post.mock.calls[0] as [
    string,
    {
      body: {
        password: string
        requirePasswordChange: boolean
        accountType: number
      }
    },
  ]
  return options.body
}

describe("UserFormDialog with a generated password", () => {
  beforeEach(() => {
    post.mockReset()
    proof.mockReset()
    // What an API that knows requirePasswordChange answers for a ticked box.
    post.mockResolvedValue({
      data: { mustChangePassword: true },
      error: undefined,
    })
    policyState.current = undefined
  })

  it("opens with a random password on screen and the first-sign-in change asked for", () => {
    renderDialog()

    expect(passwordInput().value).toHaveLength(20)
    expect(passwordInput()).toHaveAttribute("type", "text")
    expect(
      screen.getByRole("checkbox", { name: en.users.requirePasswordChange })
    ).toBeChecked()
  })

  it.each([
    [undefined, null, 1],
    ["user", null, 2],
    ["user", en.users.accountTypes.team, 1],
  ] as const)(
    "creates the account as what the open tab lists (%s), unless another type is chosen (%s)",
    async (tab, chosen, sent) => {
      renderDialog(false, tab)
      const user = await fillTheRest()
      if (chosen) {
        await user.click(screen.getByRole("radio", { name: chosen }))
      }
      await user.click(screen.getByRole("button", { name: en.common.create }))

      await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
      expect(sentBody().accountType).toBe(sent)
    }
  )

  it("keeps a type chosen when its button is pressed twice", async () => {
    renderDialog()
    // The choice says what it is of: a label cannot name a group by itself.
    expect(
      screen.getByRole("radiogroup", { name: en.users.accountType })
    ).toBeVisible()
    const user = userEvent.setup()
    const team = screen.getByRole("radio", { name: en.users.accountTypes.team })
    await user.click(team)

    expect(team).toBeChecked()
  })

  it("sends that password with the change asked for, then shows it once to hand over", async () => {
    const { onOpenChange } = renderDialog()
    const generated = passwordInput().value

    const user = await fillTheRest()
    await user.click(screen.getByRole("button", { name: en.common.create }))

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
    expect(sentBody()).toMatchObject({
      password: generated,
      requirePasswordChange: true,
    })
    await waitFor(() => expect(onOpenChange).toHaveBeenCalledWith(false))

    const reveal = await screen.findByRole("dialog", { name: en.users.created })
    const shown = within(reveal).getByDisplayValue(generated)
    // Read out character by character: a symbol at either end keeps its side
    // in a right-to-left console.
    expect(shown).toHaveAttribute("dir", "ltr")
    expect(reveal).toHaveTextContent("new@example.test")

    // The footer button and the corner button are both "Close"; either one
    // drops the password.
    const [close] = within(reveal).getAllByRole("button", {
      name: en.common.close,
    })
    await user.click(close)
    await waitFor(() =>
      expect(
        screen.queryByRole("dialog", { name: en.users.created })
      ).not.toBeInTheDocument()
    )
  })

  it("keeps the password nowhere but the reveal once the account exists", async () => {
    const { queryClient } = renderDialog()

    const user = await fillTheRest()
    await user.click(screen.getByRole("button", { name: en.common.create }))
    await screen.findByRole("dialog", { name: en.users.created })

    // Neither the form nor the mutation (its variables) holds it any more.
    expect(passwordInput().value).toBe("")
    await waitFor(() =>
      expect(queryClient.getMutationCache().getAll()).toHaveLength(0)
    )
  })

  it("sends no change request when the administrator unticks it", async () => {
    renderDialog()
    const user = await fillTheRest()

    await user.click(
      screen.getByRole("checkbox", { name: en.users.requirePasswordChange })
    )
    await user.click(screen.getByRole("button", { name: en.common.create }))

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
    expect(sentBody().requirePasswordChange).toBe(false)
  })

  // An API from before requirePasswordChange skips the member and answers
  // false: the administrator saw the box ticked, so the reveal says so.
  it.each([
    ["ticked, the API answers false", true, false, true],
    ["ticked, the API answers true", true, true, false],
    ["unticked, the API answers false", false, false, false],
  ])(
    "%s: the reveal says the change was not recorded only when it was asked for and not reported",
    async (_case, ticked, reported, warns) => {
      post.mockResolvedValue({
        data: { mustChangePassword: reported },
        error: undefined,
      })
      renderDialog()
      const user = await fillTheRest()
      if (!ticked) {
        await user.click(
          screen.getByRole("checkbox", { name: en.users.requirePasswordChange })
        )
      }
      await user.click(screen.getByRole("button", { name: en.common.create }))

      const reveal = await screen.findByRole("dialog", {
        name: en.users.created,
      })
      if (warns) {
        expect(reveal).toHaveTextContent(en.users.passwordChangeNotRecorded)
      } else {
        expect(reveal).not.toHaveTextContent(en.users.passwordChangeNotRecorded)
      }
    }
  )

  it("fits the prefill to a minimum above twenty known at opening", () => {
    policyState.current = LONG_MINIMUM
    renderDialog()

    expect(passwordInput().value).toHaveLength(32)
  })

  it("lengthens an untouched prefill when the policy arrives after opening", () => {
    const { rerender } = renderDialog()
    expect(passwordInput().value).toHaveLength(20)

    policyState.current = LONG_MINIMUM
    rerender()

    expect(passwordInput().value).toHaveLength(32)
  })

  it("leaves a typed password alone when the policy arrives after opening", async () => {
    const { rerender } = renderDialog()
    const user = userEvent.setup()
    await user.clear(passwordInput())
    await user.type(passwordInput(), "Typed-by-hand-9!")

    policyState.current = LONG_MINIMUM
    rerender()

    expect(passwordInput().value).toBe("Typed-by-hand-9!")
  })

  describe("with a role to assign", () => {
    const roles = [
      { id: "r-support", name: "Support", canGrant: true },
      { id: "r-super", name: "Super Administrator", canGrant: false },
    ]
    const createdUser = { id: "u-1", mustChangePassword: true }

    async function createWithSupport() {
      get.mockReset().mockResolvedValue({ data: roles })
      renderDialog(true)
      const user = await fillTheRest()
      await user.click(
        screen.getByRole("combobox", { name: en.users.initialRole })
      )
      const options = await screen.findAllByRole("option")
      expect(options.map((option) => option.textContent)).toEqual(["Support"])
      await user.click(options[0])
      await user.click(screen.getByRole("button", { name: en.common.create }))
      return screen.findByRole("dialog", { name: en.users.created })
    }

    it("offers only roles this administrator may give, and assigns the chosen one after creating", async () => {
      post.mockImplementation((path: string) =>
        Promise.resolve(path === "/api/v1/Users" ? { data: createdUser } : {})
      )

      await createWithSupport()

      expect(post.mock.calls.map(([path]) => path)).toEqual([
        "/api/v1/Users",
        "/api/v1/Users/{id}/roles",
      ])
      expect(post.mock.calls[1][1]).toMatchObject({
        params: { path: { id: "u-1" } },
        body: { roleId: "r-support" },
      })
    }, 10_000)

    it("hands over the password before it asks who is assigning the role", async () => {
      // The window that asks may end in a sign-out: opened first, it would take with it
      // the only copy of the password of an account that exists.
      let proved = false
      post.mockImplementation((path: string) =>
        Promise.resolve(
          path === "/api/v1/Users"
            ? { data: createdUser }
            : proved
              ? {}
              : {
                  error: { status: 403, code: "Auth.ReauthenticationRequired" },
                }
        )
      )
      proof.mockImplementation((send) => {
        proved = true
        return send()
      })

      const reveal = await createWithSupport()

      expect(proof).not.toHaveBeenCalled()
      expect(within(reveal).getByRole("textbox")).toHaveDisplayValue(/.{20}/)
      expect(reveal).toHaveTextContent(
        en.users.initialRoleNeedsProof.replace("{{role}}", "Support")
      )

      const [close] = within(reveal).getAllByRole("button", {
        name: en.common.close,
      })
      await userEvent.setup().click(close)
      await waitFor(() => expect(proof).toHaveBeenCalledTimes(1))
      expect(post.mock.calls.map(([path]) => path)).toEqual([
        "/api/v1/Users",
        "/api/v1/Users/{id}/roles",
        "/api/v1/Users/{id}/roles",
      ])
    }, 10_000)

    it("still hands over the password when the role is refused, and says why", async () => {
      // The account exists. Reported as a failed creation, it would be created
      // again, and its only password would never be shown.
      post.mockImplementation((path: string) =>
        Promise.resolve(
          path === "/api/v1/Users"
            ? { data: createdUser }
            : { error: { status: 403 } }
        )
      )

      const reveal = await createWithSupport()

      expect(reveal).toHaveTextContent(
        en.users.initialRoleNotAssigned
          .replace("{{role}}", "Support")
          .replace("{{reason}}", en.errors.feedback.authorization)
      )
      expect(within(reveal).getByRole("textbox")).toHaveDisplayValue(/.{20}/)
    }, 10_000)
  })

  it("keeps the fields few accounts need folded, and opens them on demand", async () => {
    renderDialog()
    expect(
      screen.queryByLabelText(en.users.phoneNumber)
    ).not.toBeInTheDocument()

    await userEvent
      .setup()
      .click(screen.getByRole("button", { name: en.users.moreDetails }))

    expect(screen.getByLabelText(en.users.phoneNumber)).toBeVisible()
  })
})

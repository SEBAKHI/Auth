import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { render, screen } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import * as React from "react"
import {
  MemoryRouter,
  Navigate,
  Outlet,
  RouterProvider,
  createMemoryRouter,
  useLocation,
} from "react-router-dom"
import { describe, expect, it, vi } from "vitest"

import type { Schemas } from "@authsystem/api/types"

/**
 * OI-224: asking for one's own deletion is refused to the only full
 * administrator who can sign in. The profile read says so
 * (`allowedActions.requestDeletion`), and the danger zone then says why instead
 * of offering a form the server would refuse after the emailed code. A profile
 * without the answer (an older API) keeps the form. Deliberate break: ignore
 * the flag.
 */
const { post, auth } = vi.hoisted(() => ({
  post: vi.fn(),
  auth: { logout: vi.fn() },
}))

vi.mock("@authsystem/api/client", () => ({
  api: { POST: post, GET: vi.fn(), DELETE: vi.fn() },
}))

vi.mock("react-i18next", () => ({
  useTranslation: () => ({
    t: (key: string, options?: Record<string, unknown>) =>
      options ? `${key}|${JSON.stringify(options)}` : key,
  }),
  initReactI18next: { type: "3rdParty", init: () => {} },
}))

vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => auth,
}))

import { ProfileDangerZone } from "./profile-danger-zone"

const ME = { id: "user-1", email: "owner@example.com" } as Schemas["UserDto"]

function renderZone(me: Schemas["UserDto"]) {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  })
  render(
    <QueryClientProvider client={client}>
      <MemoryRouter>
        <ProfileDangerZone me={me} />
      </MemoryRouter>
    </QueryClientProvider>
  )
}

describe("the danger zone of the only full administrator", () => {
  it("says why the deletion is not offered, and offers no form", () => {
    renderZone({ ...ME, allowedActions: { requestDeletion: false } })

    expect(
      screen.getByText("accountDeletion.lastFullAdministratorTitle")
    ).toBeVisible()
    expect(
      screen.getByText("accountDeletion.lastFullAdministratorBody")
    ).toBeVisible()
    expect(
      screen.queryByRole("button", { name: "accountDeletion.deleteAccount" })
    ).toBeNull()
  })

  it.each([
    ["allowed", { ...ME, allowedActions: { requestDeletion: true } }],
    ["not said (an older API)", ME],
  ])("offers the deletion when it is %s", (_, me) => {
    renderZone(me)

    expect(
      screen.getByRole("button", { name: "accountDeletion.deleteAccount" })
    ).toBeVisible()
    expect(
      screen.queryByText("accountDeletion.lastFullAdministratorTitle")
    ).toBeNull()
  })
})

describe("a deletion that was scheduled", () => {
  it("lands on the page that says until when, not on the sign-in page of the sign-out", async () => {
    // S14: a sign-out is over in this browser at once, and that page, a route of
    // its own chunk, is still to be loaded. Deliberate break, verified red: the
    // sign-out without waiting for it.
    const graceEndsAtUtc = "2027-01-27T00:00:00Z"
    post.mockImplementation(async (path: string) => ({
      data: path.endsWith("/deletion") ? { graceEndsAtUtc } : undefined,
    }))
    function Guard() {
      const [signedIn, setSignedIn] = React.useState(true)
      React.useEffect(() => {
        auth.logout.mockImplementation(async () => setSignedIn(false))
      }, [])
      return signedIn ? <Outlet /> : <Navigate to="/login" replace />
    }
    function Scheduled() {
      return (
        <p>
          Until {(useLocation().state as Record<string, string>).graceEndsAtUtc}
        </p>
      )
    }
    const router = createMemoryRouter(
      [
        {
          element: <Guard />,
          children: [
            { path: "/profile", element: <ProfileDangerZone me={ME} /> },
          ],
        },
        { path: "/login", element: <p>Sign in</p> },
        {
          path: "/deletion-scheduled",
          lazy: async () => {
            await new Promise((resolve) => setTimeout(resolve, 20))
            return { Component: Scheduled }
          },
        },
      ],
      { initialEntries: ["/profile"] }
    )
    render(
      <QueryClientProvider client={new QueryClient()}>
        <RouterProvider router={router} />
      </QueryClientProvider>
    )
    const user = userEvent.setup()
    const press = async (name: string) =>
      user.click(await screen.findByRole("button", { name }))

    await press("accountDeletion.deleteAccount")
    await press("accountDeletion.sendCode")
    await user.type(
      await screen.findByLabelText("accountDeletion.verificationCode"),
      "123456"
    )
    await press("accountDeletion.continue")
    await user.type(
      await screen.findByLabelText("auth.email"),
      "owner@example.com"
    )
    await press("accountDeletion.scheduleDeletion")

    expect(await screen.findByText(`Until ${graceEndsAtUtc}`)).toBeVisible()
    expect(auth.logout).toHaveBeenCalledTimes(1)
    expect(screen.queryByText("Sign in")).toBeNull()
  })
})

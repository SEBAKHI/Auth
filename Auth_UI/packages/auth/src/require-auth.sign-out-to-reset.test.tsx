import { render, screen } from "@testing-library/react"
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom"
import { afterEach, describe, expect, it, vi } from "vitest"

/**
 * REVIEW 213 F3: the forced password change's "Forgot your current password?" ends the session on
 * its way to the reset form. The page's own navigation lost to this guard (the reset form is a lazy
 * route; the guard sent the signed-out visitor to the sign-in page first, seen in the isolated
 * browser test), so the guard follows the page's note while it is fresh. Deliberate break, verified
 * red: the guard's follow removed (the first case lands on the sign-in page).
 */

const mocks = vi.hoisted(() => ({ status: "unauthenticated" as string }))

vi.mock("@authsystem/api/env", () => ({ API_BASE_URL: "https://api.example.com" }))
vi.mock("./auth-context", () => ({ useAuth: () => ({ status: mocks.status }) }))

import { RequireAuth } from "./require-auth"
import {
  FORGOT_PASSWORD_PATH,
  clearSignOutToPasswordReset,
  noteSignOutToPasswordReset,
} from "./sign-out-to-reset"

function Where({ name }: { name: string }) {
  const location = useLocation()
  return (
    <div data-testid="where">
      {JSON.stringify({ name, path: location.pathname, state: location.state ?? null })}
    </div>
  )
}

function renderAt(path: string) {
  return render(
    <MemoryRouter initialEntries={[path]}>
      <Routes>
        <Route element={<RequireAuth />}>
          <Route path="/force-password-change" element={<Where name="forced" />} />
        </Route>
        <Route path="/login" element={<Where name="login" />} />
        <Route path={FORGOT_PASSWORD_PATH} element={<Where name="forgot" />} />
      </Routes>
    </MemoryRouter>
  )
}

function where() {
  return JSON.parse(screen.getByTestId("where").textContent ?? "{}") as {
    name: string
    state: unknown
  }
}

describe("RequireAuth after a sign-out on its way to the reset form", () => {
  afterEach(() => {
    clearSignOutToPasswordReset()
    vi.useRealTimers()
  })

  it("takes the person to the reset form with the address, in router state", () => {
    noteSignOutToPasswordReset("person@example.test")
    renderAt("/force-password-change")

    expect(where()).toEqual({
      name: "forgot",
      path: FORGOT_PASSWORD_PATH,
      state: { email: "person@example.test" },
    })
  })

  it("sends any other sign-out to the sign-in page, as before", () => {
    renderAt("/force-password-change")

    expect(where().name).toBe("login")
  })

  it("does not follow a note that has gone stale", () => {
    vi.useFakeTimers()
    noteSignOutToPasswordReset("person@example.test")
    vi.advanceTimersByTime(10_001)
    renderAt("/force-password-change")

    expect(where().name).toBe("login")
  })
})

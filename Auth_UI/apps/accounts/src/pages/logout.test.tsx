import { existsSync, readFileSync } from "node:fs"
import { dirname, join } from "node:path"

import { act, fireEvent, render, screen, waitFor } from "@testing-library/react"
import type * as React from "react"
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"

/**
 * The sign-out confirmation and the return to the relying party (OI-151).
 *
 * The page ends its own session, posts the confirmation, and leaves on a 204
 * alone: back to the application, through the end-session endpoint and by the
 * hash of the registered address, when the URL named a return; else to the
 * signed-out page. Until a 204 it stays, says so, and asks again (OI-184).
 * Cancel is the profile.
 *
 * The real API client, with the network stubbed: what counts as the server's
 * confirmation is part of what is under test.
 */

const { auth } = vi.hoisted(() => ({
  auth: {
    status: "authenticated" as
      "authenticated" | "unauthenticated" | "unavailable",
    logout: vi.fn(),
  },
}))

vi.mock("@authsystem/auth/auth-context", () => ({ useAuth: () => auth }))
// The header has its own tests (flow-branding.test.tsx).
vi.mock("@authsystem/auth/flow-branding", () => ({
  useFlowBranding: () => ({
    appBranding: { name: "Partner Shop", logoUrl: null, logoUrlDark: null },
    layout: { appName: "Partner Shop", appLogoUrl: null, appLogoUrlDark: null },
  }),
}))
// The layout's chrome (branding, toggles) is not under test here.
vi.mock("@authsystem/ui/auth-layout", () => ({
  AuthLayout: ({
    title,
    children,
  }: {
    title: React.ReactNode
    children: React.ReactNode
  }) => (
    <main>
      <h1>{title}</h1>
      {children}
    </main>
  ),
}))

import { API_BASE_URL } from "@authsystem/api/env"
import { dropSignOuts } from "@authsystem/api/token-store"

import { LogoutConfirmPage } from "./logout"

const HASH = "a".repeat(64)
const RETURN = `/logout?client_id=SHOP&state=xyz&plr=${HASH}`
const RETURN_URL = `${API_BASE_URL}/api/v1/auth/end-session?client_id=SHOP&state=xyz&plr=${HASH}`
const assign = vi.fn()
const reload = vi.fn()
/** The confirmation is the only request of the page: its own session is `auth`'s. */
const post = vi.fn<typeof fetch>()

function Where() {
  const location = useLocation()
  return (
    <output data-testid="where">{location.pathname + location.search}</output>
  )
}

function renderAt(url: string) {
  return render(
    <MemoryRouter initialEntries={[url]}>
      <Routes>
        <Route path="/logout" element={<LogoutConfirmPage />} />
        <Route path="*" element={<Where />} />
      </Routes>
    </MemoryRouter>
  )
}

const answered = (status: number) => async () => new Response(null, { status })
function answer(status: number) {
  post.mockImplementation(answered(status))
}
const lost = async () => {
  throw new TypeError("Failed to fetch")
}
/** Answers only when the request is given up on. */
const givenUpOn: typeof fetch = (_, init) =>
  new Promise((_resolve, reject) =>
    init?.signal?.addEventListener("abort", () =>
      reject(init.signal?.reason as Error)
    )
  )

beforeEach(() => {
  vi.stubGlobal("location", {
    assign,
    reload,
    href: "https://accounts.example.com/logout",
  })
  vi.stubGlobal("fetch", post)
  auth.status = "authenticated"
  auth.logout.mockResolvedValue(undefined)
})

afterEach(() => {
  vi.useRealTimers()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
  vi.clearAllMocks()
})

const press = () =>
  fireEvent.click(
    screen.getByRole("button", { name: "End sign-in on this browser" })
  )

async function confirm() {
  press()
  await waitFor(() => expect(assign).toHaveBeenCalledTimes(1))
  return String(assign.mock.calls[0]?.[0])
}

describe("LogoutConfirmPage", () => {
  it("confirmed with a 204 and a return named: goes back through the end-session endpoint by the hash", async () => {
    answer(204)
    renderAt(`/logout?client_id=SHOP&state=xyz&plr=${HASH}`)

    const destination = await confirm()

    expect(post).toHaveBeenCalledTimes(1)
    expect(post).toHaveBeenCalledWith(
      `${API_BASE_URL}/api/v1/Auth/end-session`,
      expect.objectContaining({ method: "POST" })
    )
    // Its own session first: over in this browser whatever comes of the request.
    expect(auth.logout).toHaveBeenCalledTimes(1)
    expect(auth.logout.mock.invocationCallOrder[0]).toBeLessThan(
      post.mock.invocationCallOrder[0]
    )
    expect(destination).toBe(
      `${API_BASE_URL}/api/v1/auth/end-session?client_id=SHOP&state=xyz&plr=${HASH}`
    )
  })

  it("without a state: the return carries none", async () => {
    answer(204)
    renderAt(`/logout?client_id=SHOP&plr=${HASH}`)

    expect(await confirm()).toBe(
      `${API_BASE_URL}/api/v1/auth/end-session?client_id=SHOP&plr=${HASH}`
    )
  })

  it("a signed-out visitor: no own session to end, and still goes back on a 204", async () => {
    answer(204)
    auth.status = "unauthenticated"
    renderAt(`/logout?client_id=SHOP&state=xyz&plr=${HASH}`)

    expect(await confirm()).toContain("/api/v1/auth/end-session?")
    expect(auth.logout).not.toHaveBeenCalled()
  })

  it("with this app's account unreadable: its own session ends all the same, and the answer is waited for", async () => {
    answer(204)
    auth.status = "unavailable"
    renderAt(`/logout?client_id=SHOP&state=xyz&plr=${HASH}`)

    expect(await confirm()).toContain("/api/v1/auth/end-session?")
    expect(auth.logout.mock.calls).toEqual([[{ untilAnswered: true }]])
  })

  it("goes back only once its own sign-out was answered", async () => {
    // Deliberate break, verified red: the return without that wait.
    let ownAnswer: () => void = () => {}
    auth.logout.mockReturnValue(
      new Promise<void>((resolve) => (ownAnswer = resolve))
    )
    answer(204)
    renderAt(`/logout?client_id=SHOP&state=xyz&plr=${HASH}`)

    press()
    await act(() => new Promise((resolve) => setTimeout(resolve, 20)))
    expect(assign).not.toHaveBeenCalled()

    await act(async () => ownAnswer())
    expect(String(assign.mock.calls[0]?.[0])).toContain(
      "/api/v1/auth/end-session?"
    )
  })

  it("without a return named: leaves on the 204, and the signed-out page finishes its own", async () => {
    // Deliberate break, verified red: its own sign-out waited for in every case.
    auth.logout.mockReturnValue(new Promise<void>(() => {}))
    answer(204)
    renderAt("/logout?client_id=SHOP&state=xyz")

    expect(await confirm()).toBe("/signed-out?client_id=SHOP&state=xyz")
  })

  it("a 204 but this app's own sign-out threw in this browser: the signed-out page, never the return", async () => {
    answer(204)
    const reported = vi.spyOn(console, "error").mockImplementation(() => {})
    auth.logout.mockRejectedValue(new Error("offline"))
    renderAt(`/logout?client_id=SHOP&state=xyz&plr=${HASH}`)

    expect(await confirm()).toBe("/signed-out?client_id=SHOP&state=xyz")
    expect(reported).toHaveBeenCalledTimes(1)
  })

  it("a 204 without a return named: the signed-out page, as before", async () => {
    answer(204)
    renderAt("/logout?client_id=SHOP&state=xyz")

    expect(await confirm()).toBe("/signed-out?client_id=SHOP&state=xyz")
  })

  for (const [label, url] of [
    [
      "a hash that is not 64 lowercase hex",
      `/logout?client_id=SHOP&state=xyz&plr=${"A".repeat(64)}`,
    ],
    [
      "a whole address in its place",
      `/logout?client_id=SHOP&state=xyz&plr=${encodeURIComponent("https://evil.example.net/")}`,
    ],
    ["no client_id", `/logout?state=xyz&plr=${HASH}`],
  ] as const) {
    it(`a 204 with ${label}: the signed-out page`, async () => {
      answer(204)
      renderAt(url)

      expect(await confirm()).toMatch(/^\/signed-out(\?|$)/)
    })
  }

  for (const url of [
    `/logout?client_id=SHOP&state=xyz&plr=${HASH}`,
    `/logout?client_id=SHOP&plr=${HASH}`,
  ]) {
    it(`Cancel goes to the profile, never the return (${url.includes("state") ? "with" : "without"} state)`, async () => {
      renderAt(url)

      // "Keep me signed in on this browser" is the Cancel of this screen.
      fireEvent.click(
        screen.getByRole("link", { name: "Keep me signed in on this browser" })
      )

      expect(await screen.findByTestId("where")).toHaveTextContent(
        /^\/profile$/
      )
      expect(post).not.toHaveBeenCalled()
      expect(assign).not.toHaveBeenCalled()
    })
  }

  it("two sign-outs in a row from the same tab, same return and no state: both go back", async () => {
    // Nothing on this side remembers an earlier sign-out: whether to go back is
    // the server's to decide, each time.
    answer(204)
    const first = renderAt(`/logout?client_id=SHOP&plr=${HASH}`)
    expect(await confirm()).toBe(
      `${API_BASE_URL}/api/v1/auth/end-session?client_id=SHOP&plr=${HASH}`
    )
    first.unmount()
    assign.mockClear()

    renderAt(`/logout?client_id=SHOP&plr=${HASH}`)
    expect(await confirm()).toBe(
      `${API_BASE_URL}/api/v1/auth/end-session?client_id=SHOP&plr=${HASH}`
    )
  })

  describe("until the server has confirmed it (OI-184)", () => {
    const TITLE = "Sign-out isn't finished yet"
    const pass = (ms: number) => act(() => vi.advanceTimersByTimeAsync(ms))
    const theButton = () => screen.getByRole("button", { name: "Try again" })

    /** The page says it, offers one button and no way out, and went nowhere. */
    function expectUnfinished() {
      expect(screen.getByRole("heading")).toHaveTextContent(TITLE)
      const text = screen.getByText(
        /^The server hasn't confirmed the sign-out yet\./
      )
      // A title that changes is not read aloud.
      expect(text).toHaveAttribute("aria-live", "polite")
      expect(screen.getAllByRole("button")).toEqual([theButton()])
      expect(screen.queryByRole("link")).toBeNull()
      expect(assign).not.toHaveBeenCalled()
    }

    // Deliberate break, verified red: the page leaving on a 429.
    it.each<[string, () => Promise<Response>]>([
      ["a 503", answered(503)],
      ["a 429", answered(429)],
      ["a 403", answered(403)],
      ["a 400", answered(400)],
      ["a request lost on the network", lost],
    ])(
      "%s: the page stays, says so, and asks again after 15 seconds",
      async (_, given) => {
        post.mockImplementation(given)
        vi.useFakeTimers()
        renderAt(RETURN)

        press()
        await pass(0)
        expectUnfinished()
        expect(theButton()).toBeEnabled()
        // Its own session does not depend on that request, and ends once.
        expect(auth.logout).toHaveBeenCalledTimes(1)

        for (const asked of [2, 3, 4]) {
          await pass(14_900)
          expect(post).toHaveBeenCalledTimes(asked - 1)
          await pass(200)
          expect(post).toHaveBeenCalledTimes(asked)
          expectUnfinished()
        }
        expect(auth.logout).toHaveBeenCalledTimes(1)
      }
    )

    it("no answer: says so after 3 seconds, and asks again 15 seconds after giving up", async () => {
      post.mockImplementation(givenUpOn)
      vi.useFakeTimers()
      renderAt(RETURN)

      press()
      await pass(2_900)
      expect(screen.getByRole("heading")).not.toHaveTextContent(TITLE)
      await pass(200)
      expectUnfinished()
      // One request at a time: this one is still on its way.
      expect(theButton()).toBeDisabled()

      await pass(17_000)
      expect(theButton()).toBeEnabled()
      await pass(14_800)
      expect(post).toHaveBeenCalledTimes(1)
      await pass(300)
      expect(post).toHaveBeenCalledTimes(2)
      expect(theButton()).toBeDisabled()
      expectUnfinished()
    })

    it("Try again asks at once, and cannot be pressed twice", async () => {
      answer(503)
      vi.useFakeTimers()
      renderAt(RETURN)
      press()
      await pass(5_000)
      post.mockImplementation(givenUpOn)

      fireEvent.click(theButton())

      expect(post).toHaveBeenCalledTimes(2)
      expect(theButton()).toBeDisabled()
      fireEvent.click(theButton())
      // The turn that was due is this request's.
      await pass(15_000)
      expect(post).toHaveBeenCalledTimes(2)
      expectUnfinished()
    })

    it.each([
      ["with a return named: back to the application", RETURN, RETURN_URL],
      [
        "without one: the signed-out page",
        "/logout?client_id=SHOP&state=xyz",
        "/signed-out?client_id=SHOP&state=xyz",
      ],
    ])(
      "a 204 at a later turn, %s, by itself",
      async (_, address, destination) => {
        post.mockImplementationOnce(answered(429)).mockImplementation(givenUpOn)
        vi.useFakeTimers()
        renderAt(address)
        press()
        await pass(0)
        await pass(15_100)
        expect(post).toHaveBeenCalledTimes(2)
        expectUnfinished()

        answer(204)
        await pass(20_000)
        await pass(15_100)

        expect(assign.mock.calls).toEqual([[destination]])
        await pass(60_000)
        expect(post).toHaveBeenCalledTimes(3)
        expect(assign).toHaveBeenCalledTimes(1)
      }
    )

    it("from the click on, neither button can be pressed", () => {
      post.mockImplementation(givenUpOn)
      renderAt(RETURN)

      press()

      // In the same step as the click: closing the page now does not stop it.
      expect(post).toHaveBeenCalledTimes(1)
      const buttons = screen.getAllByRole("button")
      expect(buttons).toHaveLength(2)
      for (const button of buttons) expect(button).toBeDisabled()
      expect(buttons[1]).toHaveTextContent("Keep me signed in on this browser")
      expect(screen.queryByRole("link")).toBeNull()
    })

    it.each([
      ["while a request is on its way", givenUpOn],
      ["between two requests", answered(503)],
      // Deliberate break, verified red: the page not asking again before it leaves.
      ["while only its own sign-out is unanswered", answered(204)],
    ])(
      "somebody signed in here since, %s: the page starts again, and their session is not ended",
      async (_, given) => {
        let ownAnswer: () => void = () => {}
        auth.logout.mockReturnValue(
          new Promise<void>((resolve) => (ownAnswer = resolve))
        )
        post.mockImplementation(given)
        vi.useFakeTimers()
        renderAt(RETURN)
        press()
        await pass(5_000)
        expect(reload).not.toHaveBeenCalled()

        // What a sign-in in any tab of this app does.
        act(() => dropSignOuts())

        expect(reload).toHaveBeenCalledTimes(1)
        ownAnswer()
        await pass(60_000)
        expect(post).toHaveBeenCalledTimes(1)
        expect(assign).not.toHaveBeenCalled()
      }
    )

    it("stores nothing, and asks no more once the page is left", async () => {
      window.localStorage.clear()
      window.sessionStorage.clear()
      answer(503)
      vi.useFakeTimers()
      const page = renderAt(RETURN)
      press()
      await pass(5_000)
      expectUnfinished()
      expect(window.localStorage).toHaveLength(0)
      expect(window.sessionStorage).toHaveLength(0)

      page.unmount()
      await pass(60_000)

      expect(post).toHaveBeenCalledTimes(1)
    })
  })

  it("names the parameter exactly as the server reads it", () => {
    // The one manual bridge between the two sides: the server binds the hash
    // from the query parameter its PostLogoutReturnHash.Parameter names.
    let dir = process.cwd()
    let source: string | null = null
    for (let i = 0; i < 8 && source === null; i++) {
      const candidate = join(
        dir,
        "Auth/Auth.Application/Features/Authentication/EndSession/PostLogoutReturnHash.cs"
      )
      if (existsSync(candidate)) source = readFileSync(candidate, "utf8")
      dir = dirname(dir)
    }
    expect(source).not.toBeNull()
    expect(source).toMatch(/public const string Parameter = "plr";/)
    const page = readFileSync(join(__dirname, "logout.tsx"), "utf8")
    expect(page).toMatch(/const RETURN_HASH_PARAM = "plr"/)
  })
})

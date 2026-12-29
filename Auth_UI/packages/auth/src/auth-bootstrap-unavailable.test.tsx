import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import {
  act,
  cleanup,
  fireEvent,
  render,
  screen,
  waitFor,
} from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

/**
 * S14: a server that does not answer for a moment signs nobody out. While a
 * session is held and its account cannot be read, the page that was asked for
 * says so in its place, with "Try again". The person's own sign-out is said at
 * once, and the server is told as soon as it answers.
 *
 * The real provider and guard over the real API client, with the network
 * stubbed, loaded afresh per test as in auth-context.logout.test.tsx.
 */

const { toastError } = vi.hoisted(() => ({ toastError: vi.fn() }))
vi.mock("sonner", () => ({ toast: { error: toastError, success: vi.fn() } }))

const REFRESH_KEY = "auth.refreshToken"
const LOGOUT_PENDING_KEY = "auth.logoutPending"
const SENTINEL = "__cookie__"
const TITLE = "Your account can't be opened right now"

const JANE = {
  id: "11111111-1111-1111-1111-111111111111",
  email: "jane@one.example",
  firstName: "Jane",
  lastName: "Doe",
  preferredLanguage: "en",
  timeZone: "UTC",
  roles: [],
  permissions: [],
}
const SAM = {
  ...JANE,
  id: "22222222-2222-2222-2222-222222222222",
  email: "sam@two.example",
}

let sequence = 0
function accessToken(account = JANE): string {
  sequence += 1
  const payload = {
    sub: account.id,
    sid: `S-${account.id}`,
    jti: sequence,
    exp: Math.floor(Date.now() / 1000) + 900,
  }
  return `h.${btoa(JSON.stringify(payload)).replace(/=+$/, "")}.s`
}

function json(
  status: number,
  body: unknown,
  headers: Record<string, string> = {}
): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { "content-type": "application/json", ...headers },
  })
}

const rateLimited = () =>
  json(429, { code: "Http.RateLimited" }, { "Retry-After": "7" })
const unavailable = () => json(503, { code: "Http.Unavailable" })
const unauthenticated = () => json(401, { code: "Http.Unauthenticated" })
const noAnswer = (): Response => {
  throw new TypeError("Failed to fetch")
}
/** Answers only when the request is given up on, as the browser reports a time limit. */
const givenUpOn = (init?: RequestInit) =>
  new Promise<Response>((_, reject) => {
    const signal = init?.signal
    if (signal?.aborted) reject(signal.reason as Error)
    signal?.addEventListener("abort", () => reject(signal.reason as Error))
  })

type Answer = (init?: RequestInit) => Response | Promise<Response>
/** What each endpoint answers: the queue first, then its last entry for good. */
let server: Record<
  "me" | "refresh" | "login" | "logout" | "cookieLogout",
  Answer[]
>
/** Each request as it was sent, with whether this browser still held its session then. */
let sent: { path: string; sessionHeld: boolean; sessionId?: string }[]

const ENDPOINTS: Record<string, keyof typeof server> = {
  "/api/v1/auth/me": "me",
  "/api/v1/auth/refresh": "refresh",
  "/api/v1/auth/login": "login",
  "/api/v1/auth/logout": "logout",
  "/api/v1/auth/logout/cookie": "cookieLogout",
}
const count = (endpoint: keyof typeof server) =>
  sent.filter(({ path }) => ENDPOINTS[path] === endpoint).length

function Where() {
  const { pathname, search } = useLocation()
  return <output data-testid="where">{pathname + search}</output>
}

type Auth = ReturnType<typeof import("./auth-context").useAuth>

/** What the page was told of an unfinished sign-out, each change once (OI-184). */
let told: boolean[]

async function open(address = "/profile?tab=security") {
  vi.resetModules()
  await import("@authsystem/i18n")
  const { AuthProvider, useAuth } = await import("./auth-context")
  const { RequireAnonymous, RequireAuth } = await import("./require-auth")
  const seen: { auth: Auth | null } = { auth: null }
  function Probe({ onAuth }: { onAuth: (auth: Auth) => void }) {
    onAuth(useAuth())
    return null
  }

  render(
    <QueryClientProvider client={new QueryClient()}>
      <MemoryRouter initialEntries={[address]}>
        <AuthProvider>
          <Probe
            onAuth={(auth) => {
              seen.auth = auth
              if (told.at(-1) !== auth.signOutUnfinished)
                told.push(auth.signOutUnfinished)
            }}
          />
          <Where />
          <Routes>
            <Route element={<RequireAuth />}>
              <Route path="/profile" element={<Page />} />
            </Route>
            <Route element={<RequireAnonymous />}>
              <Route path="/login" element={<h1>Sign in</h1>} />
            </Route>
          </Routes>
        </AuthProvider>
      </MemoryRouter>
    </QueryClientProvider>
  )

  function Page() {
    const { user } = useAuth()
    return (
      <>
        <h1>Profile of {user?.email}</h1>
        <input aria-label="Note" />
      </>
    )
  }

  return () => seen.auth!
}

const theScreen = () => screen.findByRole("heading", { name: TITLE })
const retry = () => screen.getByRole("button", { name: /Try again$/ })

beforeEach(() => {
  window.localStorage.clear()
  window.sessionStorage.clear()
  window.localStorage.setItem(REFRESH_KEY, SENTINEL)
  toastError.mockReset()
  // A tab an earlier test left behind would hand this one its token.
  vi.stubGlobal("BroadcastChannel", undefined)
  sent = []
  told = []
  server = {
    me: [() => json(200, JANE)],
    refresh: [
      () => json(200, { accessToken: accessToken(), refreshToken: SENTINEL }),
    ],
    login: [
      () =>
        json(200, {
          token: { accessToken: accessToken(SAM), refreshToken: SENTINEL },
          user: SAM,
        }),
    ],
    logout: [() => new Response(null, { status: 204 })],
    cookieLogout: [() => json(200, { ended: true })],
  }
  vi.stubGlobal(
    "fetch",
    vi.fn(async (input: unknown, init?: RequestInit) => {
      // As in a browser: one given up on before it is made is not sent.
      if (init?.signal?.aborted) throw init.signal.reason as Error
      const url = input instanceof Request ? input.url : String(input)
      const path = new URL(url).pathname.toLowerCase()
      sent.push({
        path,
        sessionHeld: window.localStorage.getItem(REFRESH_KEY) !== null,
        // The session that a sign-out by the cookie names.
        sessionId: (
          JSON.parse(String(init?.body ?? "{}")) as { sessionId?: string }
        ).sessionId,
      })
      const answers = server[ENDPOINTS[path]]
      if (!answers) return json(200, {})
      return (answers.length > 1 ? answers.shift()! : answers[0])(init)
    })
  )
})

afterEach(() => {
  cleanup()
  vi.useRealTimers()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
  vi.resetModules()
})

describe("an account that cannot be read now", () => {
  it.each([
    [
      "the network fails",
      () => (server.me = [noAnswer]),
      /server couldn’t be reached/,
    ],
    [
      "the server fails",
      () => (server.me = [unavailable]),
      /service couldn’t complete the action/,
    ],
    [
      "the server asks to wait",
      () => (server.me = [rateLimited]),
      /Too many requests were sent/,
    ],
    [
      "no token can be had for it: 429",
      () => (server.refresh = [rateLimited]),
      /Too many requests were sent/,
    ],
    [
      "no token can be had for it: no answer",
      () => (server.refresh = [noAnswer]),
      /server couldn’t be reached/,
    ],
  ])(
    "when %s, the page says so in its place and the session stays",
    async (_, given, sentence) => {
      given()
      await open()

      await theScreen()
      expect(screen.getByRole("alert")).toHaveTextContent(sentence)
      expect(screen.getByTestId("where")).toHaveTextContent(
        "/profile?tab=security"
      )
      expect(window.localStorage.getItem(REFRESH_KEY)).toBe(SENTINEL)
      // Said by the screen itself, once.
      expect(toastError).not.toHaveBeenCalled()
    }
  )

  it("is given up on after 20 seconds without an answer", async () => {
    server.me = [unavailable, givenUpOn]
    await open()
    await theScreen()
    vi.useFakeTimers()

    fireEvent.click(retry())
    await act(() => vi.advanceTimersByTimeAsync(19_900))
    expect(count("me")).toBe(2)
    expect(retry()).toBeDisabled()

    await act(() => vi.advanceTimersByTimeAsync(200))
    expect(retry()).toBeEnabled()
    expect(screen.getByRole("alert")).toHaveTextContent(
      /server couldn’t be reached/
    )
    expect(window.localStorage.getItem(REFRESH_KEY)).toBe(SENTINEL)
  })

  it("keeps nobody from the sign-in page: signing in again is a way on", async () => {
    // Deliberate break, verified red: the page that says so, in its place there too.
    server.me = [unavailable]
    const auth = await open("/login")

    expect(
      await screen.findByRole("heading", { name: "Sign in" })
    ).toBeInTheDocument()
    expect(auth().status).toBe("unavailable")
    expect(screen.getByTestId("where")).toHaveTextContent("/login")
  })

  it("opens the page that was asked for on Try again, and asks for nothing by itself", async () => {
    const user = userEvent.setup()
    server.me = [unavailable, () => json(200, JANE)]
    await open()
    await theScreen()
    expect(count("me")).toBe(1)

    await user.click(retry())

    expect(
      await screen.findByRole("heading", {
        name: "Profile of jane@one.example",
      })
    ).toBeInTheDocument()
    expect(screen.getByTestId("where")).toHaveTextContent(
      "/profile?tab=security"
    )
    expect(toastError).not.toHaveBeenCalled()
  })

  it("announces every failure after the first, and leaves nothing to press twice meanwhile", async () => {
    const user = userEvent.setup()
    let answer: (response: Response) => void = () => {}
    server.me = [
      unavailable,
      () => new Promise((resolve) => (answer = resolve)),
      noAnswer,
    ]
    await open()
    await theScreen()

    await user.click(retry())
    await waitFor(() => expect(count("me")).toBe(2))
    expect(retry()).toBeDisabled()
    expect(screen.getByRole("button", { name: "Sign out" })).toBeDisabled()
    await act(async () => answer(unavailable()))

    await waitFor(() => expect(toastError).toHaveBeenCalledTimes(1))
    expect(toastError).toHaveBeenLastCalledWith(
      expect.stringMatching(/service couldn’t complete the action/)
    )
    await user.click(retry())
    await waitFor(() => expect(toastError).toHaveBeenCalledTimes(2))
    expect(screen.getByRole("alert")).toHaveTextContent(
      /server couldn’t be reached/
    )
  })

  it("leads to the sign-in page on Sign out", async () => {
    const user = userEvent.setup()
    server.me = [unavailable]
    await open()
    await theScreen()

    await user.click(screen.getByRole("button", { name: "Sign out" }))

    expect(
      await screen.findByRole("heading", { name: "Sign in" })
    ).toBeInTheDocument()
    expect(window.localStorage.getItem(REFRESH_KEY)).toBeNull()
  })

  it("asks once more after a 401 with the session still held: the client renewed in between", async () => {
    // Deliberate break, verified red: the first 401 taken for the answer.
    server.me = [unauthenticated, () => json(200, JANE)]
    await open()

    expect(
      await screen.findByRole("heading", {
        name: "Profile of jane@one.example",
      })
    ).toBeInTheDocument()
    expect(count("me")).toBe(2)
  })

  it("opens on the account the server names, whatever the token calls it, when nobody signed in meanwhile", async () => {
    // Deliberate break, verified red: the token compared without asking whether
    // a sign-in came. The page then loads for ever.
    server.refresh = [
      () =>
        json(200, { accessToken: accessToken(SAM), refreshToken: SENTINEL }),
    ]
    await open()

    expect(
      await screen.findByRole("heading", {
        name: "Profile of jane@one.example",
      })
    ).toBeInTheDocument()
  })

  it("is signed out, as ever, on the server's final word", async () => {
    server.refresh = [() => json(404, { code: "Auth.RefreshTokenNotFound" })]
    await open()

    expect(
      await screen.findByRole("heading", { name: "Sign in" })
    ).toBeInTheDocument()
    expect(window.localStorage.getItem(REFRESH_KEY)).toBeNull()
  })

  it("with an account already loaded, a failed read changes nothing", async () => {
    const user = userEvent.setup()
    server.me = [() => json(200, JANE), noAnswer]
    const auth = await open()
    await user.type(await screen.findByLabelText("Note"), "half a sentence")

    await act(() => auth().refreshUser())

    expect(count("me")).toBe(2)
    expect(auth().status).toBe("authenticated")
    expect(screen.getByLabelText("Note")).toHaveValue("half a sentence")
  })

  it("an answer for the account before a sign-in does not take the new one's place", async () => {
    let answer: (response: Response) => void = () => {}
    server.me = [
      unavailable,
      () => new Promise((resolve) => (answer = resolve)),
    ]
    const auth = await open()
    await theScreen()
    let asked: Promise<void> | undefined
    act(() => {
      asked = auth().refreshUser()
    })
    await waitFor(() => expect(count("me")).toBe(2))

    await act(async () => {
      await auth().login(SAM.email, "pw")
    })
    await act(async () => {
      answer(json(200, JANE))
      await asked
    })

    expect(auth().user?.email).toBe(SAM.email)
  })

  it.each([
    ["a sign-in", SAM.email],
    ["a sign-out", undefined],
  ])(
    "nor does the account read again, answered after %s",
    async (after, email) => {
      // Deliberate break, verified red: the answer taken whatever came since.
      let answer: (response: Response) => void = () => {}
      server.me = [
        () => json(200, JANE),
        () => new Promise((resolve) => (answer = resolve)),
      ]
      const auth = await open()
      await screen.findByRole("heading", { name: /^Profile/ })
      let asked: Promise<boolean> | undefined
      act(() => {
        asked = auth().rereadUser()
      })
      await waitFor(() => expect(count("me")).toBe(2))

      await act(async () => {
        if (after === "a sign-in") await auth().login(SAM.email, "pw")
        else await auth().logout()
      })
      await act(async () => answer(json(200, JANE)))

      expect(await asked).toBe(false)
      expect(auth().user?.email).toBe(email)
    }
  )
})

/**
 * S14: whatever becomes of the request, whoever sits down next meets the sign-in
 * page. The server is told after that.
 */
describe("a sign-out takes effect in this browser at the click", () => {
  const token = async () =>
    (await import("@authsystem/api/token-store")).getAccessToken()

  it("with a server that never answers, and for whoever opens the site next", async () => {
    // Deliberate break, verified red: the request before the clearing.
    server.logout = [givenUpOn]
    server.cookieLogout = [givenUpOn]
    const auth = await open()
    await screen.findByRole("heading", { name: /^Profile/ })
    expect(await token()).not.toBeNull()
    sent = []

    act(() => void auth().logout())

    expect(window.localStorage.getItem(REFRESH_KEY)).toBeNull()
    expect(await token()).toBeNull()
    expect(screen.getByRole("heading")).toHaveTextContent("Sign in")
    expect(
      JSON.parse(window.localStorage.getItem(LOGOUT_PENDING_KEY)!)
    ).toMatchObject({ sid: `S-${JANE.id}` })
    expect(sent).toEqual([{ path: "/api/v1/auth/logout", sessionHeld: false }])

    // The site is closed at that moment, and opened again.
    cleanup()
    sent = []
    await open()

    expect(
      await screen.findByRole("heading", { name: "Sign in" })
    ).toBeInTheDocument()
    expect(sent).toEqual([
      {
        path: "/api/v1/auth/logout/cookie",
        sessionHeld: false,
        sessionId: `S-${JANE.id}`,
      },
    ])
  })
})

describe("a sign-out while the server does not answer", () => {
  it("without a live access token is one request, the cookie's: no renewal only to sign out", async () => {
    server.refresh = [unavailable]
    const auth = await open()
    await theScreen()
    sent = []

    await act(() => auth().logout({ untilAnswered: true }))

    expect(sent).toEqual([
      { path: "/api/v1/auth/logout/cookie", sessionHeld: false },
    ])
    expect(window.localStorage.getItem(LOGOUT_PENDING_KEY)).toBeNull()
  })

  it.each([
    ["429", rateLimited],
    ["503", unavailable],
    ["nothing at all", noAnswer],
  ])(
    "whose bearer request was answered %s goes on with the cookie, bound to its session",
    async (_, answer) => {
      // Deliberate breaks, verified red: the cookie's sign-out after a 401 only,
      // and one that names no session.
      server.logout = [answer]
      const auth = await open()
      await screen.findByRole("heading", { name: /^Profile/ })
      sent = []

      await act(() => auth().logout({ untilAnswered: true }))

      expect(sent).toEqual([
        { path: "/api/v1/auth/logout", sessionHeld: false },
        {
          path: "/api/v1/auth/logout/cookie",
          sessionHeld: false,
          sessionId: `S-${JANE.id}`,
        },
      ])
      expect(window.localStorage.getItem(LOGOUT_PENDING_KEY)).toBeNull()
    }
  )

  it("is said at once; only a page that leaves the app waits for the answer", async () => {
    const user = userEvent.setup()
    let answer: (response: Response) => void = () => {}
    server.refresh = [unavailable]
    server.cookieLogout = [() => new Promise((resolve) => (answer = resolve))]
    const auth = await open()
    await theScreen()

    await user.click(screen.getByRole("button", { name: "Sign out" }))
    expect(
      await screen.findByRole("heading", { name: "Sign in" })
    ).toBeInTheDocument()
    expect(window.localStorage.getItem(LOGOUT_PENDING_KEY)).not.toBeNull()

    await act(async () => answer(json(200, { ended: true })))
    await waitFor(() =>
      expect(window.localStorage.getItem(LOGOUT_PENDING_KEY)).toBeNull()
    )

    const settled = vi.fn()
    let done: Promise<void> | undefined
    act(() => {
      done = auth().logout({ untilAnswered: true }).then(settled)
    })
    await act(() => new Promise((resolve) => setTimeout(resolve, 20)))
    expect(settled).not.toHaveBeenCalled()
    await act(async () => {
      answer(json(200, { ended: true }))
      await done
    })
    expect(settled).toHaveBeenCalled()
  })

  it("is asked for again every 15 seconds until the server answers, and then no more", async () => {
    server.refresh = [unavailable]
    server.cookieLogout = [
      noAnswer,
      rateLimited,
      unavailable,
      () => json(200, { ended: true }),
    ]
    const auth = await open()
    await theScreen()
    vi.useFakeTimers()

    await act(() => auth().logout({ untilAnswered: true }))
    expect(count("cookieLogout")).toBe(1)
    for (const asked of [2, 3, 4]) {
      await act(() => vi.advanceTimersByTimeAsync(14_900))
      expect(count("cookieLogout")).toBe(asked - 1)
      await act(() => vi.advanceTimersByTimeAsync(100))
      expect(count("cookieLogout")).toBe(asked)
    }
    expect(window.localStorage.getItem(LOGOUT_PENDING_KEY)).toBeNull()

    await act(() => vi.advanceTimersByTimeAsync(60_000))
    expect(count("cookieLogout")).toBe(4)
  })

  it("is not asked for again once somebody signed in", async () => {
    server.refresh = [unavailable]
    server.cookieLogout = [unavailable]
    const auth = await open()
    await theScreen()
    vi.useFakeTimers()
    await act(() => auth().logout({ untilAnswered: true }))
    await act(() => vi.advanceTimersByTimeAsync(15_100))
    expect(count("cookieLogout")).toBe(2)

    await act(async () => {
      await auth().login(SAM.email, "pw")
    })
    await act(() => vi.advanceTimersByTimeAsync(60_000))

    expect(count("cookieLogout")).toBe(2)
    expect(auth().user?.email).toBe(SAM.email)
    expect(window.localStorage.getItem(REFRESH_KEY)).toBe(SENTINEL)
  })
})

/**
 * OI-184: "signed out" is the server's word. Until it came the page may say that the
 * sign-out is not finished, and the caller hears of it once, when it is.
 */
describe("what a page is told of a sign-out", () => {
  const ended = () => json(200, { ended: true })
  const kept = () => json(200, { ended: false })
  const refused = () => json(403, { code: "Auth.FirstPartyOriginRequired" })
  /** Holds a request until the test answers it. */
  function held() {
    let answer: (response: Response) => void = () => {}
    return {
      request: () =>
        new Promise<Response>((resolve) => {
          answer = resolve
        }),
      answer: (response: Response) => act(async () => answer(response)),
    }
  }

  /** Signed in, with no live access token: a sign-out is the cookie's request alone. */
  async function signedIn() {
    server.refresh = [unavailable]
    const auth = await open()
    await theScreen()
    const confirmed = vi.fn()
    vi.useFakeTimers()
    return {
      auth,
      confirmed,
      signOut: () =>
        act(async () => void auth().logout({ onConfirmed: confirmed })),
    }
  }
  const pass = (ms: number) => act(() => vi.advanceTimersByTimeAsync(ms))
  const markIsKept = () =>
    window.localStorage.getItem(LOGOUT_PENDING_KEY) !== null

  it("confirmed at once: the caller is told once, and nothing was ever unfinished", async () => {
    const { confirmed, signOut } = await signedIn()

    await signOut()
    await pass(60_000)

    expect(confirmed).toHaveBeenCalledTimes(1)
    expect(told).toEqual([false])
  })

  it.each([
    ["503", unavailable],
    ["429", rateLimited],
    ["nothing at all", noAnswer],
    ["a proxy's 403 page", () => new Response("<h1>No</h1>", { status: 403 })],
  ])(
    "answered %s: not finished from then on, through later requests, until the server confirms",
    async (_, answer) => {
      const second = held()
      server.cookieLogout = [answer, second.request, ended]
      const { confirmed, signOut } = await signedIn()

      await signOut()
      expect(told).toEqual([false, true])
      expect(markIsKept()).toBe(true)

      await pass(15_000)
      expect(count("cookieLogout")).toBe(2)
      await second.answer(answer === noAnswer ? unavailable() : answer())
      expect(told).toEqual([false, true])
      expect(confirmed).not.toHaveBeenCalled()

      await pass(15_000)
      expect(told).toEqual([false, true, false])
      expect(confirmed).toHaveBeenCalledTimes(1)
      expect(markIsKept()).toBe(false)

      await pass(60_000)
      expect(count("cookieLogout")).toBe(3)
      expect(confirmed).toHaveBeenCalledTimes(1)
    }
  )

  it("without an answer: not finished after 3 seconds, and no sooner", async () => {
    const first = held()
    server.cookieLogout = [first.request]
    const { confirmed, signOut } = await signedIn()

    await signOut()
    await pass(2_900)
    expect(told).toEqual([false])
    await pass(200)
    expect(told).toEqual([false, true])
    expect(confirmed).not.toHaveBeenCalled()

    await first.answer(ended())
    expect(told).toEqual([false, true, false])
    expect(confirmed).toHaveBeenCalledTimes(1)
  })

  it.each([
    ["another session's cookie", kept],
    ["the server's own refusal", refused],
  ])(
    "settled by %s: no longer spoken of, and nobody is told that it ended",
    async (_, answer) => {
      server.cookieLogout = [unavailable, answer]
      const { confirmed, signOut } = await signedIn()

      await signOut()
      await pass(15_000)

      expect(told).toEqual([false, true, false])
      expect(markIsKept()).toBe(false)
      expect(confirmed).not.toHaveBeenCalled()
    }
  )

  it.each<[string, Answer]>([
    ["answered 503", unavailable],
    ["without an answer for 3 seconds", givenUpOn],
  ])(
    "a load that finds a sign-out to finish, %s: not finished either",
    async (_, answer) => {
      window.localStorage.removeItem(REFRESH_KEY)
      window.localStorage.setItem(
        LOGOUT_PENDING_KEY,
        JSON.stringify({ at: Date.now(), sid: "S1" })
      )
      server.cookieLogout = [answer, ended]
      vi.useFakeTimers()
      await open("/login")

      await pass(3_100)
      expect(told).toEqual([false, true])

      await pass(35_000)
      expect(count("cookieLogout")).toBe(2)
      expect(told).toEqual([false, true, false])
    }
  )

  it("is not spoken of while a session is held here", async () => {
    // Deliberate break, verified red: the session not asked about. A tab closed mid
    // sign-out with a body token: both are still here, and the server refuses for now.
    window.localStorage.setItem(REFRESH_KEY, "R0")
    window.localStorage.setItem(
      LOGOUT_PENDING_KEY,
      JSON.stringify({ at: Date.now(), sid: "S1" })
    )
    server.cookieLogout = [unavailable]

    await open()

    await screen.findByRole("heading", { name: /^Profile/ })
    expect(count("cookieLogout")).toBe(1)
    expect(told).toEqual([false])
  })

  it("is over when somebody signs in, and the end of that session is a sign-out of its own", async () => {
    // Deliberate break, verified red: the mark left behind by the sign-in.
    const late = held()
    server.cookieLogout = [unavailable, late.request]
    const { auth, confirmed, signOut } = await signedIn()
    await signOut()
    await pass(15_000)
    expect(told).toEqual([false, true])

    await act(async () => {
      await auth().login(SAM.email, "pw")
    })
    expect(told).toEqual([false, true, false])
    expect(markIsKept()).toBe(false)
    await late.answer(ended())
    await pass(60_000)
    expect(confirmed).not.toHaveBeenCalled()
    expect(auth().user?.email).toBe(SAM.email)

    // The session is lost, not signed out of: nothing of the old one comes back.
    const { emitSessionExpired } = await import("@authsystem/api/tab-sync")
    act(() => emitSessionExpired())
    await pass(60_000)
    expect(auth().status).toBe("unauthenticated")
    expect(count("cookieLogout")).toBe(2)
    expect(told).toEqual([false, true, false])
  })

  it("is over when somebody signs in in another tab", async () => {
    server.cookieLogout = [unavailable]
    const { confirmed, signOut } = await signedIn()
    await signOut()
    expect(told).toEqual([false, true])

    await act(async () => {
      window.localStorage.removeItem(LOGOUT_PENDING_KEY)
      window.localStorage.setItem(REFRESH_KEY, SENTINEL)
      window.dispatchEvent(
        Object.assign(new Event("storage"), {
          key: REFRESH_KEY,
          oldValue: null,
          newValue: SENTINEL,
          storageArea: window.localStorage,
        })
      )
    })

    expect(told).toEqual([false, true, false])
    await pass(60_000)
    expect(count("cookieLogout")).toBe(1)
    expect(confirmed).not.toHaveBeenCalled()
  })

  it("is over when another tab settled it", async () => {
    server.cookieLogout = [unavailable]
    const { confirmed, signOut } = await signedIn()
    await signOut()
    expect(told).toEqual([false, true])

    window.localStorage.removeItem(LOGOUT_PENDING_KEY)
    await pass(15_000)

    expect(told).toEqual([false, true, false])
    expect(count("cookieLogout")).toBe(1)
    expect(confirmed).not.toHaveBeenCalled()
  })
})

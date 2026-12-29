import { existsSync, readFileSync } from "node:fs"
import { dirname, join } from "node:path"

import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

/**
 * S14: only the server's own word, or the person's sign-out, ends a session in a
 * browser. A refresh that is not available — rate-limited, a server that fails,
 * a proxy in its place, no answer at all — leaves the session as it was, and the
 * request that needed it is told so instead of being sent without a token.
 */

vi.mock("@authsystem/i18n", () => ({
  default: { language: "en", t: (key: string) => key },
}))

vi.mock("@authsystem/api/image-downscale", () => ({
  prepareImageForUpload: async (file: File) => file,
}))

const REFRESH_KEY = "auth.refreshToken"
const SENTINEL = "__cookie__"

function accessToken(sequence: number, secondsToExpiry = 900): string {
  const payload = {
    sub: "65c4e1e6-0000-0000-0000-000000000000",
    jti: `access-${sequence}`,
    exp: Math.floor(Date.now() / 1000) + secondsToExpiry,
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
    headers: { "content-type": "application/problem+json", ...headers },
  })
}

const rateLimited = () =>
  json(429, { code: "Http.RateLimited" }, { "Retry-After": "7" })
const unavailable = () => json(503, { code: "Http.Unavailable" })
const proxyRefusal = () =>
  new Response("<html>Request blocked</html>", {
    status: 403,
    headers: { "content-type": "text/html" },
  })
const unreadable = () => new Response("<html>Welcome</html>", { status: 200 })
const noAnswer = (): Response => {
  throw new TypeError("Failed to fetch")
}

/** Every other request that reached the server: its path, and the bearer it carried. */
let sent: { path: string; bearer: string | null }[]
let refreshes: number
/** What /refresh answers, until a test says otherwise. */
let refreshAnswer: () => Response
/** Access tokens the API refuses although they have not expired. */
let refused: Set<string>

type Client = typeof import("@authsystem/api/client")
let client: Client
let tokenStore: typeof import("@authsystem/api/token-store")
let tabSync: typeof import("@authsystem/api/tab-sync")
let upload: typeof import("@authsystem/api/upload")
let expired: ReturnType<typeof vi.fn<() => void>>

async function open(options: { session?: string; holding?: string } = {}) {
  window.localStorage.setItem(REFRESH_KEY, options.session ?? SENTINEL)
  vi.resetModules()
  tokenStore = await import("@authsystem/api/token-store")
  tabSync = await import("@authsystem/api/tab-sync")
  client = await import("@authsystem/api/client")
  upload = await import("@authsystem/api/upload")
  if (options.holding) tokenStore.setAccessToken(options.holding)
  window.addEventListener(client.SESSION_EXPIRED_EVENT, expired)
}

beforeEach(() => {
  window.localStorage.clear()
  window.sessionStorage.clear()
  Object.defineProperty(navigator, "locks", {
    value: undefined,
    configurable: true,
    writable: true,
  })
  sent = []
  refreshes = 0
  refreshAnswer = unavailable
  refused = new Set()
  expired = vi.fn<() => void>()

  vi.stubGlobal(
    "fetch",
    vi.fn(async (input: unknown, init?: RequestInit) => {
      const request =
        input instanceof Request
          ? input
          : new Request(String(input), { method: init?.method })
      const headers =
        input instanceof Request ? input.headers : new Headers(init?.headers)
      const path = new URL(request.url).pathname
      if (path === "/api/v1/Auth/refresh") {
        refreshes += 1
        return refreshAnswer()
      }
      const bearer = headers.get("Authorization")
      sent.push({ path, bearer })
      const token = bearer?.replace(/^Bearer /, "")
      if (!token || refused.has(token))
        return json(401, { code: "Http.Unauthenticated" })
      return json(200, { key: "k", url: "https://cdn.example.com/k" })
    })
  )
})

afterEach(() => {
  window.removeEventListener(client.SESSION_EXPIRED_EVENT, expired)
  tabSync.stopTabSync()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
  vi.resetModules()
})

const read = () => client.api.GET("/api/v1/Auth/me")
const file = () => new File(["x"], "a.png", { type: "image/png" })

/** The session is as it was, and nobody was told that it ended. */
function expectSessionKept(session = SENTINEL) {
  expect(window.localStorage.getItem(REFRESH_KEY)).toBe(session)
  expect(expired).not.toHaveBeenCalled()
}

const ANSWERS = [
  [
    "a 429, with its wait",
    rateLimited,
    { status: 429, code: "Http.RateLimited" },
    "7",
  ],
  ["a 503", unavailable, { status: 503, code: "Http.Unavailable" }, null],
  [
    "a proxy's 502 page",
    () => new Response("<html>", { status: 502 }),
    { status: 502 },
    null,
  ],
] as const

const SILENCES = [
  ["a proxy's 403", proxyRefusal],
  ["a 200 nobody can read", unreadable],
  ["a 200 without a token", () => json(200, {})],
  ["no answer", noAnswer],
] as const

describe("a request that needs a refresh, when none is available", () => {
  it.each(ANSWERS)(
    "after %s is not sent, and is given that answer",
    async (_, answer, problem, wait) => {
      refreshAnswer = answer
      await open()

      const { data, error, response } = await read()

      expect(data).toBeUndefined()
      expect(error).toEqual(problem)
      expect(response.status).toBe(problem.status)
      expect(response.headers.get("Retry-After")).toBe(wait)
      expect(sent).toEqual([])
      expectSessionKept()
    }
  )

  it.each(SILENCES)(
    "after %s is not sent, and fails as a request without an answer",
    async (_, answer) => {
      refreshAnswer = answer
      await open()

      await expect(read()).rejects.toBeInstanceOf(TypeError)

      expect(sent).toEqual([])
      expectSessionKept()
    }
  )

  it("gives each caller of the one refresh a body of its own", async () => {
    // Deliberate break, verified red: failureOf handing out the shared answer.
    refreshAnswer = rateLimited
    await open()

    const answers = await Promise.all([read(), read(), read()])

    expect(refreshes).toBe(1)
    for (const { error } of answers)
      expect(error).toEqual({ status: 429, code: "Http.RateLimited" })
  })

  it("asks for a refresh again with the next request, and sends it once there is one", async () => {
    await open()
    await read()

    refreshAnswer = () =>
      json(200, { accessToken: accessToken(1), refreshToken: SENTINEL })
    const { response } = await read()

    expect(response.status).toBe(200)
    expect(refreshes).toBe(2)
    expect(sent).toEqual([
      { path: "/api/v1/Auth/me", bearer: `Bearer ${accessToken(1)}` },
    ])
  })

  it("ends the session on a final code, and only then", async () => {
    refreshAnswer = () => json(403, { code: "Auth.RefreshTokenRevoked" })
    await open()

    const { response } = await read()

    expect(response.status).toBe(401)
    expect(window.localStorage.getItem(REFRESH_KEY)).toBeNull()
    expect(expired).toHaveBeenCalled()
  })
})

describe("a request the server refused with 401", () => {
  it.each(ANSWERS)(
    "is given %s instead, when that is what the refresh came to",
    async (_, answer, problem, wait) => {
      refreshAnswer = answer
      const holding = accessToken(0)
      refused.add(holding)
      await open({ holding })

      const { error, response } = await read()

      expect(error).toEqual(problem)
      expect(response.headers.get("Retry-After")).toBe(wait)
      expect(tokenStore.getAccessToken()).toBe(holding)
      expectSessionKept()
    }
  )

  it.each(SILENCES)(
    "fails as a request without an answer, when the refresh gets %s",
    async (_, answer) => {
      refreshAnswer = answer
      const holding = accessToken(0)
      refused.add(holding)
      await open({ holding })

      await expect(read()).rejects.toBeInstanceOf(TypeError)
      expectSessionKept()
    }
  )

  it("shares the outcome of the refresh under way with whoever is refused meanwhile", async () => {
    const holding = accessToken(0)
    refused.add(holding)
    await open({ holding })

    const answers = await Promise.all([read(), read(), read()])

    expect(answers.map(({ response }) => response.status)).toEqual([
      503, 503, 503,
    ])
    expect(refreshes).toBe(1)
  })

  it("after a 5xx the next one asks for a refresh again; after a 429, not before its wait", async () => {
    const holding = accessToken(0)
    refused.add(holding)
    await open({ holding })

    await read()
    refreshAnswer = rateLimited
    await read()
    expect(refreshes).toBe(2)

    await read()
    expect(refreshes).toBe(2)

    const now = Date.now()
    vi.spyOn(Date, "now").mockImplementation(() => now + 7_500)
    await read()
    expect(refreshes).toBe(3)
    expectSessionKept()
  })

  it("does not refresh for a sign-out, which goes on with the cookie", async () => {
    const holding = accessToken(0)
    refused.add(holding)
    await open({ holding })

    const { response } = await client.api.POST("/api/v1/Auth/logout", {
      body: { logoutAllDevices: false },
    })

    expect(response.status).toBe(401)
    expect(refreshes).toBe(0)
  })
})

describe("the upload, when no refresh is available", () => {
  it.each(ANSWERS)(
    "after %s is not sent, and fails with that answer",
    async (_, answer, problem) => {
      refreshAnswer = answer
      await open()

      await expect(upload.uploadImage(file())).rejects.toEqual(problem)

      expect(sent).toEqual([])
      expectSessionKept()
    }
  )

  it("without an answer fails as the network does", async () => {
    refreshAnswer = noAnswer
    await open()

    await expect(upload.uploadImage(file())).rejects.toBeInstanceOf(TypeError)

    expect(sent).toEqual([])
    expectSessionKept()
  })

  it("refused with 401 fails with what the refresh came to, and keeps the session", async () => {
    refreshAnswer = rateLimited
    const holding = accessToken(0)
    refused.add(holding)
    await open({ holding })

    await expect(upload.uploadImage(file())).rejects.toEqual({
      status: 429,
      code: "Http.RateLimited",
    })

    expect(sent).toHaveLength(1)
    expectSessionKept()
  })

  it("without a session carries no Authorization header at all", async () => {
    await open()
    tokenStore.clearTokens()

    await expect(upload.uploadImage(file())).rejects.toMatchObject({
      status: 401,
    })

    expect(sent).toEqual([{ path: "/api/v1/Images", bearer: null }])
  })
})

describe("a session whose token goes in the body", () => {
  it("is kept by a 429", async () => {
    refreshAnswer = rateLimited
    await open({ session: "R0" })

    expect((await read()).error).toEqual({
      status: 429,
      code: "Http.RateLimited",
    })
    expectSessionKept("R0")
  })

  it.each([["a 503", unavailable] as const, ...SILENCES])(
    "ends after %s: its token may be spent, and gets no second answer",
    async (_, answer) => {
      refreshAnswer = answer
      await open({ session: "R0" })

      expect((await read()).response.status).toBe(401)
      expect(window.localStorage.getItem(REFRESH_KEY)).toBeNull()
      expect(expired).toHaveBeenCalled()
      expect(refreshes).toBe(1)
    }
  )
})

// ------------------------------------------------------------ the anonymous list

/** The API's own list of what needs no sign-in, held to its endpoints by a guard on that side. */
function serverList(): { method: string; path: string }[] {
  const relative = "Auth/Auth.Shared/RateLimiting/NetworkCountedEndpoints.cs"
  let directory = process.cwd()
  while (!existsSync(join(directory, relative))) {
    const parent = dirname(directory)
    if (parent === directory)
      throw new Error(`${relative} not found above ${process.cwd()}`)
    directory = parent
  }
  const source = readFileSync(join(directory, relative), "utf8")
  return [...source.matchAll(/new\((?:"([A-Z]+)"|null), "([^"]+)"\)/g)].map(
    ([, method, template]) => ({
      method: method ?? "GET",
      path: template.replace("v{version}", "v1"),
    })
  )
}

/** Rows of the server's list that say nothing of the client's, and why. */
const EXCUSED = new Map([
  ["/api/v1/Auth/authorize", "a page the browser opens"],
  ["/api/v1/Auth/authorize/resume", "a page the browser opens"],
  ["/api/v1/Auth/end-session", "a plain fetch (endBrowserSignIn)"],
  ["/api/v1/Auth/end-session/server", "no request of these apps"],
  ["/api/v1/Auth/logout/cookie", "a plain fetch (endCookieSession)"],
  ["/api/v1/Auth/refresh", "a plain fetch (sendRefresh)"],
  ["/api/v1/Auth/revoke", "no request of these apps"],
  ["/api/v1/Auth/token", "no request of these apps"],
  ["/api/v1/Auth/userinfo", "no request of these apps"],
  ["/api/v1/internal/gateway-settings", "no request of these apps"],
  ["/api/v1/Platform/login-design", "a plain fetch"],
  ["/api/v1/Users/bulk", "signed in"],
  ["/api/v1/Users/bulk/check", "signed in"],
  ["/api/v1/Users/bulk/welcome", "signed in"],
  ["/api/v1/app/machine/apikeys/validate", "no request of these apps"],
  ["/api/v1/app/machine/tokens/introspect", "no request of these apps"],
  ["/api/v1/app/machine/webhookkeys/validate", "no request of these apps"],
  ["/.well-known/jwks.json", "no request of these apps"],
  ["/.well-known/openid-configuration", "no request of these apps"],
  ["/.well-known/public-key.pem", "no request of these apps"],
  ["/health", "no request of these apps"],
  ["/ready", "no request of these apps"],
  ["/privacy", "a page the browser opens"],
])

describe("the paths that wait for no refresh", () => {
  const rows = serverList().filter(({ path }) => !path.includes("{"))

  /** Sends one request of the client in a session whose refresh is not available. */
  async function send(method: string, path: string) {
    await open()
    const call = client.api[method as "GET" | "POST"] as (
      path: string,
      init: object
    ) => Promise<unknown>
    await call(path, method === "GET" ? {} : { body: {} })
    return { sent: sent.length, refreshes }
  }

  it("reads the server's list, and excuses nothing that is no longer on it", () => {
    expect(rows.length).toBeGreaterThan(50)
    expect(
      [...EXCUSED.keys()].filter(
        (path) => !rows.some((row) => row.path === path)
      )
    ).toEqual([])
  })

  it.each(
    rows
      .filter(({ path }) => !EXCUSED.has(path))
      .map(({ method, path }) => [method, path])
  )("%s %s goes out at once, without a bearer", async (method, path) => {
    // Deliberate break, verified red: one path taken out of the client's list.
    expect(await send(method, path)).toEqual({ sent: 1, refreshes: 0 })
    expect(sent[0].bearer).toBeNull()
    // Its 401 says nothing about this browser's session either.
    expectSessionKept()
  })

  it("the sign-in history, whose path begins as the sign-in's, still waits for a token", async () => {
    expect(await send("GET", "/api/v1/Auth/login-history")).toEqual({
      sent: 0,
      refreshes: 1,
    })
  })
})

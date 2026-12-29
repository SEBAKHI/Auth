import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import { BOT_DEFENSE_REFUSED_EVENT } from "./bot-defense-event"

/**
 * Multi-tab refresh coordination.
 *
 * The original defect survived because the only concurrency guard was a
 * module-scoped promise, which de-duplicates one JS context and nothing else.
 * A test that drives a single context therefore proves nothing here — every
 * test below that matters loads the modules TWICE, so the two "tabs" get their
 * own module state (refresh promise, in-memory access token, BroadcastChannel)
 * while sharing one localStorage, one lock manager and one server, exactly as
 * two tabs of one origin do.
 *
 * There are deliberately NO static imports of client/token-store/tab-sync: a
 * static import creates a third instance that vi.resetModules() never touches,
 * and assertions would then read the wrong module's state.
 */

vi.mock("@authsystem/i18n", () => ({
  default: { language: "en", t: (key: string) => key },
}))

const REFRESH_KEY = "auth.refreshToken"
const PENDING_KEY = "auth.refreshPending"

let storage: Map<string, string>

// ---------------------------------------------------------------- environment

function installLocalStorage(): Map<string, string> {
  const store = new Map<string, string>()
  const mock: Storage = {
    getItem: (key) => store.get(key) ?? null,
    setItem: (key, value) => {
      store.set(key, String(value))
    },
    removeItem: (key) => {
      store.delete(key)
    },
    clear: () => store.clear(),
    key: (index) => Array.from(store.keys())[index] ?? null,
    get length() {
      return store.size
    },
  }
  vi.stubGlobal("localStorage", mock)
  Object.defineProperty(window, "localStorage", {
    value: mock,
    configurable: true,
    writable: true,
  })
  return store
}

/**
 * A real FIFO lock manager. jsdom has none, and a stub that grants immediately
 * would make every assertion below vacuous — the queueing IS the fix.
 */
function installWebLocks(): void {
  const tails = new Map<string, Promise<unknown>>()
  const manager = {
    request: (name: string, a: unknown, b?: unknown) => {
      const callback = (typeof a === "function" ? a : b) as () => Promise<unknown>
      const previous = tails.get(name) ?? Promise.resolve()
      const settled = previous.then(
        () => undefined,
        () => undefined
      )
      const run = settled.then(() => callback())
      tails.set(
        name,
        run.then(
          () => undefined,
          () => undefined
        )
      )
      return run
    },
  }
  Object.defineProperty(navigator, "locks", {
    value: manager,
    configurable: true,
    writable: true,
  })
}

function removeWebLocks(): void {
  Object.defineProperty(navigator, "locks", {
    value: undefined,
    configurable: true,
    writable: true,
  })
}

/**
 * Delivers to every other open channel of the same name and never to the
 * sender, which is the contract that matters here. Stubbed explicitly because
 * jsdom does not define BroadcastChannel, which leaves Node's process-wide one
 * in place — it would appear to work while leaking state across test files.
 */
function installBroadcastChannel(): void {
  const open = new Set<FakeBroadcastChannel>()

  class FakeBroadcastChannel {
    name: string
    onmessage: ((event: MessageEvent) => void) | null = null
    private closed = false

    constructor(name: string) {
      this.name = name
      open.add(this)
    }

    postMessage(data: unknown): void {
      for (const peer of open) {
        if (peer === this || peer.closed || peer.name !== this.name) continue
        peer.onmessage?.({ data } as MessageEvent)
      }
    }

    close(): void {
      this.closed = true
      open.delete(this)
    }
  }

  vi.stubGlobal("BroadcastChannel", FakeBroadcastChannel)
}

// --------------------------------------------------------------- fake backend

function accessToken(sequence: number, secondsToExpiry = 900): string {
  const payload = {
    sub: "65c4e1e6-0000-0000-0000-000000000000",
    jti: `access-${sequence}`,
    exp: Math.floor(Date.now() / 1000) + secondsToExpiry,
  }
  const encoded = btoa(JSON.stringify(payload))
    .replace(/\+/g, "-")
    .replace(/\//g, "_")
    .replace(/=+$/, "")
  return `header.${encoded}.signature`
}

function json(status: number, body: unknown): Response {
  return new Response(JSON.stringify(body), {
    status,
    headers: { "content-type": "application/json" },
  })
}

interface FakeServer {
  presented: string[]
  refreshCalls: () => number
  reuseDetections: () => number
}

/**
 * Models the server's actual rotation and reuse-detection behaviour: a token is
 * spendable once, a spent token is reported as reuse AND revokes every live
 * token for the account. Anything the client does that produces a reuse
 * detection here would produce the production log line.
 */
function installServer(initialRefreshToken = "R0"): FakeServer {
  const live = new Set<string>([initialRefreshToken])
  const spent = new Set<string>()
  const presented: string[] = []
  let issued = 0
  let reuse = 0

  const handler = async (input: unknown, init?: RequestInit): Promise<Response> => {
    const request = input as { url?: string; headers?: Headers; clone?: () => Request }
    const url =
      typeof input === "string" ? input : (request.url ?? String(input))
    const headers =
      request.headers instanceof Headers
        ? request.headers
        : new Headers((init?.headers as HeadersInit | undefined) ?? {})

    if (!url.includes("/Auth/refresh")) {
      return headers.has("Authorization")
        ? json(200, { id: "65c4e1e6", email: "user@example.com" })
        : json(401, { code: "Http.Unauthenticated" })
    }

    const raw =
      typeof request.clone === "function"
        ? await request.clone().text()
        : String(init?.body ?? "{}")
    const { refreshToken } = JSON.parse(raw) as { refreshToken: string }
    presented.push(refreshToken)

    if (spent.has(refreshToken)) {
      reuse += 1
      live.clear()
      return json(403, { code: "Auth.TokenRevoked" })
    }
    if (!live.has(refreshToken)) {
      return json(404, { code: "Auth.RefreshTokenNotFound" })
    }

    live.delete(refreshToken)
    spent.add(refreshToken)
    issued += 1
    const next = `R${issued}`
    live.add(next)
    return json(200, {
      accessToken: accessToken(issued),
      refreshToken: next,
    })
  }

  vi.stubGlobal("fetch", vi.fn(handler))

  return {
    presented,
    refreshCalls: () => presented.length,
    reuseDetections: () => reuse,
  }
}

// ------------------------------------------------------------------ tab setup

type Tab = {
  client: typeof import("@authsystem/api/client")
  tokenStore: typeof import("@authsystem/api/token-store")
  tabSync: typeof import("@authsystem/api/tab-sync")
}

const openTabs: Tab[] = []

/**
 * Loads a fresh instance of the whole token stack. resetModules() is called
 * per tab rather than once up front: calling it once and importing twice hands
 * back the same namespace the second time, because the first import has already
 * repopulated the registry.
 */
async function openTab(): Promise<Tab> {
  vi.resetModules()
  const tokenStore = await import("@authsystem/api/token-store")
  const tabSync = await import("@authsystem/api/tab-sync")
  const client = await import("@authsystem/api/client")
  const tab = { client, tokenStore, tabSync }
  openTabs.push(tab)
  return tab
}

function storageEvent(key: string, newValue: string | null): StorageEvent {
  const event = new Event("storage") as StorageEvent
  Object.assign(event, { key, newValue, storageArea: window.localStorage })
  return event
}

beforeEach(() => {
  storage = installLocalStorage()
  // A new browser session per test: the cookie check keeps its marker there.
  window.sessionStorage.clear()
  installWebLocks()
  installBroadcastChannel()
})

afterEach(() => {
  for (const tab of openTabs.splice(0)) tab.tabSync.stopTabSync()
  vi.unstubAllGlobals()
  vi.resetModules()
})

// ----------------------------------------------------------------------- specs

describe("concurrent tabs", () => {
  it("spends the shared refresh token once when two tabs refresh together", async () => {
    storage.set(REFRESH_KEY, "R0")
    const server = installServer()

    const tabA = await openTab()
    const tabB = await openTab()

    const [okA, okB] = await Promise.all([
      tabA.client.sharedRefresh(),
      tabB.client.sharedRefresh(),
    ])

    expect(okA).toEqual({ status: "fresh" })
    expect(okB).toEqual({ status: "fresh" })
    // The whole point: two contexts, ONE network refresh.
    expect(server.refreshCalls()).toBe(1)
    expect(server.presented).toEqual(["R0"])
    expect(server.reuseDetections()).toBe(0)

    // The tab that queued adopted the winner's access token instead of
    // spending the rotated refresh token a second time.
    expect(tabA.tokenStore.getAccessToken()).not.toBeNull()
    expect(tabB.tokenStore.getAccessToken()).toBe(
      tabA.tokenStore.getAccessToken()
    )
    expect(storage.get(REFRESH_KEY)).toBe("R1")
  })

  it("waits rather than failing: the queued tab still ends up authenticated", async () => {
    storage.set(REFRESH_KEY, "R0")
    installServer()

    const tabA = await openTab()
    const tabB = await openTab()

    const results = await Promise.all([
      tabA.client.ensureFreshAccessToken(),
      tabB.client.ensureFreshAccessToken(),
    ])

    // Multi-tab is a supported scenario — neither context may be left signed out.
    expect(results[0]).toBeTruthy()
    expect(results[1]).toBeTruthy()
  })

  it("never replays a spent token, even when the broadcast is missed", async () => {
    // No BroadcastChannel: the queued tab cannot adopt the winner's access
    // token, so it must fall through and rotate the CURRENT token. That costs a
    // second network call and must still cost zero reuse detections.
    vi.stubGlobal("BroadcastChannel", undefined)
    storage.set(REFRESH_KEY, "R0")
    const server = installServer()

    const tabA = await openTab()
    const tabB = await openTab()

    const [okA, okB] = await Promise.all([
      tabA.client.sharedRefresh(),
      tabB.client.sharedRefresh(),
    ])

    expect(okA).toEqual({ status: "fresh" })
    expect(okB).toEqual({ status: "fresh" })
    expect(server.refreshCalls()).toBe(2)
    // The hard invariant: each request carried the token that was current at
    // the moment it was sent. "R0" twice is the production bug.
    expect(server.presented).toEqual(["R0", "R1"])
    expect(server.reuseDetections()).toBe(0)
  })

  it("serialises three tabs onto one live token chain", async () => {
    vi.stubGlobal("BroadcastChannel", undefined)
    storage.set(REFRESH_KEY, "R0")
    const server = installServer()

    const tabs = [await openTab(), await openTab(), await openTab()]
    const results = await Promise.all(
      tabs.map((tab) => tab.client.sharedRefresh())
    )

    expect(results).toEqual([{ status: "fresh" }, { status: "fresh" }, { status: "fresh" }])
    expect(server.reuseDetections()).toBe(0)
    expect(new Set(server.presented).size).toBe(server.presented.length)
  })
})

describe("replayed refresh", () => {
  it("spends a rejected token once per request cycle, not twice", async () => {
    // The production signature was a PAIR of reuse warnings ~400-560ms apart:
    // one from the proactive refresh in onRequest, one from the 401 handler in
    // onResponse re-refreshing the same dead token.
    storage.set(REFRESH_KEY, "STALE")
    const server = installServer()

    const tab = await openTab()
    await tab.client.api.GET("/api/v1/Auth/me")

    expect(server.refreshCalls()).toBe(1)
    expect(server.presented).toEqual(["STALE"])
    expect(tab.tokenStore.getRefreshToken()).toBeNull()
  })

  it("drops a refresh token the server called final", async () => {
    storage.set(REFRESH_KEY, "STALE")
    installServer()

    const tab = await openTab()
    await tab.client.sharedRefresh()

    expect(tab.tokenStore.getRefreshToken()).toBeNull()
  })

  it("signs out cleanly when the server says this session was already ended", async () => {
    // What another device now receives after a mass revocation elsewhere. It is
    // NOT reported as reuse any more, so the tab must simply end the session
    // rather than keep a dead token around to replay.
    storage.set(REFRESH_KEY, "R0")
    const fetchMock = vi.fn(async () =>
      json(403, { code: "Auth.RefreshTokenRevoked" })
    )
    vi.stubGlobal("fetch", fetchMock)

    const tab = await openTab()
    const expired = vi.fn()
    window.addEventListener(tab.tabSync.SESSION_EXPIRED_EVENT, expired)

    expect(await tab.client.ensureFreshAccessToken()).toBeNull()

    window.removeEventListener(tab.tabSync.SESSION_EXPIRED_EVENT, expired)
    expect(tab.tokenStore.getRefreshToken()).toBeNull()
    expect(expired).toHaveBeenCalled()
    expect(fetchMock).toHaveBeenCalledTimes(1)
  })

  it("keeps the refresh token when the rejection is not about the token", async () => {
    storage.set(REFRESH_KEY, "R0")
    // A CDN/WAF 429 and an inactive-application 403 both leave the credential
    // valid; clearing on the status class alone would sign the fleet out.
    vi.stubGlobal(
      "fetch",
      vi.fn(async () => json(429, { title: "Too Many Requests", code: "Http.RateLimited" }))
    )

    const tab = await openTab()
    const result = await tab.client.sharedRefresh()

    expect(result).toMatchObject({
      status: "unavailable",
      answer: { status: 429 },
    })
    expect(tab.tokenStore.getRefreshToken()).toBe("R0")
  })

  it("keeps the session when the network fails outright", async () => {
    storage.set(REFRESH_KEY, SENTINEL)
    vi.stubGlobal(
      "fetch",
      vi.fn(async () => {
        throw new TypeError("Failed to fetch")
      })
    )

    const tab = await openTab()

    expect(await tab.client.sharedRefresh()).toEqual({
      status: "unavailable",
      answer: null,
    })
    expect(tab.tokenStore.getRefreshToken()).toBe(SENTINEL)
  })
})

describe("a failed response", () => {
  // The middleware rewrites every failure as its problem with the TRANSPORT
  // status (ADR 0001): an empty 401 or a proxy's HTML 502 has no body to say
  // what happened, and a body's own status is only advisory.
  const login = (tab: Tab) =>
    tab.client.api.POST("/api/v1/Auth/login", {
      body: { email: "user@example.com", password: "x" },
    })

  it.each([
    ["an empty proxy 502", () => new Response(null, { status: 502 }), { status: 502 }],
    [
      "an HTML 504 page",
      () =>
        new Response("<html><body>Gateway Timeout</html>", {
          status: 504,
          headers: { "content-type": "text/html" },
        }),
      { status: 504 },
    ],
    [
      "a problem whose body disagrees with the transport",
      () => json(429, { status: 200, title: "Too Many Requests", code: "Http.RateLimited" }),
      { status: 429, title: "Too Many Requests", code: "Http.RateLimited" },
    ],
  ])("reaches the caller as a problem with the transport status: %s", async (_, respond, expected) => {
    vi.stubGlobal("fetch", vi.fn(async () => respond()))
    const tab = await openTab()

    const { error, response } = await login(tab)

    expect(error).toEqual(expected)
    expect(response.status).toBe(expected.status)
  })

  it("leaves the passkey options' 404 unread: it is the shipped default, and reading it would download the error codes", async () => {
    // F5: every other failure goes through readProblem (asserted above), whose
    // first read of a code loads the published list (published-codes.ts).
    const read = vi.fn(async () => JSON.stringify({ code: "Http.NotFound" }))
    vi.stubGlobal(
      "fetch",
      vi.fn(async () => {
        const answer = new Response(null, { status: 404, headers: { "content-type": "application/problem+json" } })
        return Object.assign(answer, { clone: () => answer, text: read })
      })
    )
    const tab = await openTab()

    const { response } = await tab.client.api.POST("/api/v1/auth/passkeys/assertion/options")

    expect(response.status).toBe(404)
    // The caller reads the status alone; the client rewrote nothing of the answer.
    expect(response.headers.get("content-type")).toBe("application/problem+json")
    expect(response.text).toBe(read)
  })

  it("leaves the passkey lookup's 404 unread too: reading it would download the error codes inside the lookup's three seconds", async () => {
    // OI-280, REVIEW 159 F4. The page reads the lookup's status alone: 404 is
    // "passkeys do not run here", and the page stops asking. Read through
    // readProblem, the answer would wait for the published list first, and on a
    // slow link come back after the page's deadline as "unknown".
    // Deliberate break, verified red: the lookup taken out of the passkeys-off paths.
    const read = vi.fn(async () => JSON.stringify({ code: "Http.NotFound" }))
    vi.stubGlobal(
      "fetch",
      vi.fn(async () => {
        const answer = new Response(null, { status: 404, headers: { "content-type": "application/problem+json" } })
        return Object.assign(answer, { clone: () => answer, text: read })
      })
    )
    const tab = await openTab()

    const { response } = await tab.client.api.POST("/api/v1/auth/passkeys/lookup", {
      body: { email: "someone@example.com" },
    })

    expect(response.status).toBe(404)
    // The caller reads the status alone; the client rewrote nothing of the answer,
    // so readProblem never ran.
    expect(response.headers.get("content-type")).toBe("application/problem+json")
    expect(response.text).toBe(read)
  })

  it("says so when the bot check refused the request, and only then (S13, REVIEW 167 F6)", async () => {
    const heard = vi.fn()
    window.addEventListener(BOT_DEFENSE_REFUSED_EVENT, heard)
    try {
      // The client keeps the fetch it was made with: one stub, answering by turn.
      let code = "BotDefense.TokenMissing"
      vi.stubGlobal("fetch", vi.fn(async () => json(400, { status: 400, code })))
      const tab = await openTab()
      await login(tab)
      expect(heard).toHaveBeenCalledTimes(1)

      code = "User.InvalidCredentials"
      await login(tab)
      expect(heard).toHaveBeenCalledTimes(1)
    } finally {
      window.removeEventListener(BOT_DEFENSE_REFUSED_EVENT, heard)
    }
  })

  it("keeps Retry-After, the only place a wait travels", async () => {
    vi.stubGlobal(
      "fetch",
      vi.fn(
        async () =>
          new Response(JSON.stringify({ code: "Http.RateLimited" }), {
            status: 429,
            headers: { "content-type": "application/problem+json", "Retry-After": "7" },
          })
      )
    )
    const tab = await openTab()

    const { response } = await login(tab)

    expect(response.headers.get("Retry-After")).toBe("7")
  })
})

describe("a refresh whose context died mid-flight", () => {
  it("does not replay the token it never learned the outcome of", async () => {
    // Reload during a refresh: the server already rotated and revoked R0, but
    // the response died with the document. Replaying R0 is what the server
    // reports as theft.
    storage.set(REFRESH_KEY, "R0")
    storage.set(PENDING_KEY, "R0")
    const server = installServer()

    const tab = await openTab()

    expect(server.refreshCalls()).toBe(0)
    expect(tab.tokenStore.getRefreshToken()).toBeNull()
    expect(storage.get(PENDING_KEY)).toBeUndefined()
  })

  it("keeps the session when another tab already rotated past the marker", async () => {
    storage.set(REFRESH_KEY, "R1")
    storage.set(PENDING_KEY, "R0")
    installServer("R1")

    const tab = await openTab()

    expect(tab.tokenStore.getRefreshToken()).toBe("R1")
    expect(storage.get(PENDING_KEY)).toBeUndefined()
  })

  it("clears the marker once the refresh has settled", async () => {
    storage.set(REFRESH_KEY, "R0")
    installServer()

    const tab = await openTab()
    await tab.client.sharedRefresh()

    expect(storage.get(PENDING_KEY)).toBeUndefined()
  })
})

describe("storage propagation", () => {
  it("ends the session in a tab when another tab clears the refresh token", async () => {
    storage.set(REFRESH_KEY, "R0")
    installServer()

    const tab = await openTab()
    tab.tokenStore.setAccessToken(accessToken(1))

    const expired = vi.fn()
    window.addEventListener(tab.tabSync.SESSION_EXPIRED_EVENT, expired)

    storage.delete(REFRESH_KEY)
    window.dispatchEvent(storageEvent(REFRESH_KEY, null))

    window.removeEventListener(tab.tabSync.SESSION_EXPIRED_EVENT, expired)

    expect(expired).toHaveBeenCalled()
    expect(tab.tokenStore.getAccessToken()).toBeNull()
  })

  it("ignores storage writes for unrelated keys", async () => {
    storage.set(REFRESH_KEY, "R0")
    installServer()

    const tab = await openTab()
    tab.tokenStore.setAccessToken(accessToken(1))

    window.dispatchEvent(storageEvent("vite-ui-theme", "dark"))

    expect(tab.tokenStore.getAccessToken()).not.toBeNull()
  })
})

describe("startup handshake", () => {
  it("lets a new tab adopt a live access token instead of rotating", async () => {
    storage.set(REFRESH_KEY, "R0")
    const server = installServer()

    const first = await openTab()
    await first.client.sharedRefresh()
    expect(server.refreshCalls()).toBe(1)

    // A second tab opens while the first holds a live access token.
    const second = await openTab()

    expect(second.tokenStore.getAccessToken()).toBe(
      first.tokenStore.getAccessToken()
    )
    expect(await second.client.ensureFreshAccessToken()).toBeTruthy()
    // Opening a tab must not cost a rotation of the shared single-use token.
    expect(server.refreshCalls()).toBe(1)
  })
})

describe("when the lock cannot be had", () => {
  it("refreshes unlocked rather than failing the request", async () => {
    // A tab whose fetch never settles holds the lock until its document dies,
    // so the wait is bounded. Both rejection names must be handled: a manually
    // cancelled signal gives AbortError, but AbortSignal.timeout() gives
    // TimeoutError, and treating that as unexpected would rethrow — turning the
    // safety valve into a hard failure of the very request it protects.
    for (const name of ["AbortError", "TimeoutError"]) {
      storage.clear()
      storage.set(REFRESH_KEY, "R0")
      const server = installServer()

      Object.defineProperty(navigator, "locks", {
        value: {
          request: () => {
            const error = new Error("lock wait gave up")
            error.name = name
            return Promise.reject(error)
          },
        },
        configurable: true,
        writable: true,
      })

      const tab = await openTab()

      expect(await tab.client.sharedRefresh()).toEqual({ status: "fresh" })
      expect(server.refreshCalls()).toBe(1)
      tab.tabSync.stopTabSync()
    }
  })

  it("propagates a genuine lock-manager failure instead of hiding it", async () => {
    storage.set(REFRESH_KEY, "R0")
    installServer()

    Object.defineProperty(navigator, "locks", {
      value: { request: () => Promise.reject(new Error("SecurityError")) },
      configurable: true,
      writable: true,
    })

    const tab = await openTab()

    await expect(tab.client.sharedRefresh()).rejects.toThrow("SecurityError")
  })
})

describe("without Web Locks", () => {
  it("still refreshes, degrading to the pre-lock behaviour", async () => {
    removeWebLocks()
    storage.set(REFRESH_KEY, "R0")
    const server = installServer()

    const tab = await openTab()

    expect(await tab.client.sharedRefresh()).toEqual({ status: "fresh" })
    expect(server.refreshCalls()).toBe(1)
    expect(server.reuseDetections()).toBe(0)
  })
})

/**
 * The browser identifier that tells one client from another.
 *
 * It used to be a field in the body of each request that mints a session, so
 * every such endpoint had to remember it. verify-email did not, which recorded
 * the sign-in completing a registration under a signature built from an empty
 * id — and the user's next login, which did send one, was filed as a different
 * browser and emailed about.
 */
describe("identifying the browser", () => {
  /** Matches on the path exactly: "/Auth/login" must not find "login-history". */
  function sentHeaders(path: string): Headers | undefined {
    const calls = (globalThis.fetch as unknown as { mock: { calls: unknown[][] } })
      .mock.calls
    return calls
      .map((call) => call[0] as Request)
      .find(
        (request) =>
          typeof request?.url === "string" &&
          new URL(request.url).pathname === path
      )?.headers
  }

  it("sends the device header on the login flow, which carries no token", async () => {
    // The header is set ABOVE the auth-flow early return. Setting it below —
    // where the Authorization header goes — would leave every anonymous
    // session-minting endpoint exactly as blind as the body field did.
    installServer()
    const tab = await openTab()

    await tab.client.api.POST("/api/v1/Auth/login", {
      body: { email: "user@example.com", password: "x" },
    })

    expect(
      sentHeaders("/api/v1/Auth/login")?.get("X-Device-Id")
    ).toBeTruthy()
  })

  it("sends the same value on an authenticated request", async () => {
    // One browser, one identifier, whatever the endpoint — that equality is the
    // whole fix. A per-call-site value is what allowed two to disagree.
    storage.set(REFRESH_KEY, "R0")
    installServer()
    const tab = await openTab()

    await tab.client.api.POST("/api/v1/Auth/login", {
      body: { email: "user@example.com", password: "x" },
    })
    await tab.client.api.POST("/api/v1/Auth/change-password" as never, {} as never)

    const onLogin = sentHeaders("/api/v1/Auth/login")?.get("X-Device-Id")
    const onCommand = sentHeaders("/api/v1/Auth/change-password")?.get("X-Device-Id")

    expect(onLogin).toBeTruthy()
    expect(onCommand).toBe(onLogin)
  })

  it("leaves it off a read, which the browser then sends without a preflight", async () => {
    // Every endpoint that reads the header is a POST. On a GET from another
    // origin, a custom header made the browser send an OPTIONS round trip
    // first: the sign-in page's branding and providers each waited for one.
    installServer()
    const tab = await openTab()

    await tab.client.api.GET("/api/v1/Platform/branding")

    const headers = sentHeaders("/api/v1/Platform/branding")
    expect(headers).toBeDefined()
    expect(headers?.get("X-Device-Id")).toBeNull()
  })
})

/**
 * Which endpoints are treated as anonymous.
 *
 * The fake server answers any non-refresh request 200 when an Authorization
 * header is present and 401 when it is not, so "did the client authenticate
 * this?" is readable straight off the status.
 */
describe("deciding which requests carry a token", () => {
  it("authenticates a path that merely starts with the login path", async () => {
    // The defect: isAuthFlow() used url.includes(LOGIN_PATH), so
    // "/api/v1/Auth/login-history" counted as the login endpoint. The client
    // sent it with no token, took the 401 as expected, and skipped the refresh
    // retry too — a signed-in user saw a permanently failing panel with nothing
    // in the logs pointing at the cause.
    storage.set(REFRESH_KEY, "R0")
    installServer()
    const tab = await openTab()

    const { response } = await tab.client.api.GET(
      "/api/v1/Auth/login-history" as never,
      {} as never
    )

    expect(response.status).toBe(200)
  })

  it("still sends the login endpoint itself anonymously", async () => {
    // The other half of the same guard: tightening the match must not start
    // attaching tokens to the endpoints that mint them.
    storage.set(REFRESH_KEY, "R0")
    installServer()
    const tab = await openTab()

    const { response } = await tab.client.api.POST("/api/v1/Auth/login", {
      body: { email: "user@example.com", password: "x" },
    })

    expect(response.status).toBe(401)
  })

  it("recognises the two-factor verify path despite its lower-case controller", async () => {
    // The API spells this route "/api/v1/auth/2fa/verify" while login and
    // refresh use "/api/v1/Auth/…". Under the old case-sensitive test the
    // constant never matched, so the check silently covered two paths, not three.
    storage.set(REFRESH_KEY, "R0")
    installServer()
    const tab = await openTab()

    const { response } = await tab.client.api.POST(
      "/api/v1/auth/2fa/verify" as never,
      { body: { code: "000000" } } as never
    )

    expect(response.status).toBe(401)
  })

  it("sends the sign-in's emailed-code request anonymously, and its 401 ends no session", async () => {
    // S24 (notes B11). The challenge token is the only credential; a bearer from
    // whatever session the tab holds would be ignored, and the expired-challenge
    // answer (TwoFactor.ChallengeInvalid) is a 401 — read as this tab's expired
    // token it would refresh, then sign the tab out for nothing.
    storage.set(REFRESH_KEY, "R0")
    installServer()
    const tab = await openTab()
    const expired = vi.fn()
    window.addEventListener(tab.tabSync.SESSION_EXPIRED_EVENT, expired)

    const { response } = await tab.client.api.POST(
      "/api/v1/auth/2fa/verify/email-code" as never,
      { body: { challengeToken: "challenge" } } as never
    )

    window.removeEventListener(tab.tabSync.SESSION_EXPIRED_EVENT, expired)
    expect(response.status).toBe(401)
    expect(expired).not.toHaveBeenCalled()
  })

  it.each([
    "/api/v1/Auth/registration/start",
    "/api/v1/Auth/registration/verify",
    "/api/v1/Auth/registration/complete",
    "/api/v1/Auth/email-code/start",
    "/api/v1/Auth/email-code/verify",
    "/api/v1/Auth/email-code/sign-in",
    "/api/v1/Auth/email-code/recover",
    "/api/v1/Auth/change-password/sign-in",
  ])("sends %s anonymously, whatever session the tab holds", async (path) => {
    // The three steps of a verify-first sign-up, the four of a sign-in by
    // emailed code (OI-215), and the new password an account owes (OI-318). A signed-in visitor can reach
    // the last one legitimately (a pending authorize request keeps the page
    // open), and a bearer token on it would sign the new account's request
    // with someone else's session.
    storage.set(REFRESH_KEY, "R0")
    installServer()
    const tab = await openTab()

    const { response } = await tab.client.api.POST(path as never, {
      body: {},
    } as never)

    expect(response.status).toBe(401)
  })

  it("sends the organization-setup step without a bearer, and its 401 ends no session", async () => {
    // OI-63. The step is authenticated by the single sign-on cookie alone. A
    // bearer would be ignored by the API, and treating its 401 ("no SSO
    // session") as this tab's expired token would refresh and then sign the
    // accounts app out for nothing.
    storage.set(REFRESH_KEY, "R0")
    const server = installServer()
    const tab = await openTab()
    const expired = vi.fn()
    window.addEventListener(tab.tabSync.SESSION_EXPIRED_EVENT, expired)

    const read = await tab.client.api.GET("/api/v1/Auth/organization-setup", {
      params: { query: { clientId: "SHOP" } },
    })
    const write = await tab.client.api.POST("/api/v1/Auth/organization-setup", {
      body: { clientId: "SHOP", name: "Shop" },
    })

    window.removeEventListener(tab.tabSync.SESSION_EXPIRED_EVENT, expired)
    expect(read.response.status).toBe(401)
    expect(write.response.status).toBe(401)
    expect(expired).not.toHaveBeenCalled()
    expect(server.refreshCalls()).toBe(0)
    expect(tab.tokenStore.getRefreshToken()).toBe("R0")
  })

  it("sends the consent page's two calls without a bearer, and their 401 ends no session", async () => {
    // OI-293 P5. Like the organization step: the single sign-on cookie alone
    // authenticates them, so their 401 ("sign in to IAM again") says nothing about
    // this tab's token. Unlisted, the client would refresh, send a bearer and get 200.
    storage.set(REFRESH_KEY, "R0")
    const server = installServer()
    const tab = await openTab()
    const expired = vi.fn()
    window.addEventListener(tab.tabSync.SESSION_EXPIRED_EVENT, expired)

    const read = await tab.client.api.GET("/api/v1/Auth/delegation-consent", {
      params: { query: { clientId: "MCP", authRequest: "a".repeat(64) } },
    })
    const write = await tab.client.api.POST("/api/v1/Auth/delegation-consent", {
      body: { clientId: "MCP", authRequest: "a".repeat(64) },
    })

    window.removeEventListener(tab.tabSync.SESSION_EXPIRED_EVENT, expired)
    expect(read.response.status).toBe(401)
    expect(write.response.status).toBe(401)
    expect(expired).not.toHaveBeenCalled()
    expect(server.refreshCalls()).toBe(0)
    expect(tab.tokenStore.getRefreshToken()).toBe("R0")
  })

  it("reads the account bar without a bearer, and its 401 ends no session", async () => {
    // The account bar of linked applications answers by the single sign-on
    // cookie alone. Its frames use their own fetch; a page that reads it
    // through this client must neither refresh for it (rotating this tab's
    // token for a read that ignores it) nor sign out on its "no SSO session".
    // Unlisted, the client would refresh, send a bearer and get 200 here.
    storage.set(REFRESH_KEY, "R0")
    const server = installServer()
    const tab = await openTab()
    const expired = vi.fn()
    window.addEventListener(tab.tabSync.SESSION_EXPIRED_EVENT, expired)

    const read = await tab.client.api.GET("/api/v1/Auth/account-bar")

    window.removeEventListener(tab.tabSync.SESSION_EXPIRED_EVENT, expired)
    expect(read.response.status).toBe(401)
    expect(expired).not.toHaveBeenCalled()
    expect(server.refreshCalls()).toBe(0)
    expect(tab.tokenStore.getRefreshToken()).toBe("R0")
  })

  it.each([
    "/api/v1/auth/passkeys/assertion/options",
    "/api/v1/auth/passkeys/assertion/verify",
    "/api/v1/auth/passkeys/assertion/recover",
    // The route as another spelling of the controller would write it: matched
    // whole and case-insensitively, like every entry.
    "/api/v1/Auth/Passkeys/Assertion/Options",
    // OI-280: the sign-in page's question after the address, asked before any
    // sign-in. Deliberate break, verified red: its entry removed.
    "/api/v1/auth/passkeys/lookup",
    "/api/v1/Auth/Passkeys/Lookup",
  ])("sends the passkey sign-in step %s without a bearer, and its 401 ends no session", async (path) => {
    // S20. The passkey is the credential: the options name no account, and the
    // sign-in and the recovery mint a session of their own. The two-factor page
    // makes them from a session they replace, so unlisted the client would
    // refresh to attach a bearer the API ignores, and read a 401 as this tab's
    // dead token and sign it out. (The API answers these 404 while passkeys are
    // off, never 401; the stand-in server answers 401 to any request without a
    // bearer, which is what shows that none was sent.)
    storage.set(REFRESH_KEY, "R0")
    const server = installServer()
    const tab = await openTab()
    const expired = vi.fn()
    window.addEventListener(tab.tabSync.SESSION_EXPIRED_EVENT, expired)

    const { response } = await tab.client.api.POST(path as never, {
      body: {},
    } as never)

    window.removeEventListener(tab.tabSync.SESSION_EXPIRED_EVENT, expired)
    expect(response.status).toBe(401)
    expect(expired).not.toHaveBeenCalled()
    expect(server.refreshCalls()).toBe(0)
    expect(tab.tokenStore.getRefreshToken()).toBe("R0")
  })

  it("authenticates the signed-in passkey routes, and a sibling of an anonymous one", async () => {
    // Only the three sign-in steps are anonymous: listing the whole passkeys
    // prefix would send the list, the registration and the removal without the
    // bearer they need. Each of these is answered 200 only with one.
    storage.set(REFRESH_KEY, "R0")
    installServer()
    const tab = await openTab()

    const list = await tab.client.api.GET("/api/v1/auth/passkeys" as never, {} as never)
    const options = await tab.client.api.POST(
      "/api/v1/auth/passkeys/registration/options" as never,
      { body: {} } as never
    )
    const sibling = await tab.client.api.POST(
      "/api/v1/auth/passkeys/assertion/options-preview" as never,
      { body: {} } as never
    )
    // OI-280: the lookup is one exact path, never a prefix (T-C8).
    const lookupSibling = await tab.client.api.POST(
      "/api/v1/auth/passkeys/lookup/history" as never,
      { body: {} } as never
    )

    expect(list.response.status).toBe(200)
    expect(options.response.status).toBe(200)
    expect(sibling.response.status).toBe(200)
    expect(lookupSibling.response.status).toBe(200)
  })

  it("authenticates a sibling that merely starts with a registration path", async () => {
    // The whole-path rule from the login-history defect, applied to the new
    // entries: an entry that matched by prefix would be one that matches
    // nothing exactly and dies in the list unnoticed.
    storage.set(REFRESH_KEY, "R0")
    installServer()
    const tab = await openTab()

    const { response } = await tab.client.api.GET(
      "/api/v1/Auth/registration/verify-history" as never,
      {} as never
    )

    expect(response.status).toBe(200)
  })
})

// ------------------------------------------------------------- cookie mode (S01)

const SENTINEL = "__cookie__"
/** The body of a cookie's refresh: the renewal's name, and no token. */
const NAMED = { renewalId: expect.stringMatching(/^[0-9a-f-]{36}$/) as string }
const LOGOUT_PENDING_KEY = "auth.logoutPending"
const COOKIE_CHECK_KEY = "auth.cookieCheck"

interface CookieServer {
  /** Each refresh body as sent. */
  bodies: Record<string, unknown>[]
  credentials: (RequestCredentials | undefined)[]
  /** The value in the browser's cookie jar for this app. */
  jar: () => string | null
  logouts: string[]
  cookieSignOuts: Record<string, unknown>[]
  reuseDetections: () => number
  calls: () => number
}

/**
 * The API as S01 makes it, from the browser's side: the refresh cookie is the
 * jar (shared by every tab), a real body token wins over it, and in cookie mode
 * every answer carries the sentinel while the rotated value goes into the jar.
 * Reuse detection as in installServer.
 */
function installCookieServer(options: {
  jar?: string | null
  legacyLive?: string[]
  cookieMode?: boolean
  /** The session the jar's cookie belongs to, for the cookie sign-out. */
  jarSession?: string
}): CookieServer {
  let jar = options.jar ?? null
  const cookieMode = options.cookieMode ?? true
  const live = new Set<string>([...(jar ? [jar] : []), ...(options.legacyLive ?? [])])
  const spent = new Set<string>()
  const bodies: Record<string, unknown>[] = []
  const credentials: (RequestCredentials | undefined)[] = []
  const logouts: string[] = []
  const cookieSignOuts: Record<string, unknown>[] = []
  let issued = 0
  let reuse = 0
  let calls = 0

  vi.stubGlobal(
    "fetch",
    vi.fn(async (input: unknown, init?: RequestInit) => {
      calls += 1
      const url = typeof input === "string" ? input : String((input as { url?: string }).url)
      const headers = new Headers((init?.headers as HeadersInit | undefined) ?? {})
      if (url.includes("/Auth/logout/cookie")) {
        const body = JSON.parse(String(init?.body ?? "{}")) as { sessionId?: string }
        cookieSignOuts.push(body)
        const ended = !body.sessionId || body.sessionId === options.jarSession
        if (ended) jar = null
        return json(200, { ended })
      }
      if (url.includes("/Auth/logout")) {
        logouts.push(headers.get("Authorization") ?? "")
        jar = null
        return new Response(null, { status: 204 })
      }
      if (!url.includes("/Auth/refresh")) return json(200, {})

      const body = JSON.parse(String(init?.body ?? "{}")) as Record<string, unknown>
      bodies.push(body)
      credentials.push(init?.credentials)
      const fromBody = typeof body.refreshToken === "string" && body.refreshToken !== SENTINEL
      const presented = fromBody ? (body.refreshToken as string) : jar
      if (!presented) return json(404, { code: "Auth.RefreshTokenNotFound" })
      if (spent.has(presented)) {
        reuse += 1
        live.clear()
        return json(403, { code: "Auth.TokenRevoked" })
      }
      if (!live.has(presented)) return json(404, { code: "Auth.RefreshTokenNotFound" })

      live.delete(presented)
      spent.add(presented)
      issued += 1
      const next = `C${issued}`
      live.add(next)
      if (cookieMode) {
        jar = next
        return json(200, { accessToken: accessToken(issued), refreshToken: SENTINEL })
      }
      return json(200, { accessToken: accessToken(issued), refreshToken: next })
    })
  )

  return {
    bodies,
    credentials,
    jar: () => jar,
    logouts,
    cookieSignOuts,
    reuseDetections: () => reuse,
    calls: () => calls,
  }
}

describe("cookie mode", () => {
  it("refreshes with a name, no token and credentials, and never stores a real token", async () => {
    storage.set(REFRESH_KEY, SENTINEL)
    const server = installCookieServer({ jar: "C0" })

    const tab = await openTab()

    expect(await tab.client.sharedRefresh()).toEqual({ status: "fresh" })
    expect(server.bodies).toEqual([NAMED])
    expect(server.credentials).toEqual(["include"])
    expect(server.jar()).toBe("C1")
    expect(storage.get(REFRESH_KEY)).toBe(SENTINEL)
    expect([...storage.values()]).not.toContain("C1")
  })

  it("migrates a stored token once, unnamed, then refreshes without one", async () => {
    storage.set(REFRESH_KEY, "R0")
    const server = installCookieServer({ legacyLive: ["R0"] })

    const tab = await openTab()
    expect(await tab.client.sharedRefresh()).toEqual({ status: "fresh" })
    expect(storage.get(REFRESH_KEY)).toBe(SENTINEL)

    tab.tokenStore.setAccessToken(null)
    expect(await tab.client.sharedRefresh()).toEqual({ status: "fresh" })

    expect(server.bodies).toEqual([{ refreshToken: "R0" }, NAMED])
    expect(server.reuseDetections()).toBe(0)
  })

  it("reads the mode from storage on every refresh, not from memory", async () => {
    storage.set(REFRESH_KEY, SENTINEL)
    const server = installCookieServer({ jar: "C0", legacyLive: ["R9"], cookieMode: false })

    const tab = await openTab()
    await tab.client.sharedRefresh()
    // An older bundle in another tab put a real token back (the rollback path).
    storage.set(REFRESH_KEY, "R9")
    tab.tokenStore.setAccessToken(null)
    await tab.client.sharedRefresh()

    expect(server.bodies).toEqual([NAMED, { refreshToken: "R9" }])
  })

  it("retries once, inside the lock, when the transport fails", async () => {
    storage.set(REFRESH_KEY, SENTINEL)
    const server = installCookieServer({ jar: "C0" })
    const real = globalThis.fetch as unknown as (input: unknown, init?: RequestInit) => Promise<Response>
    let failures = 1
    const flaky = vi.fn(async (input: unknown, init?: RequestInit) => {
      if (failures-- > 0) throw new TypeError("Failed to fetch")
      return real(input, init)
    })
    vi.stubGlobal("fetch", flaky)

    const tab = await openTab()

    expect(await tab.client.sharedRefresh()).toEqual({ status: "fresh" })
    expect(flaky).toHaveBeenCalledTimes(2)
    expect(server.bodies).toEqual([NAMED])
  })

  it("never re-sends a body token after a transport failure, and ends its session", async () => {
    storage.set(REFRESH_KEY, "R0")
    const fetchMock = vi.fn(async () => {
      throw new TypeError("Failed to fetch")
    })
    vi.stubGlobal("fetch", fetchMock)

    const tab = await openTab()

    expect(await tab.client.sharedRefresh()).toEqual({ status: "ended" })
    expect(fetchMock).toHaveBeenCalledTimes(1)
    expect(storage.has(REFRESH_KEY)).toBe(false)
  })

  it("drops the session key on a final refusal", async () => {
    storage.set(REFRESH_KEY, SENTINEL)
    installCookieServer({ jar: null })

    const tab = await openTab()

    expect(await tab.client.sharedRefresh()).toEqual({ status: "ended" })
    expect(storage.has(REFRESH_KEY)).toBe(false)
  })

  it("blames the browser only when the first refresh of a cookie sign-in finds no cookie", async () => {
    storage.set(REFRESH_KEY, SENTINEL)
    // Signed in during this browser session (OI-154: the marker is per session).
    window.sessionStorage.setItem(COOKIE_CHECK_KEY, "unconfirmed")
    installCookieServer({ jar: null })

    const tab = await openTab()
    await tab.client.sharedRefresh()

    expect(tab.tokenStore.isCookieBlocked()).toBe(true)
    expect(window.sessionStorage.getItem(COOKIE_CHECK_KEY)).toBeNull()
  })

  it("marks the cookie proven after its first successful refresh", async () => {
    storage.set(REFRESH_KEY, SENTINEL)
    window.sessionStorage.setItem(COOKIE_CHECK_KEY, "unconfirmed")
    installCookieServer({ jar: "C0" })

    const tab = await openTab()
    await tab.client.sharedRefresh()

    expect(window.sessionStorage.getItem(COOKIE_CHECK_KEY)).toBeNull()
    expect(storage.has(COOKIE_CHECK_KEY)).toBe(false)
  })

  it("after a browser restart, a sign-in never refreshed blames nothing (OI-154)", async () => {
    // Signed in without "Stay signed in" and closed the browser before the first
    // refresh: the session cookie and this session's marker are both gone, and
    // only the session key is left in localStorage. Nothing the browser did was
    // wrong, so the login page says nothing about cookies.
    storage.set(REFRESH_KEY, SENTINEL)
    const signedIn = await openTab()
    signedIn.tokenStore.markCookieUnconfirmed()
    // The restart: sessionStorage goes with the browser session, localStorage stays.
    window.sessionStorage.clear()
    installCookieServer({ jar: null })

    const tab = await openTab()
    expect(await tab.client.sharedRefresh()).toEqual({ status: "ended" })

    expect(tab.tokenStore.isCookieBlocked()).toBe(false)
    expect(storage.has(REFRESH_KEY)).toBe(false)
  })

  it("a new cookie sign-in clears the note an earlier refused session left", async () => {
    storage.set(COOKIE_CHECK_KEY, "blocked")
    const tab = await openTab()

    tab.tokenStore.markCookieUnconfirmed()

    expect(tab.tokenStore.isCookieBlocked()).toBe(false)
    expect(window.sessionStorage.getItem(COOKIE_CHECK_KEY)).toBe("unconfirmed")
  })

  it("drops a result that lands after the session was ended (generation guard)", async () => {
    storage.set(REFRESH_KEY, SENTINEL)
    let release: (response: Response) => void = () => undefined
    vi.stubGlobal(
      "fetch",
      vi.fn(
        () =>
          new Promise<Response>((resolve) => {
            release = resolve
          })
      )
    )

    const tab = await openTab()
    const pending = tab.client.sharedRefresh()
    await vi.waitFor(() => expect(globalThis.fetch).toHaveBeenCalled())
    tab.tokenStore.clearTokens()
    release(json(200, { accessToken: accessToken(1), refreshToken: SENTINEL }))

    expect(await pending).toEqual({ status: "ended" })
    expect(storage.has(REFRESH_KEY)).toBe(false)
    expect(tab.tokenStore.getAccessToken()).toBeNull()
  })

  it.each([
    [
      "a new token",
      () => json(200, { accessToken: accessToken(1), refreshToken: SENTINEL }),
    ],
    ["a final refusal", () => json(404, { code: "Auth.RefreshTokenNotFound" })],
  ])(
    "a refresh of the session before a sign-in, answered with %s, stores nothing and clears nothing",
    async (_, answer) => {
      storage.set(REFRESH_KEY, SENTINEL)
      let release: (response: Response) => void = () => undefined
      vi.stubGlobal(
        "fetch",
        vi.fn(
          () =>
            new Promise<Response>((resolve) => {
              release = resolve
            })
        )
      )

      const tab = await openTab()
      const pending = tab.client.sharedRefresh()
      await vi.waitFor(() => expect(globalThis.fetch).toHaveBeenCalled())
      const signedIn = accessToken(99)
      tab.tokenStore.setTokens(signedIn, SENTINEL)
      window.sessionStorage.setItem(COOKIE_CHECK_KEY, "unconfirmed")
      release(answer())

      expect(await pending).toEqual({ status: "unavailable", answer: null })
      expect(tab.tokenStore.getAccessToken()).toBe(signedIn)
      expect(storage.get(REFRESH_KEY)).toBe(SENTINEL)
      expect(tab.tokenStore.isCookieBlocked()).toBe(false)
    }
  )
})

interface SentRequest {
  path: string
  init: RequestInit | undefined
  signal: AbortSignal | undefined
  authorization: string | null
  answer: (response: Response) => void
}

/**
 * A server that takes every request and answers none by itself. A request given
 * up on rejects, as in a browser, and one given up on before it is made is not sent.
 */
function installSilentServer(): SentRequest[] {
  const sent: SentRequest[] = []
  vi.stubGlobal(
    "fetch",
    vi.fn((input: unknown, init?: RequestInit) => {
      const request = input instanceof Request ? input : null
      const signal = init?.signal ?? undefined
      return new Promise<Response>((resolve, reject) => {
        const giveUp = () => reject(signal?.reason as Error)
        if (signal?.aborted) return giveUp()
        signal?.addEventListener("abort", giveUp)
        const headers = request?.headers ?? new Headers(init?.headers)
        sent.push({
          path: new URL(request?.url ?? String(input)).pathname,
          init,
          signal,
          authorization: headers.get("Authorization"),
          answer: resolve,
        })
      })
    })
  )
  return sent
}

const ACCOUNT = "65c4e1e6-0000-0000-0000-000000000000"

/** Another tab wrote, or removed, the session key; it told every tab. */
function sessionKeyChanged(value: string | null): void {
  const oldValue = storage.get(REFRESH_KEY) ?? null
  if (value === null) storage.delete(REFRESH_KEY)
  else storage.set(REFRESH_KEY, value)
  window.dispatchEvent(
    Object.assign(storageEvent(REFRESH_KEY, value), { oldValue })
  )
}

/** S14: a late answer would write its cookie over the one of whoever came next. */
describe("what was asked for a session ends with it", () => {
  // Deliberate break, verified red: the renewal bound to its time limit alone.
  describe.each([
    ["a cookie's", SENTINEL],
    ["a body token's", "R0"],
  ])("a renewal still on its way, %s", (_, key) => {
    it.each<[string, (here: Tab, other: Tab) => void]>([
      ["a sign-out in this tab", (here) => here.tokenStore.clearTokens()],
      ["a sign-out in another tab", () => sessionKeyChanged(null)],
      [
        "a sign-in in this tab",
        (here) => here.tokenStore.setTokens(accessToken(99), SENTINEL),
      ],
      [
        "a sign-in of the same person in another tab",
        (_here, other) => other.tabSync.publishAccountChanged(ACCOUNT),
      ],
    ])("is given up on by %s", async (_, happens) => {
      storage.set(REFRESH_KEY, key)
      const sent = installSilentServer()
      const here = await openTab()
      const other = await openTab()
      here.tokenStore.setAccessToken(accessToken(1, -60))

      const renewal = here.client.sharedRefresh()
      await vi.waitFor(() => expect(sent).toHaveLength(1))
      expect(sent[0].signal?.aborted).toBe(false)
      happens(here, other)

      expect(sent[0].signal?.aborted).toBe(true)
      expect((await renewal).status).not.toBe("fresh")
      // Not even its second attempt.
      expect(sent).toHaveLength(1)
    })
  })

  // Deliberate break, verified red: each way to sign in without dropSignOuts.
  describe.each([
    ["with the cookie", null],
    ["with the access token", accessToken(1)],
  ])("a sign-out still on its way, %s", (_, token) => {
    it.each<[string, (here: Tab, other: Tab) => void]>([
      [
        "a sign-in in this tab",
        (here) => here.tokenStore.setTokens(accessToken(99), SENTINEL),
      ],
      ["a sign-in in another tab", () => sessionKeyChanged(SENTINEL)],
      [
        "a sign-in of the same person in another tab",
        (here, other) => {
          here.tokenStore.setAccessToken(accessToken(99))
          other.tabSync.publishAccountChanged(ACCOUNT)
        },
      ],
    ])("is given up on by %s", async (_, happens) => {
      const sent = installSilentServer()
      const here = await openTab()
      const other = await openTab()

      const outcome = here.client.endCookieSession("S1", token)
      await vi.waitFor(() => expect(sent).toHaveLength(1))
      happens(here, other)

      expect(sent[0].signal?.aborted).toBe(true)
      expect(await outcome).toBe("unknown")
      expect(sent).toHaveLength(1)
    })

    it("goes on when a request of the page it left comes back refused", async () => {
      // Deliberate break, verified red: a session's end that gives up sign-outs.
      storage.set(REFRESH_KEY, SENTINEL)
      const sent = installSilentServer()
      const here = await openTab()
      here.tokenStore.setAccessToken(accessToken(1))
      const read = here.client.api.GET("/api/v1/Users/me")
      await vi.waitFor(() => expect(sent).toHaveLength(1))
      const expired = vi.fn()
      window.addEventListener(here.tabSync.SESSION_EXPIRED_EVENT, expired)

      here.tokenStore.clearTokens()
      const outcome = here.client.endCookieSession("S1", token)
      sent[0].answer(json(401, { code: "Http.Unauthenticated" }))
      await read
      window.removeEventListener(here.tabSync.SESSION_EXPIRED_EVENT, expired)

      expect(expired).toHaveBeenCalledTimes(1)
      expect(sent[1].signal?.aborted).toBe(false)
      sent[1].answer(json(200, { ended: true }))
      expect(await outcome).toBe("ended")
    })

    it("is given up on after 20 seconds, and no sooner", async () => {
      const sent = installSilentServer()
      const here = await openTab()
      vi.useFakeTimers()
      try {
        const outcome = vi.fn()
        void here.client.endCookieSession("S1", token).then(outcome)

        await vi.advanceTimersByTimeAsync(19_900)
        expect(outcome).not.toHaveBeenCalled()
        await vi.advanceTimersByTimeAsync(200)
        expect(outcome).toHaveBeenCalledWith("unknown")
        expect(sent).toHaveLength(1)
      } finally {
        vi.useRealTimers()
      }
    })
  })
})

/** S14: her change, saved while another page holds the renewal, is hers alone. */
describe("a request that waited for a renewal", () => {
  /** Her two changes wait here, while another tab holds the renewal and has no answer. */
  async function changesThatWait() {
    storage.set(REFRESH_KEY, SENTINEL)
    const sent = installSilentServer()
    const here = await openTab()
    const other = await openTab()
    const lock: { release?: () => void } = {}
    void other.tabSync.withRefreshLock(
      () => new Promise<void>((resolve) => (lock.release = resolve))
    )
    await vi.waitFor(() => expect(lock.release).toBeDefined())
    const save = () =>
      here.client.api
        .PUT("/api/v1/Users/me", { body: { firstName: "Hers" } as never })
        .then(
          () => "answered",
          (error: Error) => error.name
        )
    const changes = [save(), save()]
    await new Promise((resolve) => setTimeout(resolve, 0))
    expect(sent).toHaveLength(0)
    return { here, sent, changes, waitEnds: () => lock.release?.() }
  }

  it("is not sent once somebody else signed in", async () => {
    // Deliberate break, verified red: the generation not compared after the wait.
    const { here, sent, changes, waitEnds } = await changesThatWait()
    // A step-up of hers, which would send its change again on a yes.
    const proved = here.client.refreshSessionNow()

    here.tokenStore.clearTokens()
    const his = accessToken(99)
    here.tokenStore.setTokens(his, SENTINEL)
    waitEnds()

    // As a request without an answer.
    expect(await Promise.all(changes)).toEqual(["TypeError", "TypeError"])
    expect(await proved).toBe(false)
    expect(sent).toHaveLength(0)

    // His own goes out as ever.
    void here.client.api.GET("/api/v1/Users/me")
    await vi.waitFor(() => expect(sent).toHaveLength(1))
    expect(sent[0].authorization).toBe(`Bearer ${his}`)
  })

  it("carries no token once she signed out", async () => {
    const { here, sent, waitEnds } = await changesThatWait()

    here.tokenStore.clearTokens()
    waitEnds()

    await vi.waitFor(() => expect(sent).toHaveLength(2))
    expect(sent.map(({ authorization }) => authorization)).toEqual([null, null])
  })
})

describe("a sign-out that never reached the server", () => {
  const marker = (sid: string | null) => JSON.stringify({ at: Date.now(), sid })

  it("is finished on the next load with the cookie alone, bound to its session", async () => {
    storage.set(LOGOUT_PENDING_KEY, marker("S1"))
    const server = installCookieServer({ jar: "C0", jarSession: "S1" })

    const tab = await openTab()
    await tab.client.completePendingLogout()

    expect(server.cookieSignOuts).toEqual([{ sessionId: "S1" }])
    expect(server.jar()).toBeNull()
    expect(server.bodies).toEqual([]) // no refresh, no access token minted
    expect(storage.has(LOGOUT_PENDING_KEY)).toBe(false)
  })

  it("leaves a newer sign-in's cookie alone", async () => {
    storage.set(LOGOUT_PENDING_KEY, marker("OLD"))
    const server = installCookieServer({ jar: "C9", jarSession: "NEW" })

    const tab = await openTab()
    await tab.client.completePendingLogout()

    expect(server.jar()).toBe("C9")
    expect(storage.has(LOGOUT_PENDING_KEY)).toBe(false)
  })

  it("ends the local session too when the tab was closed mid sign-out, with a body token", async () => {
    // Only a body token's sign-out waits for the server with the session still here.
    storage.set(REFRESH_KEY, "R0")
    storage.set(LOGOUT_PENDING_KEY, marker("S1"))
    installCookieServer({ jarSession: "S1" })

    const tab = await openTab()
    await tab.client.completePendingLogout()

    expect(storage.has(REFRESH_KEY)).toBe(false)
    expect(storage.has(LOGOUT_PENDING_KEY)).toBe(false)
  })

  it("keeps the marker while the server is still unreachable", async () => {
    storage.set(LOGOUT_PENDING_KEY, marker("S1"))
    vi.stubGlobal(
      "fetch",
      vi.fn(async () => {
        throw new TypeError("Failed to fetch")
      })
    )

    const tab = await openTab()
    await tab.client.completePendingLogout()

    expect(storage.has(LOGOUT_PENDING_KEY)).toBe(true)
  })

  it("is given up on when another tab signed in, and leaves its session alone", async () => {
    storage.set(LOGOUT_PENDING_KEY, marker("S1"))
    const sent = installSilentServer()
    const here = await openTab()
    const pending = here.client.completePendingLogout()
    await vi.waitFor(() => expect(sent).toHaveLength(1))

    sessionKeyChanged(SENTINEL)
    await pending

    expect(storage.get(REFRESH_KEY)).toBe(SENTINEL)
    expect(storage.has(LOGOUT_PENDING_KEY)).toBe(true)
  })

  it("spares, when it is answered late, a session another tab has just stored", async () => {
    // Before this tab is told of it. Deliberate break, verified red: whether there
    // was a session here asked after the answer, not before the request.
    storage.set(LOGOUT_PENDING_KEY, marker("S1"))
    const sent = installSilentServer()
    const here = await openTab()
    const pending = here.client.completePendingLogout()
    await vi.waitFor(() => expect(sent).toHaveLength(1))

    storage.set(REFRESH_KEY, SENTINEL)
    sent[0].answer(json(200, { ended: true }))
    await pending

    expect(storage.get(REFRESH_KEY)).toBe(SENTINEL)
    expect(storage.has(LOGOUT_PENDING_KEY)).toBe(false)
  })

  it("stands down, without a session to bind to, when a sign-in already replaced the cookie", async () => {
    storage.set(LOGOUT_PENDING_KEY, marker(null))
    storage.set(REFRESH_KEY, SENTINEL)
    const server = installCookieServer({ jar: "NEW" })

    const tab = await openTab()
    await tab.client.completePendingLogout()

    expect(server.calls()).toBe(0)
    expect(storage.has(LOGOUT_PENDING_KEY)).toBe(false)
    expect(storage.get(REFRESH_KEY)).toBe(SENTINEL)
  })
})

/** OI-184: what a sign-out request came to is the server's word, or not settled. */
describe("the answer to a sign-out", () => {
  const html = (status: number) =>
    new Response("<h1>Forbidden</h1>", {
      status,
      headers: { "content-type": "text/html" },
    })

  const ANSWERS: [string, () => Response, string][] = [
    ["a success", () => json(200, { ended: true }), "ended"],
    ["another session's cookie", () => json(200, { ended: false }), "kept"],
    [
      "the server's own 403",
      () => json(403, { code: "Auth.FirstPartyOriginRequired" }),
      "refused",
    ],
    [
      "the server's own 400",
      () => json(400, { code: "Http.BadRequest" }),
      "refused",
    ],
    ["a proxy's 403 page", () => html(403), "unknown"],
    ["a proxy's 403 in JSON", () => json(403, { error: "blocked" }), "unknown"],
    ["a 429", () => json(429, { code: "Http.RateLimited" }), "unknown"],
    ["a 503", () => json(503, { code: "Http.Unavailable" }), "unknown"],
  ]

  // Deliberate break, verified red: a refusal without a code taken for the server's.
  it.each(ANSWERS)("%s", async (_, answer, outcome) => {
    const sent = installSilentServer()
    const here = await openTab()

    const asked = here.client.endCookieSession("S1")
    sent[0].answer(answer())

    expect(await asked).toBe(outcome)
  })

  it.each(ANSWERS)(
    "%s, asked for again on the next load",
    async (_, answer, outcome) => {
      // A tab closed mid sign-out, with a body token: its session is still here.
      storage.set(REFRESH_KEY, "R0")
      storage.set(
        LOGOUT_PENDING_KEY,
        JSON.stringify({ at: Date.now(), sid: "S1" })
      )
      const sent = installSilentServer()
      const here = await openTab()

      const asked = here.client.completePendingLogout()
      await vi.waitFor(() => expect(sent).toHaveLength(1))
      sent[0].answer(answer())

      expect(await asked).toBe(outcome)
      expect(storage.has(LOGOUT_PENDING_KEY)).toBe(outcome === "unknown")
      expect(storage.has(REFRESH_KEY)).toBe(
        outcome === "unknown" || outcome === "kept"
      )
    }
  )

  it("is null when there was nothing to ask", async () => {
    const sent = installSilentServer()
    const here = await openTab()

    expect(await here.client.completePendingLogout()).toBeNull()
    expect(sent).toHaveLength(0)
  })

  it("comes to a request that outlives its page, asked at the click and not again", async () => {
    const sent = installSilentServer()
    const here = await openTab()

    const asked = here.client.endCookieSession("S1", accessToken(1))
    sent[0].answer(json(503, {}))
    await vi.waitFor(() => expect(sent).toHaveLength(2))
    sent[1].answer(json(503, {}))
    await asked
    here.tokenStore.markLogoutPending("S1")
    void here.client.completePendingLogout()
    await vi.waitFor(() => expect(sent).toHaveLength(3))

    expect(sent.map(({ path, init }) => [path, init?.keepalive])).toEqual([
      ["/api/v1/Auth/logout", true],
      ["/api/v1/Auth/logout/cookie", true],
      ["/api/v1/Auth/logout/cookie", false],
    ])
  })

  it("is no longer waited for after a sign-in, which removes the mark", async () => {
    // Deliberate break, verified red: the mark left behind.
    installSilentServer()
    const here = await openTab()
    here.tokenStore.markLogoutPending("S1")

    here.tokenStore.setTokens(accessToken(1), SENTINEL)

    expect(storage.has(LOGOUT_PENDING_KEY)).toBe(false)
  })
})

/** OI-184: the sign-out page's request, which leaves with the click. */
describe("the end of the browser's single sign-on", () => {
  it("is a request the browser has nothing to ask about first, and that outlives its page", async () => {
    // Deliberate break, verified red: a header on it.
    const sent = installSilentServer()
    const here = await openTab()

    const asked = here.client.endBrowserSignIn(here.tokenStore.signOutSignal())

    // In the same step as the call.
    expect(sent.map(({ path, init }) => ({ path, init }))).toEqual([
      {
        path: "/api/v1/Auth/end-session",
        init: {
          method: "POST",
          credentials: "include",
          keepalive: true,
          signal: expect.any(AbortSignal) as unknown,
        },
      },
    ])
    sent[0].answer(new Response(null, { status: 204 }))
    expect(await asked).toBe(true)
  })

  it.each([200, 400, 403, 429, 500, 503])(
    "is not confirmed by a %i",
    async (status) => {
      const sent = installSilentServer()
      const here = await openTab()

      const asked = here.client.endBrowserSignIn(
        here.tokenStore.signOutSignal()
      )
      sent[0].answer(json(status, {}))

      expect(await asked).toBe(false)
    }
  )

  it("is not confirmed when the network fails", async () => {
    vi.stubGlobal(
      "fetch",
      vi.fn(async () => {
        throw new TypeError("Failed to fetch")
      })
    )
    const here = await openTab()

    expect(
      await here.client.endBrowserSignIn(here.tokenStore.signOutSignal())
    ).toBe(false)
  })

  it("is given up on by a sign-in, and not asked for after one", async () => {
    const sent = installSilentServer()
    const here = await openTab()
    const over = here.tokenStore.signOutSignal()

    const asked = here.client.endBrowserSignIn(over)
    here.tokenStore.dropSignOuts()

    expect(sent[0].signal?.aborted).toBe(true)
    expect(await asked).toBe(false)
    expect(await here.client.endBrowserSignIn(over)).toBe(false)
    expect(sent).toHaveLength(1)
  })

  it("is given up on after 20 seconds, and no sooner", async () => {
    const sent = installSilentServer()
    const here = await openTab()
    vi.useFakeTimers()
    try {
      const confirmed = vi.fn()
      void here.client
        .endBrowserSignIn(here.tokenStore.signOutSignal())
        .then(confirmed)

      await vi.advanceTimersByTimeAsync(19_900)
      expect(confirmed).not.toHaveBeenCalled()
      await vi.advanceTimersByTimeAsync(200)
      expect(confirmed).toHaveBeenCalledWith(false)
      expect(sent).toHaveLength(1)
    } finally {
      vi.useRealTimers()
    }
  })
})

describe("refreshSessionNow (S08)", () => {
  it("refreshes in cookie mode although the token is still fresh, and stores the new one", async () => {
    // A second factor proved inside the session: the server changed, the token
    // did not, and only a newly minted one carries the authority back.
    storage.set(REFRESH_KEY, SENTINEL)
    const server = installCookieServer({ jar: "C0" })
    const tab = await openTab()
    const before = accessToken(99)
    tab.tokenStore.setAccessToken(before)

    expect(await tab.client.refreshSessionNow()).toBe(true)

    expect(server.bodies).toEqual([NAMED])
    expect(server.credentials).toEqual(["include"])
    expect(tab.tokenStore.getAccessToken()).not.toBe(before)
    // The token the server minted for this refresh (jti "access-1").
    expect(atob(tab.tokenStore.getAccessToken()!.split(".")[1].replace(/-/g, "+").replace(/_/g, "/"))).toContain('"jti":"access-1"')
    expect(server.reuseDetections()).toBe(0)
  })

  it("keeps the session and the token it had when the outcome is unknown", async () => {
    storage.set(REFRESH_KEY, SENTINEL)
    const tab = await openTab()
    const before = accessToken(99)
    tab.tokenStore.setAccessToken(before)
    vi.stubGlobal("fetch", vi.fn(async () => {
      throw new TypeError("network down")
    }))
    const expired = vi.fn()
    window.addEventListener(tab.client.SESSION_EXPIRED_EVENT, expired)

    try {
      expect(await tab.client.refreshSessionNow()).toBe(false)
    } finally {
      window.removeEventListener(tab.client.SESSION_EXPIRED_EVENT, expired)
    }

    expect(tab.tokenStore.getAccessToken()).toBe(before)
    expect(storage.get(REFRESH_KEY)).toBe(SENTINEL)
    expect(expired).not.toHaveBeenCalled()
  })

  it("ends the session when the server says it is over", async () => {
    storage.set(REFRESH_KEY, SENTINEL)
    installCookieServer({ jar: null })
    const tab = await openTab()
    tab.tokenStore.setAccessToken(accessToken(99))
    const expired = vi.fn()
    window.addEventListener(tab.client.SESSION_EXPIRED_EVENT, expired)

    try {
      expect(await tab.client.refreshSessionNow()).toBe(false)
    } finally {
      window.removeEventListener(tab.client.SESSION_EXPIRED_EVENT, expired)
    }

    expect(tab.tokenStore.getAccessToken()).toBeNull()
    expect(storage.has(REFRESH_KEY)).toBe(false)
    expect(expired).toHaveBeenCalled()
  })
})

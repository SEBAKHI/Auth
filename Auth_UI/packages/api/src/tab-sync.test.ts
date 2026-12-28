import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

/**
 * Cross-tab behaviour of a cookie session (S01). The session key holds the
 * sentinel, so every tab sees the SAME value before and after a rotation: the
 * listener must read a write as "rotated", only a removal as "signed out", and
 * the channel must carry the access token and nothing else.
 *
 * Like client.test.ts, every "tab" is a fresh module instance loaded after
 * resetModules(), sharing one localStorage and one channel bus — and there are
 * no static imports of the token stack, which would be a third instance.
 */

vi.mock("@authsystem/i18n", () => ({
  default: { language: "en", t: (key: string) => key },
}))

const REFRESH_KEY = "auth.refreshToken"
const RENEWAL_KEY = "auth.renewalId"
const SENTINEL = "__cookie__"

let storage: Map<string, string>
let posted: unknown[]

function installLocalStorage(): Map<string, string> {
  const store = new Map<string, string>()
  const mock: Storage = {
    getItem: (key) => store.get(key) ?? null,
    setItem: (key, value) => void store.set(key, String(value)),
    removeItem: (key) => void store.delete(key),
    clear: () => store.clear(),
    key: (index) => Array.from(store.keys())[index] ?? null,
    get length() {
      return store.size
    },
  }
  vi.stubGlobal("localStorage", mock)
  Object.defineProperty(window, "localStorage", { value: mock, configurable: true, writable: true })
  return store
}

/** A FIFO lock manager: a stub that granted at once would prove nothing. */
function installWebLocks(): void {
  const tails = new Map<string, Promise<unknown>>()
  Object.defineProperty(navigator, "locks", {
    configurable: true,
    writable: true,
    value: {
      request: (name: string, a: unknown, b?: unknown) => {
        const callback = (typeof a === "function" ? a : b) as () => Promise<unknown>
        const run = (tails.get(name) ?? Promise.resolve()).then(() => callback())
        tails.set(name, run.catch(() => undefined))
        return run
      },
    },
  })
}

/** Delivers to every other channel of the name, never to the sender. */
function installBroadcastChannel(): void {
  const open = new Set<Channel>()
  class Channel {
    onmessage: ((event: MessageEvent) => void) | null = null
    readonly name: string
    constructor(name: string) {
      this.name = name
      open.add(this)
    }
    postMessage(data: unknown) {
      posted.push(data)
      for (const peer of open) {
        if (peer !== this && peer.name === this.name) peer.onmessage?.({ data } as MessageEvent)
      }
    }
    close() {
      open.delete(this)
    }
  }
  vi.stubGlobal("BroadcastChannel", Channel)
}

function accessToken(sequence: number, sub?: string): string {
  const payload = btoa(
    JSON.stringify({
      sub,
      jti: `a${sequence}`,
      exp: Math.floor(Date.now() / 1000) + 900,
    })
  )
  return `h.${payload.replace(/=+$/, "")}.s`
}

type Tab = {
  client: typeof import("@authsystem/api/client")
  tokenStore: typeof import("@authsystem/api/token-store")
  tabSync: typeof import("@authsystem/api/tab-sync")
}
const tabs: Tab[] = []

async function openTab(): Promise<Tab> {
  vi.resetModules()
  const tokenStore = await import("@authsystem/api/token-store")
  const tabSync = await import("@authsystem/api/tab-sync")
  const client = await import("@authsystem/api/client")
  const tab = { client, tokenStore, tabSync }
  tabs.push(tab)
  // startTabSync reconciles under the lock; let that settle.
  await new Promise((resolve) => setTimeout(resolve, 0))
  return tab
}

function storageEvent(key: string, newValue: string | null): StorageEvent {
  const event = new Event("storage") as StorageEvent
  Object.assign(event, { key, newValue, storageArea: window.localStorage })
  return event
}

let refreshes = 0
function installCookieRefresh(): void {
  vi.stubGlobal(
    "fetch",
    vi.fn(async () => {
      refreshes += 1
      return new Response(JSON.stringify({ accessToken: accessToken(refreshes), refreshToken: SENTINEL }), {
        status: 200,
        headers: { "content-type": "application/json" },
      })
    })
  )
}

beforeEach(() => {
  storage = installLocalStorage()
  posted = []
  refreshes = 0
  installWebLocks()
  installBroadcastChannel()
})

afterEach(() => {
  for (const tab of tabs.splice(0)) tab.tabSync.stopTabSync()
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
  vi.resetModules()
})

describe("a cookie session across tabs", () => {
  it("writing the sentinel in one tab does not end the session in another", async () => {
    storage.set(REFRESH_KEY, SENTINEL)
    const other = await openTab()
    const token = accessToken(0)
    other.tokenStore.setAccessToken(token)
    const expired = vi.fn()
    window.addEventListener(other.tabSync.SESSION_EXPIRED_EVENT, expired)

    window.dispatchEvent(storageEvent(REFRESH_KEY, SENTINEL))

    window.removeEventListener(other.tabSync.SESSION_EXPIRED_EVENT, expired)
    expect(expired).not.toHaveBeenCalled()
    expect(other.tokenStore.getAccessToken()).toBe(token)
  })

  it("removing the key ends the session in the other tab", async () => {
    storage.set(REFRESH_KEY, SENTINEL)
    const other = await openTab()
    const expired = vi.fn()
    window.addEventListener(other.tabSync.SESSION_EXPIRED_EVENT, expired)

    window.dispatchEvent(storageEvent(REFRESH_KEY, null))

    window.removeEventListener(other.tabSync.SESSION_EXPIRED_EVENT, expired)
    expect(expired).toHaveBeenCalled()
  })

  it("a new tab asks the others for an access token when the key holds the sentinel", async () => {
    storage.set(REFRESH_KEY, SENTINEL)
    await openTab()

    expect(posted).toContainEqual({ kind: "hello" })
  })

  it("a new tab without a session asks nobody", async () => {
    await openTab()

    expect(posted).not.toContainEqual({ kind: "hello" })
  })

  it("puts nothing but access tokens on the channel", async () => {
    storage.set(REFRESH_KEY, SENTINEL)
    installCookieRefresh()
    const tabA = await openTab()
    await openTab()

    await tabA.client.sharedRefresh()

    const carried = posted.filter((message) => (message as { kind: string }).kind === "access")
    expect(carried.length).toBeGreaterThan(0)
    for (const message of posted) {
      expect(Object.keys(message as object).sort()).toEqual(
        (message as { kind: string }).kind === "access" ? ["kind", "token"] : ["kind"]
      )
      expect(JSON.stringify(message)).not.toContain(SENTINEL)
    }
  })
})

describe("a sign-in in another tab replaced the session", () => {
  /** A tab that holds `token`, and what it did when another tab signed in as `account`. */
  async function hear(token: string | null, account: string | undefined) {
    storage.set(REFRESH_KEY, SENTINEL)
    const reload = vi.fn()
    vi.stubGlobal("location", { reload, href: "https://console.example.com/profile" })
    const heard = await openTab()
    const signedIn = await openTab()
    heard.tokenStore.setAccessToken(token)
    const generation = heard.tokenStore.currentGeneration()
    const expired = vi.fn()
    window.addEventListener(heard.tabSync.SESSION_EXPIRED_EVENT, expired)

    signedIn.tabSync.publishAccountChanged(account)

    window.removeEventListener(heard.tabSync.SESSION_EXPIRED_EVENT, expired)
    // Not a sign-out: the session key is the new account's, and every tab shares it.
    expect(storage.get(REFRESH_KEY)).toBe(SENTINEL)
    expect(expired).not.toHaveBeenCalled()
    return {
      reloads: reload.mock.calls.length,
      generations: heard.tokenStore.currentGeneration() - generation,
    }
  }

  it("reloads the tab of another account, and never the tab that signed in", async () => {
    expect(await hear(accessToken(0, "account-a"), "account-b")).toEqual({
      reloads: 1,
      generations: 0,
    })
    expect(posted).toContainEqual({
      kind: "account-changed",
      account: "account-b",
    })
  })

  it.each([
    ["holds no token to say whose it is", null, "account-b"],
    [
      "heard an older bundle, which names no account",
      accessToken(0, "account-a"),
      undefined,
    ],
  ])("reloads a tab that %s", async (_, token, account) => {
    expect((await hear(token, account)).reloads).toBe(1)
  })

  it("leaves the tab of the same account as it is; only a refresh it had asked for no longer counts", async () => {
    expect(await hear(accessToken(0, "Account-A"), "account-a")).toEqual({
      reloads: 0,
      generations: 1,
    })
  })
})

/**
 * S14: a renewal whose answer never arrived is asked again under its own name, by
 * whichever attempt, load or tab comes next: the server knows it by that name and
 * gives it the answer it was given.
 */
describe("the name of a cookie's renewal", () => {
  type Answer = () => Response | Promise<Response>
  const token =
    (sequence: number): Answer =>
    () =>
      new Response(
        JSON.stringify({
          accessToken: accessToken(sequence),
          refreshToken: SENTINEL,
        }),
        { status: 200 }
      )
  const unavailable: Answer = () => new Response("{}", { status: 503 })
  const lost: Answer = () => {
    throw new TypeError("Failed to fetch")
  }

  /** The names the server was given, in order; each request gets the next answer. */
  let names: (string | undefined)[]
  function answer(...answers: Answer[]): void {
    vi.stubGlobal(
      "fetch",
      vi.fn(async (_: unknown, init?: RequestInit) => {
        names.push(
          (JSON.parse(String(init?.body)) as { renewalId?: string }).renewalId
        )
        const next = answers.shift()
        if (!next) throw new Error("one refresh more than expected")
        return next()
      })
    )
  }

  beforeEach(() => {
    storage.set(REFRESH_KEY, SENTINEL)
    names = []
  })

  it("is the same for the second attempt of one refresh, and a new one after a stored answer", async () => {
    // Deliberate break, verified red: a name made anew for the second attempt.
    answer(lost, token(1), token(2))
    const tab = await openTab()

    expect(await tab.client.sharedRefresh()).toEqual({ status: "fresh" })
    expect(names[1]).toMatch(/^[0-9a-f-]{36}$/)
    expect(names[0]).toBe(names[1])
    expect(storage.has(RENEWAL_KEY)).toBe(false)

    tab.tokenStore.setAccessToken(null)
    await tab.client.sharedRefresh()
    expect(names[2]).not.toBe(names[1])
  })

  it.each([
    ["no answer", [lost, lost]],
    ["a 503", [unavailable]],
    [
      "an answer nobody can read",
      [() => new Response("<html>", { status: 200 })],
    ],
  ] as [string, Answer[]][])(
    "stays after %s, for the refresh after a reload",
    async (_, answers) => {
      answer(...answers, token(1))
      const before = await openTab()
      expect(await before.client.sharedRefresh()).toMatchObject({
        status: "unavailable",
      })
      before.tabSync.stopTabSync()

      const reloaded = await openTab()

      expect(storage.get(REFRESH_KEY)).toBe(SENTINEL)
      expect(await reloaded.client.sharedRefresh()).toEqual({ status: "fresh" })
      expect(new Set(names).size).toBe(1)
    }
  )

  it("is the first tab's for a tab that went on without the lock", async () => {
    const waiting: ((response: Response) => void)[] = []
    const held: Answer = () =>
      new Promise<Response>((resolve) => waiting.push(resolve))
    answer(held, held, token(3))
    const first = await openTab()
    const second = await openTab()
    // What waiting too long for the lock comes to: both go on at once.
    Object.defineProperty(navigator, "locks", {
      configurable: true,
      writable: true,
      value: undefined,
    })

    const both = [first.client.sharedRefresh(), second.client.sharedRefresh()]
    await vi.waitFor(() => expect(waiting).toHaveLength(2))
    expect(names[0]).toBe(names[1])

    waiting[0](await token(1)())
    expect(await both[0]).toEqual({ status: "fresh" })
    // The next renewal is under way when the second tab's answer arrives: it keeps its name.
    storage.set(RENEWAL_KEY, "0f8fad5b-d9cb-469f-a165-70867728950e")
    waiting[1](await token(1)())
    expect(await both[1]).toEqual({ status: "fresh" })
    expect(storage.get(RENEWAL_KEY)).toBe(
      "0f8fad5b-d9cb-469f-a165-70867728950e"
    )
  })

  it("goes with the session, and with a sign-in that replaces it", async () => {
    answer(unavailable, unavailable)
    const tab = await openTab()

    await tab.client.sharedRefresh()
    expect(storage.has(RENEWAL_KEY)).toBe(true)
    tab.tokenStore.setTokens(accessToken(5), SENTINEL)
    expect(storage.has(RENEWAL_KEY)).toBe(false)

    tab.tokenStore.setAccessToken(null)
    await tab.client.sharedRefresh()
    expect(storage.has(RENEWAL_KEY)).toBe(true)
    tab.tabSync.emitSessionExpired()
    expect(storage.has(RENEWAL_KEY)).toBe(false)
  })

  it("repeats within the tab where the storage cannot be read", async () => {
    answer(unavailable, token(1), token(2))
    const tab = await openTab()
    const refuse = () => {
      throw new Error("blocked")
    }
    Object.assign(window.localStorage, {
      getItem: refuse,
      setItem: refuse,
      removeItem: refuse,
    })

    expect(await tab.client.sharedRefresh()).toMatchObject({
      status: "unavailable",
    })
    expect(await tab.client.sharedRefresh()).toEqual({ status: "fresh" })
    tab.tokenStore.setAccessToken(null)
    await tab.client.sharedRefresh()

    expect(names[0]).toMatch(/^[0-9a-f-]{36}$/)
    expect(names[1]).toBe(names[0])
    expect(names[2]).not.toBe(names[0])
  })

  it("is made anew when what is stored is no name: the server would refuse it every time", async () => {
    storage.set(RENEWAL_KEY, "1767000000000")
    answer(token(1))
    const tab = await openTab()

    expect(await tab.client.sharedRefresh()).toEqual({ status: "fresh" })
    expect(names[0]).toMatch(/^[0-9a-f-]{36}$/)
  })

  it("stays when the server says nothing for twenty seconds, one limit for both attempts", async () => {
    const limits: number[] = []
    const clock = new AbortController()
    vi.spyOn(AbortSignal, "timeout").mockImplementation((ms) => {
      limits.push(ms)
      return clock.signal
    })
    const fetchMock = vi.fn(
      (_: unknown, init?: RequestInit) =>
        new Promise<Response>((_, reject) => {
          const signal = init?.signal as AbortSignal
          const giveUp = () =>
            reject(new DOMException("timed out", "TimeoutError"))
          if (signal.aborted) giveUp()
          else signal.addEventListener("abort", giveUp)
        })
    )
    vi.stubGlobal("fetch", fetchMock)
    const tab = await openTab()
    // The lock's own limits, of this stand-in's requests, are not the question here.
    limits.length = 0

    const refresh = tab.client.sharedRefresh()
    await vi.waitFor(() => expect(fetchMock).toHaveBeenCalledTimes(1))
    const name = storage.get(RENEWAL_KEY)
    expect(limits).toEqual([10_000, 20_000])
    clock.abort()

    expect(await refresh).toEqual({ status: "unavailable", answer: null })
    expect(fetchMock.mock.calls.map(([, init]) => init?.signal)).toEqual([
      clock.signal,
      clock.signal,
    ])
    expect(storage.get(RENEWAL_KEY)).toBe(name)
    expect(storage.get(REFRESH_KEY)).toBe(SENTINEL)
  })
})

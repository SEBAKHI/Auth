import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react"
import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { webcrypto } from "node:crypto"
import { MemoryRouter } from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"

vi.mock("@authsystem/api/env", () => ({
  API_BASE_URL: "https://api.example.com",
  GOOGLE_CLIENT_ID: "",
  APPLE_SERVICES_ID: "",
}))

const { post, loginExternal, complete, toast, providers, fetchProviders } = vi.hoisted(() => ({
  complete: vi.fn(),
  post: vi.fn(),
  loginExternal: vi.fn(),
  toast: { success: vi.fn(), error: vi.fn() },
  providers: { googleEnabled: true, googleExpected: true },
  fetchProviders: vi.fn(),
}))

vi.mock("@authsystem/api/client", () => ({ api: { POST: (...args: unknown[]) => post(...args) } }))

vi.mock("@authsystem/auth/auth-context", () => ({
  useAuth: () => ({ loginExternal }),
}))

// The real rule, watched: what the button hands it.
vi.mock("../login-completion", async (importOriginal) => {
  const { useLoginCompletion } = await importOriginal<typeof import("../login-completion")>()
  const { useMemo } = await import("react")
  return {
    useLoginCompletion: () => {
      const real = useLoginCompletion()
      const run = real.complete
      return { ...real, complete: useMemo(() => complete.mockImplementation(run), [run]) }
    },
  }
})

vi.mock("sonner", () => ({ toast }))

vi.mock("./use-external-providers", async (importActual) => {
  const actual = await importActual<typeof import("./use-external-providers")>()
  return {
    ...actual,
    useExternalProviders: () => ({
      ...providers,
      googleClientId: "test-client.apps.googleusercontent.com",
      appleEnabled: false,
      appleServicesId: "",
    }),
    externalProvidersQuery: () => ({ queryKey: ["external-providers"], queryFn: fetchProviders, staleTime: 0 }),
  }
})

const requestExternalNonce = vi.fn<(options?: ExternalNonceRequest) => Promise<ExternalNonceResult>>()
vi.mock("./request-nonce", () => ({
  requestExternalNonce: (options?: ExternalNonceRequest) => requestExternalNonce(options),
}))

import { ExternalProviders } from "./external-providers"
import { GOOGLE_CHANNEL } from "./google-code-flow"
import { recordNonceRefusal, resetNonceRefusals } from "./nonce-refusals"
import type { ExternalNonceRequest, ExternalNonceResult } from "./request-nonce"

/**
 * S02 PR D: the "Continue with Google" button and its code flow, with the popup, the channel,
 * the API and the sign-in replaced at their edges. What each test sees is what a person sees:
 * the button, the popup's address, the toasts, and the calls the page makes.
 *
 * Deliberate breaks, each verified red: the section drawn only on the live answer
 * (googleEnabled); a message accepted whatever its state; a message accepted twice; a
 * postMessage accepted from any origin; access_denied reported; the blocked-popup line removed;
 * the popup left open when Google turns out off; the exchange's verifier taken from a new value;
 * the button disabled while Google's window is open (REVIEW 162 F4).
 */

const LIVE_GOOGLE = [{ code: "google", name: "Google", iconUrl: "", clientId: "test-client.apps.googleusercontent.com" }]

class FakeChannel {
  static instances: FakeChannel[] = []
  onmessage: ((event: MessageEvent) => void) | null = null
  readonly name: string
  constructor(name: string) {
    this.name = name
    FakeChannel.instances.push(this)
  }
  postMessage() {}
  close() {
    FakeChannel.instances = FakeChannel.instances.filter((channel) => channel !== this)
  }
  static emit(data: unknown) {
    for (const channel of FakeChannel.instances.filter((c) => c.name === GOOGLE_CHANNEL)) {
      channel.onmessage?.({ data } as MessageEvent)
    }
  }
}

interface FakePopup {
  closed: boolean
  close: ReturnType<typeof vi.fn>
  focus: ReturnType<typeof vi.fn>
  location: { replace: ReturnType<typeof vi.fn> }
}

let popup: FakePopup
let open: ReturnType<typeof vi.spyOn>

function newPopup(): FakePopup {
  const created: FakePopup = {
    closed: false,
    close: vi.fn(() => {
      created.closed = true
    }),
    focus: vi.fn(),
    location: { replace: vi.fn() },
  }
  return created
}

function renderSection(
  recoveryPath?: string,
  onCredential?: (credential: { provider: string; idToken: string; nonce?: string }) => void
) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } })
  return render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={["/login"]}>
        <ExternalProviders recoveryPath={recoveryPath} onCredential={onCredential} />
      </MemoryRouter>
    </QueryClientProvider>
  )
}

/** Clicks the button and waits until the popup was sent to Google; returns the authorize URL. */
async function clickAndReachGoogle(): Promise<URL> {
  fireEvent.click(screen.getByRole("button", { name: "Continue with Google" }))
  await waitFor(() => expect(popup.location.replace).toHaveBeenCalledTimes(1))
  return new URL(popup.location.replace.mock.calls[0][0] as string)
}

beforeEach(() => {
  vi.stubGlobal("crypto", webcrypto)
  vi.stubGlobal("BroadcastChannel", FakeChannel)
  FakeChannel.instances = []
  providers.googleEnabled = true
  providers.googleExpected = true
  popup = newPopup()
  open = vi.spyOn(window, "open").mockImplementation(() => popup as unknown as Window)
  requestExternalNonce.mockReset().mockResolvedValue({ nonce: "server-nonce" })
  resetNonceRefusals()
  fetchProviders.mockReset().mockResolvedValue(LIVE_GOOGLE)
  post.mockReset().mockResolvedValue({ data: { idToken: "the-id-token" }, response: new Response("{}") })
  loginExternal.mockReset().mockResolvedValue({ status: "success" })
  toast.success.mockReset()
  toast.error.mockReset()
})

afterEach(() => {
  vi.restoreAllMocks()
  vi.unstubAllGlobals()
})

describe("the Google button", () => {
  it("shows with the page, from this browser's hint, before the live answer, with the or-divider", () => {
    providers.googleEnabled = false
    providers.googleExpected = true

    renderSection()

    expect(screen.getByRole("button", { name: "Continue with Google" })).toBeVisible()
    expect(screen.getByText("or")).toBeVisible()
    expect(document.querySelector('script[src*="accounts.google.com"]')).toBeNull()
  })

  it("is absent when Google is neither offered nor expected", () => {
    providers.googleEnabled = false
    providers.googleExpected = false

    const view = renderSection()

    expect(view.container).toBeEmptyDOMElement()
  })

  it("opens the popup in the click itself, then sends it to Google with a fresh state, the PKCE challenge and the server nonce", async () => {
    renderSection()

    const url = await clickAndReachGoogle()

    expect(open).toHaveBeenCalledTimes(1)
    expect(open.mock.calls[0][0]).toBe("about:blank")
    // A fresh name per attempt: another page cannot find the popup by a known name.
    expect(open.mock.calls[0][1]).toMatch(/^google-sign-in-[A-Za-z0-9_-]{16}$/)
    expect(open.mock.calls[0][2]).toMatch(/^popup,width=500,height=640,/)
    expect(url.origin + url.pathname).toBe("https://accounts.google.com/o/oauth2/v2/auth")
    expect(url.searchParams.get("client_id")).toBe("test-client.apps.googleusercontent.com")
    expect(url.searchParams.get("redirect_uri")).toBe(`${window.location.origin}/google-callback.html`)
    expect(url.searchParams.get("nonce")).toBe("server-nonce")
    expect(url.searchParams.get("state")).toMatch(/^[A-Za-z0-9_-]{43}$/)
    expect(url.searchParams.get("code_challenge")).toMatch(/^[A-Za-z0-9_-]{43}$/)
    expect(url.searchParams.get("code_challenge_method")).toBe("S256")
    expect(requestExternalNonce).toHaveBeenCalledTimes(1)
  })

  it("exchanges the code with its verifier and signs in with the ID token and the server nonce", async () => {
    const first = { status: "authenticated", firstSignIn: true }
    loginExternal.mockResolvedValue(first)
    renderSection()
    const url = await clickAndReachGoogle()

    await act(async () => {
      FakeChannel.emit({ type: "google-code", state: url.searchParams.get("state"), code: "4/0Ab" })
    })

    await waitFor(() => expect(loginExternal).toHaveBeenCalledWith("google", "the-id-token", "server-nonce", expect.anything()))
    // The outcome goes on whole: the server's word that it is the account's first (OI-357).
    await waitFor(() =>
      expect(complete).toHaveBeenCalledWith(first, { proof: "external", welcome: "Welcome back" })
    )
    const [path, init] = post.mock.calls[0] as [string, { body: { code: string; codeVerifier: string } }]
    expect(path).toBe("/api/v1/Auth/external/google/code")
    expect(init.body.code).toBe("4/0Ab")
    // The verifier is the one whose S256 challenge went to Google.
    const digest = await webcrypto.subtle.digest("SHA-256", new TextEncoder().encode(init.body.codeVerifier))
    const challenge = btoa(String.fromCharCode(...new Uint8Array(digest))).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "")
    expect(challenge).toBe(url.searchParams.get("code_challenge"))
    expect(popup.close).toHaveBeenCalled()
  })

  it("ignores a message for another state, a second message for the same state, and a postMessage from another origin", async () => {
    renderSection()
    const url = await clickAndReachGoogle()
    const state = url.searchParams.get("state")

    await act(async () => {
      FakeChannel.emit({ type: "google-code", state: "someone-elses-state", code: "c0" })
      window.dispatchEvent(new MessageEvent("message", {
        origin: "https://evil.example.net",
        data: { type: "google-code", state, code: "c1" },
      }))
    })
    expect(post).not.toHaveBeenCalled()

    await act(async () => {
      FakeChannel.emit({ type: "google-code", state, code: "c2" })
      FakeChannel.emit({ type: "google-code", state, code: "c3" })
    })
    await waitFor(() => expect(loginExternal).toHaveBeenCalledTimes(1))
    expect(post).toHaveBeenCalledTimes(1)
    expect((post.mock.calls[0][1] as { body: { code: string } }).body.code).toBe("c2")
  })

  it("accepts the opener's postMessage from this origin", async () => {
    renderSection()
    const url = await clickAndReachGoogle()

    await act(async () => {
      window.dispatchEvent(new MessageEvent("message", {
        origin: window.location.origin,
        data: { type: "google-code", state: url.searchParams.get("state"), code: "c-opener" },
      }))
    })

    await waitFor(() => expect(post).toHaveBeenCalledTimes(1))
  })

  it("stays silent when the person backs out at Google (access_denied)", async () => {
    renderSection()
    const url = await clickAndReachGoogle()

    await act(async () => {
      FakeChannel.emit({ type: "google-error", state: url.searchParams.get("state"), error: "access_denied" })
    })

    expect(toast.error).not.toHaveBeenCalled()
    expect(post).not.toHaveBeenCalled()
    expect(screen.getByRole("button", { name: "Continue with Google" })).toBeEnabled()
  })

  it("reports any other Google error with local copy, never Google's text", async () => {
    renderSection()
    const url = await clickAndReachGoogle()

    await act(async () => {
      FakeChannel.emit({ type: "google-error", state: url.searchParams.get("state"), error: "server_error" })
    })

    expect(toast.error).toHaveBeenCalledTimes(1)
    expect(toast.error.mock.calls[0][0]).not.toContain("server_error")
  })

  it("shows the catalog sentence when the exchange fails", async () => {
    const detail = "The sign-in with the provider could not be completed. Please try again."
    post.mockResolvedValue({ error: { status: 400, code: "ExternalAuth.CodeExchangeFailed", detail }, response: new Response("{}", { status: 400 }) })
    renderSection()
    const url = await clickAndReachGoogle()

    await act(async () => {
      FakeChannel.emit({ type: "google-code", state: url.searchParams.get("state"), code: "spent" })
    })

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(detail))
    expect(loginExternal).not.toHaveBeenCalled()
  })

  it("says the browser blocked the window when it did, and sends nothing", () => {
    open.mockImplementation(() => null)
    renderSection()

    fireEvent.click(screen.getByRole("button", { name: "Continue with Google" }))

    expect(screen.getByRole("alert")).toHaveTextContent("Your browser blocked the Google sign-in window")
    // No window, no attempt: no nonce was asked for, on load or in the click.
    expect(requestExternalNonce).not.toHaveBeenCalled()
    expect(fetchProviders).not.toHaveBeenCalled()
  })

  it("closes the popup and stops when the live answer says Google is off", async () => {
    providers.googleEnabled = false
    fetchProviders.mockResolvedValue([])
    renderSection()

    fireEvent.click(screen.getByRole("button", { name: "Continue with Google" }))

    await waitFor(() => expect(popup.close).toHaveBeenCalledTimes(1))
    expect(popup.location.replace).not.toHaveBeenCalled()
  })

  it("ends quietly when the person closes the blank window before it reaches Google", async () => {
    let resolveNonce!: (nonce: ExternalNonceResult) => void
    requestExternalNonce.mockImplementation(() => new Promise<ExternalNonceResult>((resolve) => (resolveNonce = resolve)))
    renderSection()

    fireEvent.click(screen.getByRole("button", { name: "Continue with Google" }))
    popup.closed = true
    await act(async () => resolveNonce({ nonce: "server-nonce" }))

    await waitFor(() => expect(screen.getByRole("button", { name: "Continue with Google" })).toBeEnabled())
    expect(popup.location.replace).not.toHaveBeenCalled()
    expect(toast.error).not.toHaveBeenCalled()
  })

  it("lets a second click start a new attempt and abandons the first", async () => {
    renderSection()
    const first = await clickAndReachGoogle()
    // The person closed the first popup: the button is usable again.
    popup.closed = true
    await waitFor(() => expect(screen.getByRole("button", { name: "Continue with Google" })).toBeEnabled(), { timeout: 2000 })

    popup = newPopup()
    const second = await clickAndReachGoogle()
    expect(second.searchParams.get("state")).not.toBe(first.searchParams.get("state"))
    expect(open.mock.calls[1][1]).not.toBe(open.mock.calls[0][1])

    await act(async () => {
      FakeChannel.emit({ type: "google-code", state: first.searchParams.get("state"), code: "old" })
    })
    expect(post).not.toHaveBeenCalled()
    expect(requestExternalNonce).toHaveBeenCalledTimes(2)
  })

  // REVIEW 162 F4: clicking the page sends the popup behind it; the button must bring it back.
  it("brings Google's open window forward on a second click, opens no other, and stays usable", async () => {
    renderSection()
    await clickAndReachGoogle()
    const button = screen.getByRole("button", { name: "Continue with Google" })
    expect(button).toBeEnabled()
    expect(button).toHaveAttribute("aria-busy", "false")

    fireEvent.click(button)

    expect(popup.focus).toHaveBeenCalledTimes(1)
    expect(open).toHaveBeenCalledTimes(1)
    expect(button).toBeEnabled()
  })

  it("starts a new attempt on a second click once the handle reports closed, without waiting for the poll", async () => {
    renderSection()
    const first = await clickAndReachGoogle()
    const firstPopup = popup
    // The person closed it, or Google's page cut its link to this one.
    firstPopup.closed = true
    popup = newPopup()

    const second = await clickAndReachGoogle()

    expect(firstPopup.focus).not.toHaveBeenCalled()
    expect(open).toHaveBeenCalledTimes(2)
    expect(second.searchParams.get("state")).not.toBe(first.searchParams.get("state"))
  })

  it("is disabled and busy only while the code is with the API", async () => {
    let finish!: (value: unknown) => void
    post.mockImplementation(() => new Promise((resolve) => (finish = resolve)))
    renderSection()
    const url = await clickAndReachGoogle()

    await act(async () => {
      FakeChannel.emit({ type: "google-code", state: url.searchParams.get("state"), code: "4/0Ab" })
    })

    const button = screen.getByRole("button", { name: /Continue with Google/ })
    expect(button).toBeDisabled()
    expect(button).toHaveAttribute("aria-busy", "true")
    await act(async () => finish({ data: { idToken: "the-id-token" }, response: new Response("{}") }))
    await waitFor(() => expect(screen.getByRole("button", { name: /Continue with Google/ })).toBeEnabled())
  })
})

/**
 * S10: the nonce is asked for in the click (OI-82), never sent to Google when the API cannot
 * hand one out (T-4), and a refusal that keeps coming back is explained (T-5).
 *
 * Deliberate breaks, each verified red: the nonce fetched when the page opens; the popup sent
 * to Google with no nonce when none could be had; the refusal counter dropped (every refusal a
 * toast, no advice).
 */
describe("the Google button and the server's nonce", () => {
  const refusal = { status: 400, code: "ExternalAuth.NonceRequired", detail: "The sign-in could not be verified. Please try again." }

  async function signInThrough() {
    const url = await clickAndReachGoogle()
    await act(async () => {
      FakeChannel.emit({ type: "google-code", state: url.searchParams.get("state"), code: "4/0Ab" })
    })
  }

  it("asks for the nonce in the click, once per click, never when the page opens", async () => {
    renderSection()
    expect(requestExternalNonce).not.toHaveBeenCalled()

    await clickAndReachGoogle()

    expect(requestExternalNonce).toHaveBeenCalledTimes(1)
  })

  it("closes the popup and says so when the API hands out no nonce, and Retry starts again", async () => {
    requestExternalNonce.mockResolvedValueOnce({ unavailable: true })
    renderSection()

    fireEvent.click(screen.getByRole("button", { name: "Continue with Google" }))

    const notice = await screen.findByTestId("external-nonce-unavailable")
    expect(notice).toHaveTextContent("Sign-in with Google is unavailable right now")
    expect(popup.close).toHaveBeenCalledTimes(1)
    expect(popup.location.replace).not.toHaveBeenCalled()

    popup = newPopup()
    fireEvent.click(within(notice).getByRole("button", { name: "Retry" }))

    await waitFor(() => expect(popup.location.replace).toHaveBeenCalledTimes(1))
    expect(new URL(popup.location.replace.mock.calls[0][0] as string).searchParams.get("nonce")).toBe("server-nonce")
    expect(screen.queryByTestId("external-nonce-unavailable")).not.toBeInTheDocument()
  })

  it("names the email sign-in in that notice on the sign-in page, not in capture mode (the recovery page)", async () => {
    requestExternalNonce.mockResolvedValue({ unavailable: true })
    const { unmount } = renderSection()
    fireEvent.click(screen.getByRole("button", { name: "Continue with Google" }))
    expect(await screen.findByTestId("external-nonce-unavailable")).toHaveTextContent(
      "use your email address on this page"
    )
    unmount()

    popup = newPopup()
    renderSection(undefined, () => {})
    fireEvent.click(screen.getByRole("button", { name: "Continue with Google" }))
    expect(await screen.findByTestId("external-nonce-unavailable")).not.toHaveTextContent(
      "use your email address on this page"
    )
  })

  it("aborts a replaced attempt's nonce request, so its retry cannot overwrite the new attempt's cookie", async () => {
    requestExternalNonce.mockImplementationOnce(() => new Promise<ExternalNonceResult>(() => {}))
    renderSection()

    fireEvent.click(screen.getByRole("button", { name: "Continue with Google" }))
    const first = requestExternalNonce.mock.calls[0][0]?.signal
    expect(first?.aborted).toBe(false)
    popup.closed = true
    popup = newPopup()
    await clickAndReachGoogle()

    expect(first?.aborted).toBe(true)
    expect(requestExternalNonce.mock.calls[1][0]?.signal?.aborted).toBe(false)
  })

  it("counts a pending-deletion answer as an accepted nonce: the next refusal starts over", async () => {
    loginExternal
      .mockRejectedValueOnce(refusal)
      .mockRejectedValueOnce({ status: 403, code: "User.AccountPendingDeletion", detail: "Scheduled for deletion." })
    renderSection("/account-recovery")

    await signInThrough()
    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(refusal.detail))
    popup.closed = true
    popup = newPopup()
    await signInThrough()
    await waitFor(() => expect(loginExternal).toHaveBeenCalledTimes(2))

    // The recovery page's refusal would be the first again, and get the toast, not the advice.
    await waitFor(() => expect(recordNonceRefusal()).toBe(1))
  })

  it("answers a first refusal with the server's sentence, a second with the cookie advice, and a success clears it", async () => {
    loginExternal.mockRejectedValueOnce(refusal).mockRejectedValueOnce(refusal)
    renderSection()

    await signInThrough()
    await waitFor(() => expect(toast.error).toHaveBeenCalledWith(refusal.detail))
    expect(screen.queryByTestId("external-nonce-cookie-blocked")).not.toBeInTheDocument()

    popup.closed = true
    popup = newPopup()
    await signInThrough()
    const advice = await screen.findByTestId("external-nonce-cookie-blocked")
    expect(advice).toHaveTextContent("this browser is not keeping this site's sign-in cookie")
    expect(toast.error, "the advice replaces a second identical toast").toHaveBeenCalledTimes(1)

    popup.closed = true
    popup = newPopup()
    await signInThrough()
    await waitFor(() => expect(toast.success).toHaveBeenCalled())
    expect(screen.queryByTestId("external-nonce-cookie-blocked")).not.toBeInTheDocument()
  })

  it("starts the count over on an answer from past the nonce check: refusal, unverified email, refusal is no advice", async () => {
    const unverified = { status: 400, code: "ExternalAuth.EmailNotVerified", detail: "Verify your email with the provider." }
    loginExternal
      .mockRejectedValueOnce(refusal)
      .mockRejectedValueOnce(unverified)
      .mockRejectedValueOnce(refusal)
    renderSection()

    for (const expected of [refusal.detail, unverified.detail, refusal.detail]) {
      await signInThrough()
      await waitFor(() => expect(toast.error).toHaveBeenLastCalledWith(expected))
      popup.closed = true
      popup = newPopup()
    }

    expect(toast.error).toHaveBeenCalledTimes(3)
    expect(screen.queryByTestId("external-nonce-cookie-blocked")).not.toBeInTheDocument()
  })

  it.each([
    ["the rate limiter's 429", { status: 429, code: "Http.RateLimited", detail: "Too many requests." }],
    ["a provider the server does not offer", { status: 400, code: "ExternalAuth.ProviderNotSupported", detail: "Not offered." }],
    ["a network failure", new TypeError("Failed to fetch")],
  ])("keeps the count through %s, which says nothing about the cookie", async (_name, between) => {
    loginExternal
      .mockRejectedValueOnce(refusal)
      .mockRejectedValueOnce(between)
      .mockRejectedValueOnce(refusal)
    renderSection()

    for (let i = 0; i < 3; i++) {
      await signInThrough()
      await waitFor(() => expect(loginExternal).toHaveBeenCalledTimes(i + 1))
      popup.closed = true
      popup = newPopup()
    }

    expect(await screen.findByTestId("external-nonce-cookie-blocked")).toBeInTheDocument()
  })
})

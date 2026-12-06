import { QueryClient, QueryClientProvider } from "@tanstack/react-query"
import { cleanup, render, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { MemoryRouter, Route, Routes, useLocation } from "react-router-dom"
import { toast } from "sonner"
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from "vitest"

import i18n, { applyLanguage } from "@authsystem/i18n"
import { loadPublishedErrorCodes } from "@authsystem/api/published-codes"

/**
 * OI-293 P5 (C9): the consent page. An application that acts for its users in other
 * applications sent the person here through authorize, with the stored request's handle. The
 * page names the program by its address and the applications it would act in, says it acts with
 * all the person's permissions, and asks. Allow posts the request (nothing else) and resumes it;
 * No resumes it with the refusal and posts nothing. A 401 signs in again for the same request.
 * The API is answered at the typed client; the layout is the real one.
 */

const { get, post, assign } = vi.hoisted(() => ({
  get: vi.fn(),
  post: vi.fn(),
  assign: vi.fn(),
}))

vi.mock("@authsystem/api/client", () => ({
  api: {
    GET: (...args: unknown[]) => get(...args),
    POST: (...args: unknown[]) => post(...args),
  },
}))
vi.mock("@authsystem/ui/branding", () => ({
  useBranding: () => ({ name: "AuthSystem", logoUrl: null, isPending: false, staySignedInOffered: true }),
  BrandingLogo: () => null,
  useSignInOptions: () => null,
  useApplicationTheme: () => undefined,
}))
vi.mock("@authsystem/ui/common/language-toggle", () => ({
  LanguageToggle: () => null,
}))
vi.mock("@authsystem/ui/common/theme-toggle", () => ({
  ThemeToggle: () => null,
}))

import { API_BASE_URL } from "@authsystem/api/env"

import webConfig from "../../public/web.config?raw"
import { DelegationConsentPage } from "./delegation-consent"

const HANDLE = "0123456789abcdef".repeat(4)
const QUERY = `?client_id=MCP&auth_request=${HANDLE}`
const RESUME = `${API_BASE_URL}/api/v1/auth/authorize/resume?client_id=MCP&auth_request=${HANDLE}`
const STATE = {
  programOrigin: "https://chat.example.com",
  applicationName: "Assistant",
  email: "jane@one.example",
  applications: [
    { code: "CRM", name: "Customers" },
    { code: "DOCS", name: "Documents" },
  ],
}

function ok<T>(data: T, status = 200) {
  return Promise.resolve({ data, response: new Response(null, { status }) })
}

/** A refusal as the client's middleware hands it on: the problem body with its status. */
function refused(status: number, code: string) {
  return Promise.resolve({
    error: { status, code, detail: "Something went wrong." },
    response: new Response(null, { status }),
  })
}

function answerState(state: unknown) {
  get.mockImplementation((path: string) =>
    path === "/api/v1/Auth/delegation-consent" ? state : new Promise(() => {})
  )
}

function Elsewhere() {
  const location = useLocation()
  return <div data-testid="elsewhere">{`${location.pathname}${location.search}`}</div>
}

function renderPage(search = QUERY) {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  })
  return render(
    <QueryClientProvider client={client}>
      <MemoryRouter initialEntries={[{ pathname: "/delegation-consent", search }]}>
        <Routes>
          <Route path="/delegation-consent" element={<DelegationConsentPage />} />
          <Route path="*" element={<Elsewhere />} />
        </Routes>
      </MemoryRouter>
    </QueryClientProvider>
  )
}

beforeAll(async () => {
  await loadPublishedErrorCodes()
})

beforeEach(async () => {
  await i18n.changeLanguage("en")
  vi.stubGlobal("location", {
    href: "https://accounts.example.com/delegation-consent",
    origin: "https://accounts.example.com",
    assign,
    replace: vi.fn(),
    reload: vi.fn(),
  })
  answerState(ok(STATE))
  post.mockImplementation(() => ok(undefined, 204))
})

afterEach(() => {
  cleanup()
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
  vi.clearAllMocks()
})

describe("the consent page", () => {
  it("names the program by its address, the application, the account and where it would act", async () => {
    renderPage()

    expect(
      await screen.findByRole("heading", { level: 1, name: "Allow delegated access?" })
    ).toBeInTheDocument()
    const origin = await screen.findByTestId("program-origin")
    expect(origin).toHaveTextContent("https://chat.example.com")
    // Isolated, never forced: a forced direction is the defect, and the isolation keeps an
    // address that ends in a neutral whole in a right-to-left page.
    expect(origin).not.toHaveAttribute("dir")
    expect(origin.querySelector("bdi")).toHaveTextContent("https://chat.example.com")
    expect(origin.querySelector("bdi")).not.toHaveAttribute("dir")
    expect(screen.getByText(/The program at this address asks for it, through Assistant:/)).toBeInTheDocument()
    expect(screen.getByText(/with all your permissions, in other applications/)).toBeInTheDocument()
    expect(screen.getByText("Signed in as jane@one.example")).toBeInTheDocument()
    expect(
      screen.getByText("If you allow it, it acts in your name, with all your permissions, in these applications:")
    ).toBeInTheDocument()
    expect(screen.getAllByRole("listitem").map((item) => item.textContent)).toEqual([
      "Customers",
      "Documents",
    ])
    expect(
      screen.getByText("Applications opened to it later are included without asking you again.")
    ).toBeInTheDocument()
    expect(
      screen.getByText("It should ask you before each change or deletion it makes; this server does not check that it does.")
    ).toBeInTheDocument()
    expect(get).toHaveBeenCalledWith("/api/v1/Auth/delegation-consent", {
      params: { query: { clientId: "MCP", authRequest: HANDLE } },
    })
    expect(post).not.toHaveBeenCalled()
  })

  it("says so when no application is open to the program for this person", async () => {
    answerState(ok({ ...STATE, applications: [] }))
    renderPage()

    expect(await screen.findByText("No application is open to it for you yet.")).toBeInTheDocument()
    expect(screen.queryAllByRole("listitem")).toHaveLength(0)
    // Applications opened later are included: the person learns, list or not, that the program
    // acts with all their permissions (review of PR 196, finding 2).
    expect(screen.getByText(/acts in your name, with all your permissions, in other applications/)).toBeInTheDocument()
  })

  it("Allow posts the request alone, then resumes it", async () => {
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole("button", { name: "Allow" }))

    await waitFor(() => expect(assign).toHaveBeenCalledWith(RESUME))
    expect(post).toHaveBeenCalledTimes(1)
    expect(post).toHaveBeenCalledWith("/api/v1/Auth/delegation-consent", {
      body: { clientId: "MCP", authRequest: HANDLE },
    })
  })

  it("Allow clicked twice posts once", async () => {
    post.mockImplementation(() => new Promise(() => {}))
    const user = userEvent.setup()
    renderPage()

    const allow = await screen.findByRole("button", { name: "Allow" })
    await user.dblClick(allow)

    expect(post).toHaveBeenCalledTimes(1)
  })

  it("No resumes the request with the refusal and posts nothing", async () => {
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole("button", { name: "Don't allow" }))

    expect(assign).toHaveBeenCalledTimes(1)
    const target = new URL(assign.mock.calls[0]?.[0] as string)
    expect(`${target.origin}${target.pathname}`).toBe(`${API_BASE_URL}/api/v1/auth/authorize/resume`)
    expect(target.searchParams.get("deny_consent")).toBe("true")
    expect(target.searchParams.get("auth_request")).toBe(HANDLE)
    expect(target.searchParams.get("client_id")).toBe("MCP")
    expect(post).not.toHaveBeenCalled()
  })

  it("a 401 on the state signs in again for the same request", async () => {
    answerState(refused(401, "Http.Unauthenticated"))
    renderPage()

    expect(await screen.findByTestId("elsewhere")).toHaveTextContent(`/login${QUERY}`)
    expect(post).not.toHaveBeenCalled()
  })

  it("a 401 on Allow signs in again for the same request", async () => {
    post.mockImplementation(() => refused(401, "Http.Unauthenticated"))
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole("button", { name: "Allow" }))

    expect(await screen.findByTestId("elsewhere")).toHaveTextContent(`/login${QUERY}`)
    expect(assign).not.toHaveBeenCalled()
  })

  it("a failure of Allow says so, and the person can answer again", async () => {
    post.mockImplementation(() => refused(500, "Http.Unexpected"))
    const toastError = vi.spyOn(toast, "error")
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole("button", { name: "Allow" }))

    await waitFor(() => expect(toastError).toHaveBeenCalledTimes(1))
    expect(assign).not.toHaveBeenCalled()
    expect(screen.getByRole("button", { name: "Allow" })).toBeEnabled()
  })

  it("a broken state keeps the way back to the program", async () => {
    answerState(refused(500, "Http.Unexpected"))
    renderPage()

    expect(await screen.findByRole("button", { name: "Don't allow" })).toBeEnabled()
    expect(screen.queryByRole("button", { name: "Allow" })).toBeNull()
  })

  it("after a passing failure, Retry asks again and the page then shows the program", async () => {
    // REVIEW 196 F6: no reload by hand.
    let calls = 0
    get.mockImplementation((path: string) => {
      if (path !== "/api/v1/Auth/delegation-consent") return new Promise(() => {})
      calls += 1
      return calls === 1 ? refused(500, "Http.Unexpected") : ok(STATE)
    })
    const user = userEvent.setup()
    renderPage()

    await user.click(await screen.findByRole("button", { name: "Retry" }))

    expect(await screen.findByTestId("program-origin")).toHaveTextContent("https://chat.example.com")
    expect(calls).toBe(2)
    expect(screen.getByRole("button", { name: "Allow" })).toBeEnabled()
  })

  it.each([
    ["no request at all", ""],
    ["a legacy authorize address", `?returnTo=${encodeURIComponent(`${API_BASE_URL}/api/v1/auth/authorize?client_id=MCP`)}`],
    ["a malformed handle", "?client_id=MCP&auth_request=abc"],
  ])("with %s, asks nothing and points at the account", async (_name, search) => {
    renderPage(search)

    expect(await screen.findByText("No program is waiting for your answer.")).toBeInTheDocument()
    expect(screen.getByRole("link", { name: "Go to my account" })).toHaveAttribute("href", "/")
    expect(get).not.toHaveBeenCalledWith("/api/v1/Auth/delegation-consent", expect.anything())
  })

  it("reads in Arabic, the address left as it is", async () => {
    // Through the one switch that fetches the bundle first.
    await applyLanguage("ar")
    renderPage()

    // The intro and the list sentence both say it.
    expect(await screen.findAllByText(/بكل صلاحياتك/)).toHaveLength(2)
    expect(screen.getByTestId("program-origin")).toHaveTextContent("https://chat.example.com")
    expect(screen.getByTestId("program-origin")).not.toHaveAttribute("dir")
  })

  it("is never framed: no frame policy of its own on the accounts site", () => {
    // Every page without a <location> of its own inherits X-Frame-Options DENY and
    // frame-ancestors 'none' (the answer must stay bound to the request it was shown for).
    expect(webConfig).toContain('<add name="X-Frame-Options" value="DENY" />')
    expect(webConfig).toMatch(/frame-ancestors 'none'" \/>/)
    expect(webConfig).not.toMatch(/<location path="delegation-consent/)
    expect(webConfig).toMatch(/<location path="/)
  })
})

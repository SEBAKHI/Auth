import { act, cleanup, render, screen, waitFor } from "@testing-library/react"
import {
  RouterProvider,
  createBrowserRouter,
  createMemoryRouter,
} from "react-router-dom"
import { afterEach, beforeEach, describe, expect, it } from "vitest"

import { useLinkToken } from "./use-link-token"

/**
 * OI-330: the page that an emailed link opens reads the token and takes it out of
 * its address at once. The router is the browser's own (jsdom's history), because
 * the address the page's scripts can read is `window.location`, not the router's
 * idea of it. Deliberate break, verified red: the hook without its navigation.
 */
function Page() {
  return <span data-testid="token">{useLinkToken() || "none"}</span>
}

const PATHS = ["/accept-invitation", "/reset-password"]

function open(address: string) {
  window.history.pushState(null, "", address)
  return load()
}

/** The document as a browser loads it: a new router over the address and the entry's state. */
function load() {
  const router = createBrowserRouter([{ path: "*", element: <Page /> }])
  render(<RouterProvider router={router} />)
  return router
}

const shown = () => screen.getByTestId("token").textContent

beforeEach(() => window.history.pushState(null, "", "/"))
afterEach(cleanup)

describe.each(PATHS)("a link to %s", (path) => {
  it.each([
    ["after the hash", "#token=a%2Bb-1"],
    ["in the query, as the links already in mailboxes", "?token=a%2Bb-1"],
  ])("with its token %s: read, and out of the address", async (_form, rest) => {
    open(`${path}${rest}`)

    expect(shown()).toBe("a+b-1")
    await waitFor(() => expect(window.location.href).not.toContain("token"))
    expect(window.location.pathname).toBe(path)
    expect(shown()).toBe("a+b-1")
  })

  it("keeps the token after a refresh", async () => {
    const first = open(`${path}#token=one`)
    await waitFor(() => expect(window.location.hash).toBe(""))

    cleanup()
    first.dispose()
    load()

    expect(shown()).toBe("one")
    expect(window.location.href).not.toContain("one")
  })

  it("gives nothing for an address without one", () => {
    open(path)

    expect(shown()).toBe("none")
  })
})

describe("a second link in the same tab", () => {
  it("takes the place of the first, and Back finds the first again", async () => {
    // The two addresses differ only after the hash: the page is not loaded again.
    const router = createMemoryRouter([{ path: "*", element: <Page /> }], {
      initialEntries: ["/accept-invitation#token=one"],
    })
    render(<RouterProvider router={router} />)
    await waitFor(() => expect(router.state.location.hash).toBe(""))
    expect(shown()).toBe("one")

    await act(() => router.navigate("/accept-invitation#token=two"))

    await waitFor(() => expect(router.state.location.hash).toBe(""))
    expect(shown()).toBe("two")

    await act(() => router.navigate(-1))
    await waitFor(() => expect(shown()).toBe("one"))
    expect(router.state.location.hash).toBe("")
  })
})

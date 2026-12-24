import { render, waitFor } from "@testing-library/react"
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

import {
  detectAvailableAppUpdate,
  moduleEntryFromHtml,
  reloadWithCacheBust,
} from "./app-version"
import { AppVersionMonitor } from "./app-version-monitor"

const ORIGIN = "http://localhost:3000"
const CURRENT_ENTRY = `${ORIGIN}/assets/index-old.js`
const LATEST_ENTRY = `${ORIGIN}/assets/index-new.js`

function response(
  body: string | null,
  contentType: string,
  status = 200
): Response {
  return new Response(body, {
    status,
    headers: { "content-type": contentType },
  })
}

describe("application version detection", () => {
  it("extracts and normalizes the fingerprinted module entry", () => {
    expect(
      moduleEntryFromHtml(
        '<script type="module" src="/assets/index-new.js"></script>',
        ORIGIN
      )
    ).toBe(LATEST_ENTRY)
  })

  it("reports a new entry only after its JavaScript asset is available", async () => {
    const fetcher = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(
        response(
          '<script type="module" src="/assets/index-new.js"></script>',
          "text/html"
        )
      )
      .mockResolvedValueOnce(response(null, "application/javascript"))

    await expect(
      detectAvailableAppUpdate(CURRENT_ENTRY, ORIGIN, fetcher)
    ).resolves.toBe(LATEST_ENTRY)
    expect(fetcher).toHaveBeenLastCalledWith(
      LATEST_ENTRY,
      expect.objectContaining({ method: "HEAD", cache: "no-store" })
    )
  })

  it("keeps the current app running when the new asset is unavailable", async () => {
    const fetcher = vi
      .fn<typeof fetch>()
      .mockResolvedValueOnce(
        response(
          '<script type="module" src="/assets/index-new.js"></script>',
          "text/html"
        )
      )
      .mockResolvedValueOnce(response(null, "text/html", 404))

    await expect(
      detectAvailableAppUpdate(CURRENT_ENTRY, ORIGIN, fetcher)
    ).resolves.toBeNull()
  })
})

describe("the app's own reload", () => {
  const opened = window.location.href

  afterEach(() => {
    vi.unstubAllGlobals()
    window.history.replaceState(null, "", opened)
  })

  it("loads the page again in the same history entry, with the entry's state", () => {
    const state = { usr: { linkToken: "a-b_1" }, key: "k1" }
    window.history.replaceState(state, "", "/accept-invitation?lang=ar#part")
    const entries = window.history.length
    const atReload: unknown[] = []
    const reload = vi.fn(() =>
      atReload.push(document.URL, window.history.state)
    )
    vi.stubGlobal("location", { href: document.URL, reload })

    reloadWithCacheBust()

    expect(reload).toHaveBeenCalledOnce()
    const [address, kept] = atReload
    expect(address).toMatch(
      /\/accept-invitation\?lang=ar&__app_update=\d+#part$/
    )
    expect(kept).toEqual(state)
    expect(window.history.length).toBe(entries)
  })
})

describe("AppVersionMonitor", () => {
  beforeEach(() => {
    document.head.innerHTML =
      '<script type="module" src="/assets/index-old.js"></script>'
    try {
      window.sessionStorage.clear()
    } catch {
      // The test runtime may disable storage.
    }
  })

  afterEach(() => {
    vi.unstubAllGlobals()
    document.head.innerHTML = ""
  })

  it("requests an automatic reload when a ready deployment is detected", async () => {
    const reload = vi.fn()
    vi.stubGlobal(
      "fetch",
      vi
        .fn<typeof fetch>()
        .mockResolvedValueOnce(
          response(
            '<script type="module" src="/assets/index-new.js"></script>',
            "text/html"
          )
        )
        .mockResolvedValueOnce(response(null, "application/javascript"))
    )

    render(<AppVersionMonitor reload={reload} />)

    await waitFor(() => expect(reload).toHaveBeenCalledOnce())
  })
})

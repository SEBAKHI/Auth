import { afterEach, describe, expect, it, vi } from "vitest"

import { API_BASE_URL } from "@authsystem/api/env"

import { fetchApplicationBranding } from "./embed-api"

/**
 * The application's public branding, read by the bar's frames (OI-324): anonymous like the
 * platform's, the code one encoded path segment, and 404 the only "no appearance".
 *
 * Deliberate break: send it with credentials "include" (the first case turns red).
 */
describe("fetchApplicationBranding", () => {
  afterEach(() => vi.unstubAllGlobals())

  function answer(status: number, body: unknown = {}) {
    const fetchMock = vi.fn<(url: string, init?: RequestInit) => Promise<Response>>(
      async () => new Response(JSON.stringify(body), { status, headers: { "content-type": "application/json" } })
    )
    vi.stubGlobal("fetch", fetchMock)
    return fetchMock
  }

  it("reads it without a cookie, at the application's own address", async () => {
    const fetchMock = answer(200, { name: "Crm", theme: { radius: "none" } })
    const branding = await fetchApplicationBranding("crm.app_2-x")
    expect(branding?.theme?.radius).toBe("none")
    expect(fetchMock).toHaveBeenCalledTimes(1)
    const [url, init] = fetchMock.mock.calls[0]
    expect(url).toBe(`${API_BASE_URL}/api/v1/applications/crm.app_2-x/public-branding`)
    expect(init?.credentials).toBe("omit")
  })

  it("encodes the code as one path segment", async () => {
    const fetchMock = answer(200, { name: "Crm" })
    await fetchApplicationBranding("a b/c")
    expect(fetchMock.mock.calls[0][0]).toBe(`${API_BASE_URL}/api/v1/applications/a%20b%2Fc/public-branding`)
  })

  it("answers null for an application IAM does not know or has switched off (404)", async () => {
    answer(404, { code: "Application.NotFound" })
    await expect(fetchApplicationBranding("nobody")).resolves.toBeNull()
  })

  it("throws on any other failure, so a refusal is never read as no appearance", async () => {
    answer(429, { code: "Http.TooManyRequests" })
    await expect(fetchApplicationBranding("crm")).rejects.toThrow("application branding 429")
  })
})

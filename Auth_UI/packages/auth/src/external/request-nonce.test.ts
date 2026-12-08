import { afterEach, beforeEach, describe, expect, it, vi } from "vitest"

const { post } = vi.hoisted(() => ({ post: vi.fn() }))
vi.mock("@authsystem/api/client", () => ({
  api: { POST: (...args: unknown[]) => post(...args) },
}))

import { NONCE_RETRY_DELAY_MS, requestExternalNonce } from "./request-nonce"

/**
 * S10 T-4: the server always requires its own nonce, so a browser-made value would only send
 * the person through the provider's account chooser to be refused. On failure the call is
 * retried once after about a second, then reported as unavailable; it never invents a value.
 *
 * Deliberate break, verified red: the former silent catch that returned `crypto.randomUUID()`.
 */
describe("requestExternalNonce", () => {
  const randomUUID = vi.spyOn(crypto, "randomUUID")

  beforeEach(() => {
    vi.useFakeTimers()
    post.mockReset()
    randomUUID.mockClear()
  })

  afterEach(() => {
    vi.useRealTimers()
  })

  async function settle<T>(promise: Promise<T>): Promise<T> {
    await vi.advanceTimersByTimeAsync(NONCE_RETRY_DELAY_MS)
    return promise
  }

  it("returns the server's nonce on the first answer", async () => {
    post.mockResolvedValueOnce({ data: { nonce: "server-nonce" } })

    await expect(requestExternalNonce()).resolves.toEqual({
      nonce: "server-nonce",
    })
    expect(post).toHaveBeenCalledTimes(1)
    expect(post).toHaveBeenCalledWith("/api/v1/Auth/external-nonce", {})
  })

  it("requestExternalNonce_429Twice_ReportsUnavailable, never a browser-made value", async () => {
    post.mockResolvedValue({
      error: { status: 429 },
      response: new Response(null, { status: 429 }),
    })

    const result = await settle(requestExternalNonce())

    expect(result).toEqual({ unavailable: true })
    expect(post).toHaveBeenCalledTimes(2)
    expect(randomUUID).not.toHaveBeenCalled()
  })

  it("reports unavailable when the network fails twice", async () => {
    post.mockRejectedValue(new TypeError("Failed to fetch"))

    await expect(settle(requestExternalNonce())).resolves.toEqual({
      unavailable: true,
    })
    expect(post).toHaveBeenCalledTimes(2)
  })

  it("asks once and answers unavailable when the retry is off (Apple's window must open in the click)", async () => {
    post.mockResolvedValue({
      error: { status: 503 },
      response: new Response(null, { status: 503 }),
    })

    await expect(requestExternalNonce({ retry: false })).resolves.toEqual({
      unavailable: true,
    })
    expect(post).toHaveBeenCalledTimes(1)
  })

  it("sends no retry for an attempt abandoned during the wait, so no late cookie replaces its successor's", async () => {
    post.mockRejectedValue(new TypeError("Failed to fetch"))
    const controller = new AbortController()

    const pending = requestExternalNonce({ signal: controller.signal })
    await vi.advanceTimersByTimeAsync(0)
    controller.abort()
    await vi.advanceTimersByTimeAsync(NONCE_RETRY_DELAY_MS)

    await expect(pending).resolves.toEqual({ unavailable: true })
    expect(post).toHaveBeenCalledTimes(1)
  })

  it("cancels the request in flight when the attempt is replaced, and asks no more", async () => {
    post.mockImplementation(
      (_path: string, init: { signal?: AbortSignal }) =>
        new Promise((_resolve, reject) => {
          init.signal?.addEventListener("abort", () =>
            reject(new DOMException("Aborted", "AbortError"))
          )
        })
    )
    const controller = new AbortController()

    const pending = requestExternalNonce({ signal: controller.signal })
    await vi.advanceTimersByTimeAsync(0)
    expect(post).toHaveBeenCalledWith("/api/v1/Auth/external-nonce", {
      signal: controller.signal,
    })
    controller.abort()
    await vi.advanceTimersByTimeAsync(NONCE_RETRY_DELAY_MS)

    await expect(pending).resolves.toEqual({ unavailable: true })
    expect(post).toHaveBeenCalledTimes(1)
  })

  it("returns the nonce when the retry succeeds after one failure, waiting about a second", async () => {
    post
      .mockRejectedValueOnce(new TypeError("Failed to fetch"))
      .mockResolvedValueOnce({ data: { nonce: "second-try" } })

    const pending = requestExternalNonce()
    await vi.advanceTimersByTimeAsync(NONCE_RETRY_DELAY_MS - 1)
    expect(post, "the retry waits").toHaveBeenCalledTimes(1)
    await vi.advanceTimersByTimeAsync(1)

    await expect(pending).resolves.toEqual({ nonce: "second-try" })
    expect(post).toHaveBeenCalledTimes(2)
  })
})

import { api } from "@authsystem/api/client"

/** The server's answer: the nonce, or the fact that none could be obtained. */
export type ExternalNonceResult = { nonce: string } | { unavailable: true }

/** How long the one retry waits: past a brief network drop, short of a person giving up. */
export const NONCE_RETRY_DELAY_MS = 1000

export interface ExternalNonceRequest {
  /**
   * Ask once more after a failure (the default). Off where the provider's own window must
   * open within the click's user gesture (Apple): a second ask would wait past it, and the
   * notice's Retry button is a fresh click.
   */
  retry?: boolean
  /**
   * Aborted when the attempt this nonce is for was replaced or abandoned. The request in
   * flight is cancelled and no retry is sent: each answer sets the cookie, and a late one
   * would overwrite the cookie of the attempt that replaced it, which the server would then
   * refuse. A request cancelled before its answer arrives sets no cookie.
   */
  signal?: AbortSignal
}

/**
 * Asks the server for a sign-in nonce and returns the plain value.
 *
 * The server keeps the matching half in an HttpOnly cookie, so presenting this
 * value at sign-in shows the token was minted for THIS browser. A value the
 * browser makes up proves nothing: the same request carries both the token and
 * the value it is checked against, so whoever holds a stolen token simply reads
 * the nonce out of it and sends the pair.
 *
 * The server always requires its own nonce, so there is no local fallback: a
 * made-up value would only send the person through the provider's account
 * chooser to be refused afterwards. On any failure (a refusal such as 429, a
 * server error, no network) it asks once more after about a second, then
 * answers `unavailable`, and the button says so instead of opening the provider.
 */
export async function requestExternalNonce({
  retry = true,
  signal,
}: ExternalNonceRequest = {}): Promise<ExternalNonceResult> {
  const attempts = retry ? 2 : 1
  for (let attempt = 0; attempt < attempts; attempt++) {
    if (attempt > 0) {
      await new Promise((resolve) => setTimeout(resolve, NONCE_RETRY_DELAY_MS))
      if (signal?.aborted) break
    }
    try {
      const { data } = await api.POST("/api/v1/Auth/external-nonce", { signal })
      if (data?.nonce) return { nonce: data.nonce }
    } catch {
      // A transport failure is a failure like any other: asked once more, then reported.
    }
    if (signal?.aborted) break
  }

  return { unavailable: true }
}

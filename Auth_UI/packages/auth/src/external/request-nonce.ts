import { api } from "@authsystem/api/client"

/** The server's answer: the nonce, or the fact that none could be obtained. */
export type ExternalNonceResult = { nonce: string } | { unavailable: true }

/** How long the one retry waits: past a brief network drop, short of a person giving up. */
export const NONCE_RETRY_DELAY_MS = 1000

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
export async function requestExternalNonce(): Promise<ExternalNonceResult> {
  for (let attempt = 0; attempt < 2; attempt++) {
    if (attempt > 0) {
      await new Promise((resolve) => setTimeout(resolve, NONCE_RETRY_DELAY_MS))
    }
    try {
      const { data } = await api.POST("/api/v1/Auth/external-nonce", {})
      if (data?.nonce) return { nonce: data.nonce }
    } catch {
      // A transport failure is a failure like any other: asked once more, then reported.
    }
  }

  return { unavailable: true }
}

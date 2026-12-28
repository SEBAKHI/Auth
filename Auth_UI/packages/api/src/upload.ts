import {
  ensureFreshAccessToken,
  failureOf,
  sharedRefresh,
} from "@authsystem/api/client"
import { prepareImageForUpload } from "@authsystem/api/image-downscale"
import { emitSessionExpired } from "@authsystem/api/tab-sync"
import {
  currentGeneration,
  hasSession,
  noteTokenAccepted,
} from "@authsystem/api/token-store"
import { API_BASE_URL } from "@authsystem/api/env"
import { readProblem } from "@authsystem/api/errors"
import i18n from "@authsystem/i18n"

/** The token to send, or null without a session. Throws when no refresh is available for one. */
async function accessTokenToSend(): Promise<string | null> {
  const token = await ensureFreshAccessToken()
  if (token instanceof Response) throw await readProblem(token)
  return token
}

/**
 * Uploads an image to the generic image endpoint and returns its storage key +
 * composed URL. Uses a raw multipart request (so the browser sets the boundary)
 * with the current bearer token. Because this bypasses the openapi-fetch
 * middleware, it must mirror its handling itself: refresh a stale token before
 * sending, force one refresh and retry once if the server still refuses the
 * token it carried (revoked, or its signing key withdrawn: S12), fail with the
 * refresh's own failure when none is available, and throw every failure as the
 * same problem the middleware would ({@link readProblem}), so
 * `getErrorMessage` shows the API's sentence (Image.FileTooLarge,
 * Image.QuotaExceeded) rather than generic copy.
 */
export async function uploadImage(
  file: File,
  options: {
    /**
     * What the image is for. `Panel`: an image inserted into a sign-in page design,
     * which fills half a large screen, so the server keeps up to
     * ImageStorage:PanelMaxEdgePx instead of the smaller limit of every other upload.
     */
    purpose?: "Panel"
  } = {}
): Promise<{ key: string; url: string }> {
  // Shrink in the browser first: the server keeps 1024 px at most and refuses
  // anything over its byte and megapixel limits, so a phone photo sent as-is
  // was rejected for exceeding what the server was about to discard anyway.
  // This is the single upload path, so every surface gets it. The original is
  // sent unchanged whenever shrinking is impossible or would not save bytes.
  const prepared = await prepareImageForUpload(file)

  const body = new FormData()
  body.append("file", prepared, prepared.name)

  const send = (token: string | null) =>
    fetch(`${API_BASE_URL}/api/v1/Images${options.purpose ? `?purpose=${options.purpose}` : ""}`, {
      method: "POST",
      headers: {
        ...(token ? { Authorization: `Bearer ${token}` } : {}),
        "Accept-Language": i18n.language,
      },
      body,
    })

  let presented = await accessTokenToSend()
  const generation = currentGeneration()
  let res = await send(presented)

  // Retry only when we actually presented a token. A 401 on a request that
  // carried none is a foregone conclusion, and refreshing here would spend the
  // same dead refresh token a second time — which the server reports as reuse
  // and answers by revoking every session the account has.
  if (res.status === 401 && presented && hasSession()) {
    const result = await sharedRefresh({ rejected: presented, generation })
    if (result.status === "unavailable")
      throw await readProblem(failureOf(result))
    if (result.status === "fresh") {
      presented = await accessTokenToSend()
      res = await send(presented)
    } else if (!hasSession()) {
      emitSessionExpired()
    }
  }

  if (!res.ok) throw await readProblem(res)
  if (presented) noteTokenAccepted(presented)

  return (await res.json()) as { key: string; url: string }
}

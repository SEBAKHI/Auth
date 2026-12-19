/**
 * The API Gateway's proof of the client address it forwards (OI-332), for the development probes: the API
 * believes X-Forwarded-For only with this proof, so a probe that needs a request counted on another address
 * signs it as the gateway would. The wire format is ForwardedForProof's
 * (Auth/Auth.Shared/Http/ForwardedForProof.cs): HMAC-SHA256 of "oi-332:xff:" followed by the header value,
 * under the UTF-8 bytes of the key text, written as base64url without padding.
 *
 * The key is the development API's Gateway:ForwardingKey, from PROBE_FORWARDING_KEY. Never print it, and
 * never point a probe that carries it anywhere but this machine.
 */
import { createHmac } from "node:crypto"

/** The header the proof travels in. */
export const PROOF_HEADER = "X-Gateway-Forwarded-For-Proof"

/** The proof of `forwardedFor` under `key`. */
export function proofOf(key, forwardedFor) {
  return createHmac("sha256", Buffer.from(key, "utf8"))
    .update(`oi-332:xff:${forwardedFor}`, "utf8")
    .digest("base64url")
}

/**
 * The headers that make the API count a request on `forwardedFor`, as the gateway sends them; null without a
 * key, since without the proof the API counts the request on its connection's address.
 */
export function forwardedAs(forwardedFor, key = process.env.PROBE_FORWARDING_KEY) {
  if (!key) return null
  return { "X-Forwarded-For": forwardedFor, [PROOF_HEADER]: proofOf(key, forwardedFor) }
}

/** Why a probe cannot present another address, for its setup error. */
export const MISSING_KEY =
  "set PROBE_FORWARDING_KEY to the development API's Gateway:ForwardingKey: since OI-332 the API counts a " +
  "request on another address only with the gateway's proof"

// node --test Tools/probes/forwarded-for-proof.test.mjs
//
// The probes' proof of a forwarded address (OI-332 PR 2) is the gateway's: the vector below is what
// ForwardedForProof.Sign returns for it, pinned in the C# suite too (ClientAddressResolverTests), so a change
// of the wire format on either side is red. Deliberate breaks, seen red: the purpose prefix dropped; the
// key's decoded bytes used in place of its text; padded base64.
import assert from "node:assert/strict"
import { describe, it } from "node:test"

import { forwardedAs, MISSING_KEY, PROOF_HEADER, proofOf } from "./forwarded-for-proof.mjs"

// A test key (the bytes 0 to 31), not a secret, and an address from the documentation range.
const KEY = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8="
const ADDRESS = "198.51.100.20"
const PROOF = "2tdLlrE_y80DaEpgTdbHg3r46hukIdD3Xiv7Id95g6Y"

describe("the probes' forwarded-for proof", () => {
  it("is the gateway's proof, byte for byte", () => {
    assert.equal(proofOf(KEY, ADDRESS), PROOF)
  })

  it("sends the address with its proof, under the gateway's header name", () => {
    assert.deepEqual(forwardedAs(ADDRESS, KEY), { "X-Forwarded-For": ADDRESS, [PROOF_HEADER]: PROOF })
    assert.equal(PROOF_HEADER, "X-Gateway-Forwarded-For-Proof")
  })

  it("sends nothing without a key, and says why", () => {
    assert.equal(forwardedAs(ADDRESS, ""), null)
    assert.equal(forwardedAs(ADDRESS, null), null)
    assert.match(MISSING_KEY, /PROBE_FORWARDING_KEY/)
  })
})

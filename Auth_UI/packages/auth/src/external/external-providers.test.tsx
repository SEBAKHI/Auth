import { act, render, screen } from "@testing-library/react"
import { beforeEach, describe, expect, it, vi } from "vitest"

import "@authsystem/i18n"

vi.mock("./use-external-providers", () => ({
  useExternalProviders: () => ({
    googleEnabled: true,
    googleExpected: true,
    appleEnabled: true,
  }),
}))
// The buttons have their own tests: here, only what the section says around them.
vi.mock("./google-sign-in", () => ({ GoogleSignIn: () => null }))
vi.mock("./apple-sign-in", () => ({ AppleSignIn: () => null }))

import { ExternalProviders } from "./external-providers"
import { NonceUnavailableNotice } from "./nonce-notices"
import { recordNonceRefusal, resetNonceRefusals } from "./nonce-refusals"

const EMAIL_EXIT = "use your email address on this page"

/**
 * Review of PR 212 (F6): the notices name the email sign-in only where the page has one a
 * person can always complete. On the recovery page (the buttons in capture mode) the email
 * path asks for a password, which an account that signs in only with Google or Apple does
 * not have, so naming it there would send that person to a form they cannot finish.
 *
 * Deliberate break, verified red: the notices back to one shared string with the email clause.
 */
describe("the nonce notices and the email exit", () => {
  beforeEach(() => {
    resetNonceRefusals()
  })

  async function refuseTwice() {
    await act(async () => {
      recordNonceRefusal()
      recordNonceRefusal()
    })
  }

  it("the sign-in page's cookie advice names the email sign-in", async () => {
    render(<ExternalProviders />)
    await refuseTwice()

    const advice = await screen.findByTestId("external-nonce-cookie-blocked")
    expect(advice).toHaveTextContent(
      "Allow cookies for this site and try again."
    )
    expect(advice).toHaveTextContent(EMAIL_EXIT)
  })

  it("the recovery page's cookie advice does not, as its email path needs a password", async () => {
    render(<ExternalProviders onCredential={() => {}} />)
    await refuseTwice()

    const advice = await screen.findByTestId("external-nonce-cookie-blocked")
    expect(advice).toHaveTextContent(
      "Allow cookies for this site and try again."
    )
    expect(advice).not.toHaveTextContent(EMAIL_EXIT)
  })

  it.each([
    [false, true],
    [true, false],
  ])(
    "the unavailable notice in capture mode %s names the email sign-in: %s",
    (capture, named) => {
      render(
        <NonceUnavailableNotice
          provider="Google"
          onRetry={() => {}}
          capture={capture}
        />
      )

      const notice = screen.getByTestId("external-nonce-unavailable")
      expect(notice).toHaveTextContent("Try again in a minute.")
      if (named) expect(notice).toHaveTextContent(EMAIL_EXIT)
      else expect(notice).not.toHaveTextContent(EMAIL_EXIT)
    }
  )
})

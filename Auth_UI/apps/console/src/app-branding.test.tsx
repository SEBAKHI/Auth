import { render } from "@testing-library/react"
import type { ReactNode } from "react"
import { describe, expect, it, vi } from "vitest"

import { App } from "./App"

const brandingProps = vi.fn()

vi.mock("@authsystem/ui/branding", () => ({
  BrandingProvider: (props: {
    children: ReactNode
    fresh?: boolean
    applicationScope?: string | null
  }) => {
    brandingProps(props)
    return null
  },
}))
vi.mock("@/routes", () => ({ router: {} }))

/**
 * OI-325: the platform branding may sit in the browser's cache a minute. The console saves it
 * and reads it back at once, so its provider must ask the server every time; a reused copy
 * would put the old values back. Break: drop `fresh` from the console's provider.
 */
describe("the console's App", () => {
  it("reads the platform branding from the server, never the browser's copy", () => {
    render(<App />)

    expect(brandingProps).toHaveBeenCalledWith(
      expect.objectContaining({ fresh: true })
    )
  })
})

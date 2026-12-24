import { afterEach, describe, expect, it, vi } from "vitest"

/**
 * The side-effect module main.tsx imports before the app: an emailed link whose
 * `#` arrived as `%23` gets it back before the router reads the address (OI-330).
 */
async function openedAt(address: string) {
  window.history.replaceState(null, "", address)
  await import("./repair-link-token")
  const { pathname, search, hash } = window.location
  return pathname + search + hash
}

describe("repair-link-token", () => {
  afterEach(() => {
    window.history.replaceState(null, "", "/")
    vi.resetModules()
  })

  it.each([
    ["/accept-invitation%23token=a-b_1", "/accept-invitation#token=a-b_1"],
    ["/reset-password%23token=a%2Bb", "/reset-password#token=a%2Bb"],
    ["/accept-invitation%23token%3Da-b_1", "/accept-invitation#token=a-b_1"],
    ["/reset-password%23token%3da-b_1", "/reset-password#token=a-b_1"],
    [
      "/reset-password%23token=a-b_1?added=1",
      "/reset-password?added=1#token=a-b_1",
    ],
  ])("puts the hash back: %s", async (arrived, repaired) => {
    expect(await openedAt(arrived)).toBe(repaired)
  })

  it.each([
    "/",
    "/accept-invitation#token=a-b_1",
    "/accept-invitation?token=a-b_1",
    "/reset-password",
    "/reset-password%23",
    "/reset-password%23other=1",
    "/reset-password%23token%3D",
    "/login%23token=a-b_1",
    "/organizations/accept-invitation%23token=a-b_1",
    "/login?returnTo=%2Freset-password%23token=a",
  ])("leaves every other address as it is: %s", async (address) => {
    expect(await openedAt(address)).toBe(address)
  })
})

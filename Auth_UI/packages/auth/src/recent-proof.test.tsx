import { act, renderHook, screen, waitFor } from "@testing-library/react"
import userEvent from "@testing-library/user-event"
import { beforeEach, describe, expect, it, vi } from "vitest"

import { en } from "@authsystem/i18n/locales/en"

import { useRecentProof, type WithRecentProof } from "./recent-proof"
import { RecentProofProvider } from "./recent-proof-provider"

/**
 * One window for a whole console: a request the API refuses until the administrator proves who
 * they are is sent again after the proof, once, and fails with its refusal when there is none.
 *
 * Deliberate breaks, each verified red: any error opening the window; the request not sent
 * again; sent again after a close; a close beating the proof that follows it; a window each for
 * two requests refused together; the window staying when the session ends.
 */

const session = vi.hoisted(() => ({ status: "authenticated" }))
vi.mock("./auth-context", () => ({ useAuth: () => session }))

// The window itself has tests of its own. It closes, then hands the proof over, in that order.
vi.mock("./reauthenticate-dialog", () => ({
  ReauthenticateDialog: ({
    onOpenChange,
    onProved,
    signInAgainBody,
  }: {
    onOpenChange: (open: boolean) => void
    onProved: (proof: { spentAppCode: boolean }) => void
    signInAgainBody?: string
  }) => (
    <div role="dialog">
      <p>{signInAgainBody}</p>
      <button
        onClick={() => {
          onOpenChange(false)
          onProved({ spentAppCode: false })
        }}
      >
        prove
      </button>
      <button onClick={() => onOpenChange(false)}>close</button>
    </div>
  ),
}))

const REFUSED = {
  type: "about:blank",
  status: 403,
  code: "Auth.ReauthenticationRequired",
}
const OTHER = { type: "about:blank", status: 403, code: "Http.Forbidden" }

let withRecentProof: WithRecentProof
let rerender: () => void

const refusedOnce = (answer = "done") =>
  vi
    .fn<() => Promise<string>>()
    .mockRejectedValueOnce(REFUSED)
    .mockResolvedValue(answer)
const outcome = (sent: Promise<unknown>) =>
  sent.then(
    (value) => ({ value }),
    (error: unknown) => ({ error })
  )

describe("a request that needs a recent proof", () => {
  beforeEach(() => {
    session.status = "authenticated"
    const hook = renderHook(() => useRecentProof(), {
      wrapper: RecentProofProvider,
    })
    withRecentProof = hook.result.current
    rerender = hook.rerender
  })

  it("leaves with the session: the sign-in page is not left under it", async () => {
    const sent = outcome(withRecentProof(refusedOnce()))
    // The way out speaks of what was asked, not of the person's own two-step verification.
    expect(await screen.findByRole("dialog")).toHaveTextContent(
      en.auth.reauthenticateActBody
    )
    session.status = "unauthenticated"
    rerender()

    expect(await sent).toEqual({ error: REFUSED })
    expect(screen.queryByRole("dialog")).toBeNull()
  })

  it("is sent again after the proof, and answers its caller", async () => {
    const send = refusedOnce()
    const sent = withRecentProof(send)
    await userEvent.click(await screen.findByRole("button", { name: "prove" }))

    await expect(sent).resolves.toBe("done")
    expect(send).toHaveBeenCalledTimes(2)
    expect(screen.queryByRole("dialog")).toBeNull()
  })

  it("fails with its refusal when the window is closed, and is not sent again", async () => {
    const send = refusedOnce()
    const sent = outcome(withRecentProof(send))
    await userEvent.click(await screen.findByRole("button", { name: "close" }))

    expect(await sent).toEqual({ error: REFUSED })
    expect(send).toHaveBeenCalledTimes(1)
    expect(screen.queryByRole("dialog")).toBeNull()
  })

  it("asks again the next time: a closed window answers for one request only", async () => {
    const first = outcome(withRecentProof(refusedOnce()))
    await userEvent.click(await screen.findByRole("button", { name: "close" }))
    await first

    const second = withRecentProof(refusedOnce("second"))
    await userEvent.click(await screen.findByRole("button", { name: "prove" }))
    await expect(second).resolves.toBe("second")
  })

  it("shares one window with another refused beside it", async () => {
    const sent = Promise.all([
      withRecentProof(refusedOnce("a")),
      withRecentProof(refusedOnce("b")),
    ])
    await waitFor(() => expect(screen.getAllByRole("dialog")).toHaveLength(1))
    await userEvent.click(screen.getByRole("button", { name: "prove" }))

    await expect(sent).resolves.toEqual(["a", "b"])
    expect(screen.queryByRole("dialog")).toBeNull()
  })

  it.each([
    ["that succeeds", () => Promise.resolve("done"), { value: "done" }],
    [
      "refused for another reason",
      () => Promise.reject(OTHER),
      { error: OTHER },
    ],
  ])("opens nothing for a request %s", async (_, send, expected) => {
    let answered: unknown
    await act(async () => {
      answered = await outcome(withRecentProof(send as () => Promise<string>))
    })

    expect(answered).toEqual(expected)
    expect(screen.queryByRole("dialog")).toBeNull()
  })

  it("is not asked about twice when the second try is refused too", async () => {
    const send = vi.fn().mockRejectedValue(REFUSED)
    const sent = outcome(withRecentProof(send))
    await userEvent.click(await screen.findByRole("button", { name: "prove" }))

    expect(await sent).toEqual({ error: REFUSED })
    expect(send).toHaveBeenCalledTimes(2)
    expect(screen.queryByRole("dialog")).toBeNull()
  })
})

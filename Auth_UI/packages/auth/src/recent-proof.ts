import * as React from "react"

/**
 * Sends a request that may need a recent proof. Refused for want of one, it opens the
 * window, and sends the same request once more after the proof. Closed without a proof, it
 * fails with the refusal it met: nothing was done.
 */
export type WithRecentProof = <T>(send: () => Promise<T>) => Promise<T>

// Without its provider a refusal is an error like any other.
export const RecentProofContext = React.createContext<WithRecentProof>((send) =>
  send()
)

export function useRecentProof(): WithRecentProof {
  return React.useContext(RecentProofContext)
}

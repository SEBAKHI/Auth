/**
 * The forced password change's "Forgot your current password?" ends the session, then opens the
 * reset form. The page cannot navigate there itself: `RequireAuth` sends a signed-out visitor to
 * the sign-in page as soon as the session ends, and `/forgot-password` is a lazy route whose
 * navigation is still loading when the guard renders, so the guard's navigation replaces it. The
 * guard follows this note instead, while it is fresh, as `RequireAnonymous` follows the passkey
 * offer (REVIEW 160 F11).
 */
export const FORGOT_PASSWORD_PATH = "/forgot-password"

/** Far longer than a sign-out takes, and short enough not to steer a later visit. */
const NOTE_LIFETIME_MS = 10_000

let note: { email: string | null; at: number } | null = null

/** The session is about to end on its way to the reset form, for this address. */
export function noteSignOutToPasswordReset(email: string | null): void {
  note = { email, at: Date.now() }
}

/** The reset form a sign-out is on its way to, while that is fresh. Changes nothing: safe in a render. */
export function pendingSignOutToPasswordReset(): { email: string | null } | null {
  if (!note || Date.now() - note.at > NOTE_LIFETIME_MS) return null
  return { email: note.email }
}

/** The reset form opened: nothing is left for the guard to follow. */
export function clearSignOutToPasswordReset(): void {
  note = null
}

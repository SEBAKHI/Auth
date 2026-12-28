# ADR 0010: A phone app's sign-in has its own fixed end, and its pages only sign in

## Status

Accepted — 2026-12-28. Builds on [ADR 0003](0003-confidential-server-side-clients.md) (server-side addresses, redeemed with the application's key) and adds an exception to [ADR 0005](0005-single-logout.md) §10. No schema change and no contract change. Off until a deployment lists an address.

## Context

An application's sign-in ends with the single sign-on (SSO) session of the browser it began in (ADR 0005 §10): after minutes without use, and in any case at that session's maximum. That suits a website on a shared computer. It does not suit a phone app of the same application, whose person puts the phone in a pocket and expects to be signed in when they take it out again, while the system browser that signed them in keeps no session at all.

A phone app also sends people here only to sign in. Its accounts pages offered a new account and the external providers like any other request's, and with the emailed code first, a mistyped address became an account.

Both had to be possible for the app alone: the same application's website, and every other client, keep what they have.

## Decision

- **The address says it.** `IdentityProvider:AppRedirectUris` lists the redirect addresses of phone apps. A sign-in is a phone app's when its address is in that list, exactly, and among the application's server-side addresses. Not a parameter of the request: anyone can add one, while a code sent to a server-side address is redeemed only by the server that holds the application's key. The website and the app of one application therefore use two addresses.
- **Its own fixed end.** The code exchange issues the refresh token with a lifetime of `IdentityProvider:AppSignInLifetimeHours` (168, 7 days), not tied to the SSO session. Every token rotated from it expires when the first one does, so no use extends it. `refresh_expires_in` is then exactly what is left.
- **The kind is kept in the token, not in the settings.** The chain is tied to itself: where another token names the SSO session it began from, this one names its own session (`RefreshToken.HasFixedEnd`). No other sign-in looks like that, and none that exists changes. Taking the settings away does not set it free: it ends when it was going to. And a previous version finds no SSO session under that id, so after a rollback it refuses the next refresh instead of renewing for ever (with `IdentityProvider:ApplicationSessionsEndWithSsoSession` on, as shipped).
- **Everything else as for any address.** The SSO session behind the code must still stand when the code is redeemed; the application's two-step requirement, the bot check, entitlement and the session limit apply; an ended session, an administrator's lock, a password change and a sign-out end it, as they end any other. A password reset ends it even where the deployment lets applications' sessions outlive a reset: the others are then refused with their browser's session, which a reset always ends, and this one has none.
- **Its pages only sign in.** The authorize endpoint adds `sign_in_only=true` to the accounts pages of such a request, and sends a request for registration (`prompt=create`) to the sign-in page. The pages then hide the sign-up links and the providers, and an address without an account is told so after the emailed code, with nothing created. An account waiting for deletion is restored without leaving that sign-in, and the way out of a lost passkey, which leaves it, is not offered there. A display word, like the sign-in reason (S23): recomputed on every redirect from the address, never read back by the server.

## Consequences

**Positive**

- A person signs in to the app once a week by default, whatever `IdentityProvider:StaySignedInMode` says, and the browser's own sessions stay as short as they were.
- With the list empty nothing changes, for anyone.

**Negative**

- The server knows that a sign-in came through the app's address, not that it is on a phone. Someone can sign in to their own account that way from a computer. Proving the device is the phone platforms' attestation, which this does not use.
- Signing out in the phone's browser does not end the app's sign-in, and the app's sign-out does not end the browser's session (`sso_session_ended` is `false`): the two are no longer tied.
- The lifetime counts from the exchange, so a sign-in answered from an SSO session that was already open is not a fresh proof of the person. An app that wants one sends `prompt=login`.
- The word is not a control. Whoever removes it sees the ordinary page and creates an account that anyone may create there, where the deployment allows sign-up.
- The emailed message is unchanged: an address without an account still receives the code of a registration, and learns on the page that there is no account.
- An access token issued just before the end works until it expires itself (`Jwt:AccessTokenLifetimeMinutes`, 15 minutes by default), as at the end of any sign-in.

## Alternatives considered

- **A longer SSO session for the app** ("Stay signed in" chosen for it). It would leave the phone's browser, or a shared computer that opens the app's address, signed in to every application for that long.
- **A lifetime per application.** The website and the app are one application, so it cannot tell them apart.
- **Storing the kind of sign-in in a new column.** The token already says it, and a new column would say nothing to a version that does not know it.
- **No SSO session at all on the token.** Sign-ins older than those links look the same, and they renew for as long as they are used.

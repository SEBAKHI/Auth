# ADR 0007: Telling an application its session ended (OpenID Connect Back-Channel Logout 1.0, best effort, in memory)

## Status

Accepted — 2026-11-28 (OI-155, PR B2; owner decisions D-155-2 (a), D-B2-1, D-B2-2 (a), D-B2-3). Builds on [ADR 0005](0005-single-logout.md), whose residual it closes for applications that register an address: an application that validates its access tokens itself learned of a sign-out only at its next refresh, up to one access-token lifetime later. One schema column (`Applications.BackchannelLogoutUri`), one stored procedure that also returns the sessions it ended (`sp_RevokeAllUserTokens`, D-B2-4 (a)), one console field, one setting (`IdentityProvider:BackchannelLogoutEnabled`, on by default), and SDK 2.2.

## Context

Single logout (ADR 0005) ends every application session born in a browser when the person signs out there, and the tree model (its §10) ends them when the SSO session is no longer live. Both act on IAM's side: the refresh tokens are revoked and the session ids blacklisted. An application whose API validates its access tokens locally (the SDK does) keeps accepting the access token it already holds until it expires, 15 minutes by default, and is never told. On a person's own device the effect is seen most often as an interruption: someone who signs out and back in is signed out of the other application up to 15 minutes later.

OpenID Connect Back-Channel Logout 1.0 is the standard answer: the provider posts a signed logout token to an address each relying party registers, server to server, and the relying party ends the matching session at once.

Three facts of this provider shape the design. It issues no ID tokens, so the token's `sid` is the `sid` of the application's access tokens of that session. A logout token carries the application's own audience and the provider's signature, so an API that checks only issuer, audience, lifetime and key would accept it as a bearer token (the SDK did, until 2.2). And most of the paths that end sessions know only session ids, not the application or the person.

## Decision

### 1. Every end of a session is told, except the application's own

Each path of `CredentialRevocationService` that ends sessions publishes one `SessionsEndedEvent` after its writes, with `CancellationToken.None`, inside a `try/catch`: the person's sessions, a device, the concurrent limit, one session, an application's sessions, the user-wide revocations, and the single-logout cascade. The event names each session, its application when the path knew it, and an origin. `SessionEndOrigin.ThisApplication` marks an end the application asked for and learns from the answer (its refresh refused, its token revoked at the revocation endpoint, RFC 7009, whoever presents it, its own session in its server sign-out, the code exchange that found the SSO session ended); nothing is sent for those. Everything else is `Elsewhere`, the default: telling an application of its own action is harmless, missing a notice is the failure to avoid.

Three paths end every session of a person with one statement outside that service: the sign-out from every device, a refresh by an account that may no longer renew (locked or deactivated), and a reused refresh token. That statement, `sp_RevokeAllUserTokens`, returns the sessions it ended after the count it always returned (D-B2-4 (a)), and each of the three tells them through `ICredentialRevocationService.NotifySessionsEndedAsync`, the same guarded publish (D-B2-5 (a)). A reused token tells every application, the one whose token came back too, since either holder may be the thief; a refused refresh tells every application but the one that asked. A password change with nothing spared tells the same statement's sessions with the rows it ended, so a live chain whose row the expiry sweep already ended is told as well.

### 2. A queue in memory, drained in the background

`BackchannelLogoutEventHandler` turns the event into notices and writes them to a bounded in-process queue without waiting, without I/O and without throwing, so the request that ended the sessions answers as before and in the same time. `BackchannelLogoutSender`, a background service, resolves each notice and delivers it. The application's registration is read first when the notice names the application, reused for 5 seconds, and read again before every attempt, so an attempt goes to the address registered now and stops when the address is cleared or the application switched off (review F1, F4). The session row is read only when the person or the application is missing and the application can be told. An address that is not `https` (`http` only on a loopback host, in development) is refused at send time, whatever wrote the row (review F2).

### 3. Delivery

A form `POST` of `logout_token` (§2.5), each attempt with a new token (`iat`, `exp` = `iat` + 120 s, `jti`), 5 seconds per attempt, the body never read. 2xx is delivered; 3xx is a failure, never followed (§2.8); a 403 is retried once after about 5 seconds, since a firewall rule may refuse one particular token; any other 4xx is refused; a network error, a timeout, a 5xx or a 429 is retried twice (about 5 and 30 seconds). At most 8 requests in flight in all and 2 per application, so a receiver that hangs holds 2 of the 8 and slows only its own application. The record of delivery is one log line per attempt and one summary line per application per minute, never an audit row (D-B2-2 (a)): the sign-out that ended the session already has its own. A state that repeats for every notice (the switch off, a full queue or lane, an application no longer registered) writes one line per minute, and the summary counts what was skipped apart from what was dropped (review F5).

### 4. The outbound connection

The named client follows no redirect, keeps no cookie, does not decompress and uses no proxy. An `OutboundAddressGuard`, shared with the outbound webhooks to come, resolves the host at connect time, checks every address, and connects only to an address it checked: loopback is refused outside development, link-local and metadata addresses and the other special-purpose ranges always. Private networks are allowed on purpose, since an application's server often lives on one.

### 5. A logout token is never a bearer token

The SDK's bearer scheme accepts only an access token's types (`JWT`, `at+jwt`, `application/at+jwt`); IAM's userinfo scheme and introspection already did, and the platform scheme refuses an application's audience. The guide requires the same check of every receiver, before its address is registered.

### 6. Discovery

`backchannel_logout_supported` and `backchannel_logout_session_supported` are both true.

## Consequences

- An application that registers an address ends the session within about a second of the sign-out, instead of up to one access-token lifetime later.
- An application on an SDK older than 2.2, or with its own validation that skips the type check, must update before it registers an address.
- **Residual risk.**
  - Best effort: a restart while notices are queued, a full queue (10 000 notices queued, and 10 000 waiting for their receivers, at most 5 000 of them for one application), or a receiver down past the retries loses the notice; the application then learns at its next refresh, as before.
  - An administrator who may edit an application can point its address at any `https` host, private networks included, and receive that application's logout tokens; the same permission already sets its redirect addresses.
  - The discovery document lists the feature while the switch is off.
  - The same `sid` can be told more than once, each time in a new token: a retry, or a second end of a session already ended (`TerminateSessionAsync` publishes whether or not it found a live session, as when a spent authorization code is presented again). Receivers treat a repeat as done.
  - An application's registration is read again before every attempt, through a 5-second cache (review F1), so a notice already under way may still be sent for a few seconds after the application is switched off, deleted or its address cleared.
  - "The application's sessions" means a narrowed sign-in policy. Switching an application off or deleting it ends its sessions and tells it nothing.
  - A session whose row is missing and whose path knew only its id cannot be told (the token names a person, and nothing else does).
- **Rollback.** Per application: clear its address. For every application: switch `IdentityProvider:BackchannelLogoutEnabled` off, with no redeploy; queued notices are skipped, counted apart from lost ones. Full rollback: the previous API (the column stays, unused, and nothing reads the procedure's second result).

## Alternatives considered

- **An outbox table** (durable, at-least-once). Survives restarts, at the cost of a table, a dispatcher and its cleanup for a notice whose loss costs one access-token lifetime: the refresh refusal is the backstop. Not chosen; it is the next step if an application needs the guarantee.
- **An audit row per delivery** (D-B2-2 (b)). About 1.46 million rows a year for an operational fact. Rejected.
- **OpenID Connect Front-Channel Logout 1.0.** Rejected in ADR 0005: browsers partition or block the third-party cookies its frames rely on.

## References

- OpenID Connect Back-Channel Logout 1.0; OpenID Connect Discovery 1.0; RFC 6890 (special-purpose address registries).

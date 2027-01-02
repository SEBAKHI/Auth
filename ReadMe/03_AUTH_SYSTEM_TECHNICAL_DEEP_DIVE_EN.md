# AuthSystem — Technical Deep Dive

## Architecture, Implementation & Operations Guide

This document is written for an architect or senior engineer who has never seen this codebase and is
deciding whether the design holds up. It describes the system **as it is today**, not as it might be.
Where something is configured but does nothing, that is stated plainly rather than omitted; section 19
collects every such case in one place.

Every acronym is expanded the first time it appears. Every number in this document was counted from the
source tree, not estimated.

---

## Table of Contents

1. [System Architecture](#1-system-architecture)
2. [The Two Processes and the Gateway Handshake](#2-the-two-processes-and-the-gateway-handshake)
3. [Security Implementation](#3-security-implementation)
4. [Identity-Provider Capabilities](#4-identity-provider-capabilities)
5. [Authorization Model](#5-authorization-model)
6. [Data and Persistence](#6-data-and-persistence)
7. [Subsystems and Background Work](#7-subsystems-and-background-work)
8. [Performance Architecture](#8-performance-architecture)
9. [API Design & Patterns](#9-api-design--patterns)
10. [Design Principles](#10-design-principles)
11. [Deployment & Operations](#11-deployment--operations)
12. [Monitoring & Observability](#12-monitoring--observability)
13. [Disaster Recovery & Business Continuity](#13-disaster-recovery--business-continuity)
14. [Integration Capabilities](#14-integration-capabilities)
15. [Secret Management & Key Rotation](#15-secret-management--key-rotation)
16. [Testing](#16-testing)
17. [Configuration Reference](#17-configuration-reference)
18. [API Endpoints Reference](#18-api-endpoints-reference)
19. [Configured but Inert](#19-configured-but-inert)

---

## 1. System Architecture

### What actually ships

**AuthSystem is four running things and one database.** An HTTP (HyperText Transfer Protocol) API
(Application Programming Interface) holds all the behaviour; a reverse proxy sits in front of it at the
network edge; and two browser applications are the only interfaces a human being ever touches. All
persistent state lives in one SQL Server database.

| Unit | What it is | Where it lives in the repository |
|---|---|---|
| Auth API | ASP.NET Core web application — every business operation | `Auth/Auth_API` |
| API Gateway | Reverse proxy built on YARP (Yet Another Reverse Proxy) | `Auth/API_Gateway` |
| Console application | Administrator interface, a React single-page application (SPA) | `Auth_UI/apps/console` |
| Accounts application | End-user self-service interface, also a React SPA | `Auth_UI/apps/accounts` |
| Database | SQL Server, deployed from a SQL Server Data Tools (SSDT) project | `Auth/Auth_DB` |

There is no other server-side component. There is no container image, no message broker, no cache
server, and no second datastore.

### The solution and its projects

The solution file declares **eleven projects: ten C# projects and one SQL Server database project.**
Every C# project targets `net10.0` (.NET 10). The database project is built by a separate .NET Framework
toolchain and targets the SQL Server 2019 schema provider.

*In code:* `Auth/Auth.sln`; target frameworks in each `.csproj`; `Auth/Auth_DB/Auth_DB.sqlproj`.

| Project | What it is for | Which projects it references |
|---|---|---|
| `Auth.Domain` | Entities, aggregates, value objects, domain events, error catalogs, repository interfaces | **nothing** |
| `Auth.Application` | Commands, queries and their handlers; data transfer objects (DTOs); settings classes; validators | `Auth.Domain` |
| `Auth.Infrastructure` | Dapper repositories, cryptography, token issuing, notification rendering, configuration providers | `Auth.Domain`, `Auth.Application`, `Auth.Shared`, `Auth_Localization` |
| `Auth_API` | The web host — controllers, middleware, event handlers, and all dependency-injection wiring | `Auth.Infrastructure`, `Auth_Localization` |
| `API_Gateway` | The YARP reverse proxy | `Auth.Shared`, `Auth_Localization` |
| `Auth.Shared` | Startup, secret and data-protection helpers plus the security-headers middleware shared by both hosts | **nothing** |
| `Auth_Localization` | Embedded translation resources for 7 languages, and the localization middleware | **nothing** |
| `Auth.Sdk` | A redistributable client library for third-party .NET applications | **nothing** |
| `Auth_Setup` | A console utility that prints SQL for the operator to run: the statement that gives the seeded administrator a real address and a password, and the owner's emergency two-factor reset | `Auth.Infrastructure` |
| `Auth_API.Tests` | The single backend test project | `Auth_API`, `Auth.Infrastructure` |
| `Auth_DB` | The SSDT database project (schema and seeds) | — |

Two edges in that table are architecturally notable and are stated here rather than hidden behind an
idealized diagram.

**`Auth_API` does not reference `Auth.Application` or `Auth.Domain` at all.** It reaches both of them
transitively, through `Auth.Infrastructure`, even though its own source uses their namespaces on almost
every page. The consequence is that the API host cannot be compiled against the inner layers without the
outer one, so "the API depends only on abstractions" is not enforced by the project graph — it is a
convention. The same is true of `Auth.Shared`.
*In code:* `Auth/Auth_API/Auth_API.csproj` lines 26-27.

**`Auth.Infrastructure` references `Auth_Localization`.** This is the one edge that points from a lower
layer into a resources project, and it exists because notification rendering resolves translated strings
inside Infrastructure. It is a deliberate exception to the inward-only rule, not an accident.
*In code:* `Auth/Auth.Infrastructure/Auth.Infrastructure.csproj` line 30.

**`Auth.Sdk` is an orphan.** No project in the solution references it. It is in the solution file and
nothing else builds against it. Section 14 states what that means for its known defects.

### Clean Architecture as it is actually practiced

Dependencies flow inward: `Auth.Domain` ← `Auth.Application` ← `Auth.Infrastructure` ← `Auth_API`.
Nothing references the API host except the test project. **38 repository interfaces** are declared in
`Auth.Domain` and implemented by **38 repository classes** in `Auth.Infrastructure`, so
`Auth.Application` never sees Dapper or SQL Server types.

Two facts an architect should know before reading the code:

- **There are no per-layer registration extension methods.** There is no `AddApplication()`,
  `AddInfrastructure()` or `AddPersistence()`. Every service registration in the system happens inline in
  one file of top-level statements, 1,075 lines long.
  *In code:* `Auth/Auth_API/Program.cs`.
- **There is no Unit of Work.** No `IUnitOfWork` type exists. A handler does not own a transaction. A
  repository opens one itself, with `connection.BeginTransaction()`, only when a single operation must
  write several tables atomically — six repository files do this.

### How a request is handled

Business logic lives in **190 MediatR handlers**, not in services. There is no `AuthService`,
`UserService` or `RoleService` class in this repository.

The 190 handlers are 120 command handlers and 70 query handlers, organized into **17 feature areas**
under `Auth/Auth.Application/Features/<Area>/<UseCase>/`. Each use case is its own folder holding a
command or query record, its handler, and usually a validator.

The dispatch path is the same for every endpoint:

1. **The controller receives the HTTP request.** It injects `ISender` — MediatR's send-only interface —
   rather than any service class. 23 of the 25 routable controllers work this way; the two exceptions are
   the internal gateway-settings controller and the image-upload controller.
2. **The controller sends a command or a query.** Every one is a C# `record` implementing
   `IRequest<ErrorOr<T>>` — CQRS (Command Query Responsibility Segregation) with the result type baked
   into the contract.
3. **`LoggingBehavior` runs first.** It logs entry at Information level, logs a Warning when the result is
   an error, and logs a second Warning when the handler took longer than **500 milliseconds**.
   *In code:* `Auth/Auth.Application/Behaviors/LoggingBehavior.cs` line 49.
4. **`ValidationBehavior` runs second.** It executes every registered FluentValidation validator for that
   request in parallel and short-circuits with validation errors if any fail.
   *In code:* `Auth/Auth.Application/Behaviors/ValidationBehavior.cs` lines 34-49.
5. **The handler runs** and returns `ErrorOr<T>` — either the value or a list of errors. Business rule
   violations are returned as errors, never thrown as exceptions.
6. **The controller converts the result to HTTP.** The shared base class hands the errors to one mapper,
   which takes the status from the first error and builds the `application/problem+json` body. Section 18
   gives the exact shape.
   *In code:* `Auth/Auth_API/Common/ApiController.cs` lines 25-26 and
   `Auth/Auth_API/Common/Errors/ProblemMapping.cs`.

**Those two behaviors are the only ones registered, in that order.** There is no transaction behavior, no
caching behavior, no authorization behavior and no performance behavior.
*In code:* `Auth/Auth_API/Program.cs` lines 670-671.

### Domain events

There are **34 domain event records** and **38 notification handlers** that consume them. Two dispatch
mechanisms coexist, which is worth knowing before you go looking for one:

- **Aggregate-raised.** An aggregate appends an event to a private list; a dispatcher copies, clears and
  publishes them. Only 11 raise-sites exist in the whole Domain layer, all inside `User` and
  `NotificationTemplate`.
- **Directly published.** 27 handlers inject `IPublisher` and publish the event themselves. This is the
  majority path.

Handlers are named `[EventName][Audit|Notification]EventHandler`, for example
`UserCreatedAuditEventHandler`.

Two events have **no handler at all**: `WebhookKeyCreatedEvent` and `WebhookKeyRevokedEvent`. Creating a
webhook key therefore writes no audit entry, unlike creating an API key. See section 19.

### The HTTP middleware order

This is the exact order in the API host, after the application is built. Each stage either transforms the
request or rejects it.

1. **`UseHsts`** — sends the HTTP Strict Transport Security (HSTS) header. **Skipped in Development.**
2. **`UseForwardedHeaders`** — reads `X-Forwarded-Proto` only, the scheme the gateway saw. The client
   address is read only by `IClientAddressResolver`, which takes `X-Forwarded-For` with the gateway's
   proof alone (OI-332).
3. **`SecurityHeadersMiddleware`** — writes the response security headers listed in section 3.
4. **`UseSerilogRequestLogging`** — one structured log line per request that the rate limits let through;
   the line of any other is at Debug.
5. **`UseAuthLocalization`** — picks the response language.
6. **`UseErrorContract`** — `UseExceptionHandler`, then `UseStatusCodePages`: turns an unhandled exception
   or an empty 4xx/5xx into `application/problem+json` with its `code`. It sits ahead of the gateway check,
   authentication and the rate limiter so it can write the body of the empty 403, 401 and 429 they produce.
7. **`GatewayTokenValidationMiddleware`** — rejects with **403** any request that did not arrive through
   the gateway. Section 2 explains the handshake and its exemptions.
8. **`MapOpenApi`** — serves the OpenAPI document. **Development only.**
9. **`UseHttpsRedirection`**.
10. **`UseStaticFiles`** — serves the uploaded-image store.
11. **`UseCors`** — Cross-Origin Resource Sharing policy, rebuilt from live configuration per request.
12. **`UseRateLimiter`**.
13. **`UseAuthentication`** — validates the bearer token.
14. **`JwtBlacklistValidationMiddleware`** — rejects with **401** a token that has been revoked since it
    was issued. This runs *after* authentication and *before* authorization, deliberately.
15. **`UseAuthorization`** — evaluates permission policies.
16. **`MapHealthChecks("/health")`** and **`MapHealthChecks("/ready")`**.
17. **`MapControllers`**.

*In code:* `Auth/Auth_API/Program.cs` lines 910-1020.

### The browser applications

The two applications live in `Auth_UI/`, a pnpm workspace containing **two applications and five shared
packages**. They are React SPAs — single-page applications, meaning the browser downloads one JavaScript
bundle and renders every screen locally, calling the API for data. There is no server-rendered admin UI
in this repository.

| | Console | Accounts |
|---|---|---|
| Workspace name | `@authsystem/console` | `@authsystem/accounts` |
| Folder | `Auth_UI/apps/console` | `Auth_UI/apps/accounts` |
| Who uses it | An administrator running the platform | An end user managing their own account |
| Development URL | `https://localhost:5173` | `https://localhost:5174` |
| Talks to | the Auth API, default `https://localhost:5101` | the same API |

Both development servers pin their port with `strictPort: true` and are **intended to be HTTPS-only**,
deliberately, so the browser keeps the identity-provider session cookie. Their certificates come from the
`DEV_HTTPS_CERT` and `DEV_HTTPS_KEY` environment variables.

**Without those two variables the server still starts — it warns and falls back to plain HTTP.** That
fallback is the failure mode the HTTPS rule exists to prevent: Chrome's schemeful same-site rule makes
`http://localhost` and `https://localhost` different sites, so it silently refuses to store the
`SameSite=Lax` identity-provider cookie minted by `POST /auth/login`. Sign-in appears to succeed,
`/auth/authorize` bounces straight back to `/login`, and there is no error anywhere to point at. Set both
variables before the first sign-in attempt.
*In code:* `Auth_UI/apps/console/vite.config.ts` line 15; `Auth_UI/apps/accounts/vite.config.ts` line 14;
`Auth_UI/dev-https.ts`.

The five shared packages are:

| Package | What it holds |
|---|---|
| `@authsystem/api` | The typed API client, token store, cross-tab session sync, error mapping |
| `@authsystem/auth` | Session context, route guards, and the shared sign-in screens |
| `@authsystem/i18n` | The 7 display languages and text direction |
| `@authsystem/ui` | The shadcn/ui component library and the shared data table |
| `@authsystem/account` | Profile and organization screens mounted by **both** applications |

**Stack:** React 19, Vite 8, TypeScript 6, Tailwind CSS 4, shadcn/ui on the Radix base, lucide icons,
React Router 7, TanStack Query and Table, react-hook-form with zod, i18next, sonner, recharts.

**How they authenticate.** Both applications sign a user in by posting credentials to the API's login
endpoint and holding the returned tokens in the browser. The access token is kept **in memory only** and
is never written to disk. Where the API runs with `IdentityProvider:SpaRefreshCookieEnabled` and lists the
app's origin in `IdentityProvider:FirstPartySpaOrigins`, the refresh token never reaches JavaScript: the
API sets it in a per-app `__Host-` cookie on its own host (`HttpOnly`, `Secure`, `SameSite=Strict`) and
the body carries the sentinel `"__cookie__"`, which the app keeps under `auth.refreshToken` only as the
hint that a session exists; the refresh request sends `{ "renewalId": "<uuid>" }` and the browser attaches the cookie. With the
switch off — the rollback — or the app's origin not listed (the shipped state), the refresh token comes in the body and is persisted in
`localStorage` under that key, as before. Because the refresh token is single-use and the server treats
a second presentation as theft, every tab of the origin coordinates renewal through a Web Locks lock and
a `BroadcastChannel` rather than racing its own refresh. The same sign-in also sets
the server's identity-provider session cookie, which is what lets a *third-party* application complete
the authorization-code flow described in section 4 without asking the user for a password again.
*In code:* `Auth_UI/packages/api/src/token-store.ts`, `tab-sync.ts`, `client.ts`.

**What they build to.** Each application builds to its own `dist/` folder using Vite's default output
location — neither Vite configuration overrides it, and `dist` is git-ignored. Each application's
`public/web.config` is copied into that folder during the build, and it is what configures Internet
Information Services (IIS) to serve the SPA: rewrite every unmatched path to `index.html`, never cache
`index.html`, cache `/assets` for a year, and send a per-application Content Security Policy (CSP).
*In code:* `Auth_UI/apps/console/public/web.config`; `Auth_UI/apps/accounts/public/web.config`.

**Nothing in the repository deploys those folders.** No script, publish profile or pipeline targets
`apps/*/dist`. Uploading the built files is a manual step.

---

## 2. The Two Processes and the Gateway Handshake

The API and the gateway are two separate ASP.NET Core processes. The gateway is not decoration: it is the
only intended way in, and the API actively refuses traffic that did not come through it.

### The reverse proxy

The gateway is built on **YARP 2.3.0**. Its routes are pure configuration — nothing is registered in
code. There are **24 routes**, all pointing at a single cluster named `auth-cluster`.

*In code:* `Auth/API_Gateway/appsettings.json` (`ReverseProxy` section); `Auth/API_Gateway/Program.cs`
lines 110-111.

**The route list is a deny-by-default allowlist, one entry per feature.** A path that no route matches is
not forwarded at all. Route patterns use `v{version:int}`, so they match any numeric API version — a new
API *version* needs no gateway change, but a new *feature* does.

| Rate-limiter policy | Routes |
|---|---|
| `auth` | `/api/v{version:int}/auth/{**catch-all}` |
| `api` (19 routes) | `users`, `roles`, `permissions`, `apikeys`, `applications`, `organizations`, `invitations`, `audit-logs`, `dashboard`, `images`, `webhookkeys`, `platform`, `notification-templates`, `notification-types`, `notification-layouts`, `notification-outbox`, `privacy-policy`, plus `/privacy/{**catch-all}` and `/privacy` |
| `admin` | `/api/v{version:int}/admin/{**catch-all}` |
| none — global limiter only | `/.well-known/{**catch-all}`, `/openapi/{**catch-all}`, `/uploads/{**catch-all}` |

**One route is deliberately absent.** `/api/v{version}/internal/gateway-settings` is not forwarded,
because the gateway calls it directly, server to server.

**The health endpoints are also absent from the allowlist.** `/health` and `/ready` on either process are
reachable only by addressing that process directly. They are not reachable through the gateway.

### What the gateway adds to every proxied request

| Header | Behaviour |
|---|---|
| `X-Gateway-Token` | Added on every proxied request, but only when `Gateway:Token` is non-empty |
| `X-Forwarded-For`, `X-Forwarded-Host`, `X-Forwarded-Proto` | Set to what this gateway determined, replacing whatever the caller sent |
| `X-Real-IP`, `CF-Connecting-IP`, `True-Client-IP`, `Forwarded`, `X-Forwarded-Prefix` | Removed, whatever the caller sent: the API reads a client only from the proven `X-Forwarded-For` |
| `X-Gateway-Forwarded-For-Proof` | The proof of the `X-Forwarded-For` value, signed with the forwarding key: removed whatever the caller sent, then added only when the key is set |
| `X-Edge-Proof` | The proof a proxy in front of the gateway adds, holding the edge secret: read by the edge check, then removed under both modes, so the secret never reaches the API |
| `X-Correlation-ID` | Removed, then re-added: the caller's value if present, otherwise a new GUID |

*In code:* `Auth/API_Gateway/Forwarding/GatewayRequestTransforms.cs` (the transforms, in the order they run) and
`Auth/API_Gateway/Forwarding/ClientHeaderNames.cs` (the header names).

### The token handshake

**The API rejects any request that does not carry the expected gateway token.** The comparison is
constant-time on the raw bytes, after a length check, so it does not leak the token through timing. A
mismatch produces **403** with an `application/problem+json` body whose `code` is
`Auth.InvalidGatewayToken`, the same for a missing header and a wrong one.

Three things soften that rule, all configured:

- `Gateway:ValidationEnabled` turns the check off entirely. It is `true` in the base configuration and
  **`false` in Development**, which is why a developer can call the API directly.
- `Gateway:ExemptPaths` lists path prefixes that skip the check. Shipped value:
  `/.well-known/`, `/health`, `/ready`, `/swagger`, `/openapi`, `/uploads/`.
- `Gateway:TokenHeaderName` names the header. The gateway hardcodes `X-Gateway-Token` on its side, so
  changing this key on the API side alone would break the handshake.

A blank entry in `ExemptPaths` would prefix-match every request and silently disable enforcement
API-wide. Blank entries are therefore ignored, and a dedicated test locks that behaviour down.
*In code:* `Auth/Auth_API/Common/Middleware/GatewayTokenValidationMiddleware.cs` lines 60-66 and 82-110,
with the 403 recorded through `ProblemMapping.Reject` at lines 54 and 75;
`Auth/Auth_API.Tests/Middleware/GatewayExemptPathGuardTests.cs`.

### The settings pull

**The gateway does not own its own rate limits or CORS origins.** It polls the API for them and applies
them by version stamp, so an administrator changing a limit in the console changes the edge behaviour
without redeploying the gateway. The poll interval defaults to 30 seconds. If the pull fails, the gateway
keeps its last known values and logs once per outage rather than per attempt.
*In code:* `Auth/API_Gateway/Configuration/GatewayRuntimeSettingsPoller.cs`.

### The maintenance rule this creates

A test in the backend suite fails the build if any API controller prefix has no gateway route. This
exists because images, dashboard and webhook keys each shipped without one, and the symptom is a whole
feature returning 404 with no error anywhere.

**If you add a controller, add a gateway route in the same change.**
*In code:* `Auth/Auth_API.Tests/Gateway/GatewayRouteCoverageTests.cs`.

---

## 3. Security Implementation

Throughout this section, each value is marked **hardcoded** (a literal in code, no configuration key
reads it) or **configurable**, and the configuration key is given with exact casing and nesting.

### Password hashing: Argon2id

AuthSystem uses **Argon2id exclusively** — the algorithm recommended by OWASP and winner of the
international Password Hashing Competition.

#### Why Argon2id over alternatives?

| Algorithm | Status | Key Limitation |
|-----------|--------|----------------|
| MD5 | **Never use** | Crackable in seconds |
| SHA-256 | **Not for passwords** | Too fast — no brute-force resistance |
| bcrypt | **Secure but surpassed** | CPU-only — does not resist GPU-based attacks as effectively |
| PBKDF2 | **Secure but surpassed** | Lacks memory-hardness; weaker against modern hardware |
| **Argon2id** | **Current gold standard** | No practical attacks known when properly configured |

> Argon2id combines the best properties of Argon2i (resistance to side-channel attacks) and Argon2d
> (resistance to GPU cracking). It requires significant memory per attempt, making mass password-guessing
> attacks economically impractical.

#### Parameters

| Parameter | Shipped value | Hardcoded or configurable | Configuration key |
|---|---|---|---|
| Memory cost | 19,456 KB (19 MiB) | configurable | `Password:Argon2MemorySize` |
| Iterations | 2 | configurable | `Password:Argon2Iterations` |
| Parallelism | 1 | configurable | `Password:Argon2Parallelism` |
| Salt length | 16 bytes, from a cryptographically secure random generator | configurable, read-only in the console | `Password:SaltSize` |
| Hash length | 32 bytes | configurable, read-only in the console | `Password:HashSize` |
| Algorithm and version | Argon2id, encoded version 19 | **hardcoded** | — |
| Verification comparison | `CryptographicOperations.FixedTimeEquals` | **hardcoded** | — |

All three Argon2 parameters are **restart-required**: the hasher is built once as a singleton at startup,
so changing them in the console has no effect until the process restarts.

**Stored format:** `$argon2id$v=19$m={memory},t={iterations},p={parallelism}[,keyid={id}]${salt}${hash}`

**Rehashing:** on a successful password login, if any of the three parameters differ from current
settings — or the stored pepper key id differs from the desired one — the password is rehashed with the
current settings and stored.

The same Argon2id hasher is reused for every other secret in the system that is *verified* rather than
looked up. There are six such secrets: API keys, two-factor recovery codes, email-verification one-time
passwords, account-deletion one-time passwords, organization ownership-transfer codes, and the step-up
codes described in section 15.

#### Optional hardening: pepper

**A pepper is a server-side secret mixed into every password hash.** Think of the salt as a per-user
ingredient stored next to the hash, and the pepper as a house ingredient stored somewhere the database is
not.

- **What it defends.** A database-only breach. Stolen hashes cannot be brute-forced without the pepper,
  because the pepper never lives in the database.
- **How to turn it on.** Set `Password:Pepper:Enabled` to `true`. It ships **off**.
- **What it costs.** The first startup after enabling it generates 32 bytes of key material and persists
  it to the secret store. If that write fails, startup fails — deliberately.
- **What happens if you lose it.** Verification **fails closed** for every hash carrying that key id. Not
  "falls back", not "warns" — those users cannot log in until the key is restored. Back it up exactly as
  you back up the signing keys.
- **How existing hashes migrate.** Un-peppered hashes are upgraded transparently on the next successful
  login. Old pepper key ids are retained so their hashes keep verifying.
- *Configuration keys:* `Password:Pepper:Enabled` (restart-required), `Password:Pepper:CurrentKeyId`,
  `Password:Pepper:Keys:{id}`. The last two are secret-owned and must never appear in `appsettings.json`.

#### Hardening on by default: breached-password screening

**New passwords are checked against the Have I Been Pwned (HIBP) breach corpus.**

- **How the check is made private.** Only the first five characters of the password's SHA-1 hash leave
  the server. This is k-anonymity: the service returns a bucket of candidate suffixes and the comparison
  happens locally. The server needs outbound HTTPS to `api.pwnedpasswords.com`.
- **How to switch it.** `Password:BreachedPasswordCheck:Enabled` ships **`true`**. Every field of the
  group is hot: the HIBP client is always registered, the evaluator reads the settings per request, and
  the checker reads `TimeoutMs` per call (clamped to 100–30000 ms) under a deadline of its own. Switching
  the check off or on in the console applies to the next request, with no restart.
- **How you know it works.** After startup and after every settings change, the log states the posture
  (`Breached-password posture: Enabled=…, Mode=…, FailOpen=…, RejectThreshold=…, TimeoutMs=…`) and
  looks up a known-breached value (`HIBP probe call: reachable in … ms`, or
  `HIBP probe call failed (Timeout|Error|NotListed) after … ms`). In Production, a weaker setting
  (`Enabled=false`, `Mode=Warn`, `TimeoutMs` below 500, `RejectThreshold` above 1) is written at Warning
  as `Breached-password screening weakened in Production: …`, and so is a failed probe. These lines are
  written only when the posture changed.
- **What it does when it fires.** `Mode` is `Enforce` (reject the password) or `Warn` (accept it and
  return an `X-Password-Warning` response header). Default `Enforce`.
- **What it does when the service is unreachable.** `FailOpen` is `true` by default, so the password is
  accepted. Set it to `false` to fail closed: the request is refused with
  `User.PasswordBreachCheckUnavailable`. A timeout (`TimeoutMs`) is treated like any other failure of the
  service. A client that disconnects while the check is in flight is not a failure of the service: the
  request stops before the password is written.
- **Where it applies.** All five flows that set a password: verify-first registration, registration by
  invitation, change-password, reset-password, and administrator user creation.
- *Configuration keys:* `Password:BreachedPasswordCheck:Enabled`, `:Mode`, `:FailOpen`,
  `:RejectThreshold`, `:TimeoutMs`.

### Password policy

| Rule | Shipped value | Configuration key |
|---|---|---|
| Minimum length | **8** (the class default is 8 too; the console permits 6–128) | `Password:MinimumLength` |
| Require uppercase | true | `Password:RequireUppercase` |
| Require lowercase | true | `Password:RequireLowercase` |
| Require digit | true | `Password:RequireDigit` |
| Require special character | true | `Password:RequireSpecialCharacter` |
| Which characters count as special | `!@#$%^&*()-_=+[]{}\|;:'",.<>?/\` | **hardcoded** |
| Banned substrings, case-insensitive | `password`, `123456`, `qwerty`, `abc123`, `letmein`, `admin`, `welcome`, `monkey`, `dragon`, `master`, `login` | **hardcoded** |
| Password history depth | **3** | `Password:HistoryCount` |

**The five composition rules are public.** `GET /api/v1/Platform/password-policy` returns the minimum
length and the four character-class switches anonymously, so the sign-up, invitation, reset and
change-password forms show a live checklist while the person types instead of learning the rules one
refusal at a time. Nothing else in this table or the lockout table below is disclosed; the banned
substrings, the breach check and the history check are judged only on submit. Each failed rule has its
own code: the first is the response's `code`, and when two or more fail, the `errors` array lists them all.

**Password history blocks four values, not three.** The check compares a candidate against the stored
history hashes *and* against the current password, so with `HistoryCount` at 3 a user cannot reuse any of
their last four passwords.

**There is no password expiry.** No login path evaluates password age. The `Password:ExpirationDays` key
was removed because nothing computed it. See section 19 for the column that survives it.

### Account lockout

| Protection | Value | Configuration key |
|---|---|---|
| Failed password attempts per timed lock | **5** | `Password:MaxFailedAttempts` |
| Lockout duration | **15 minutes** | `Password:LockoutDurationMinutes` |
| Consecutive failed passwords before the hard lock | **100** (10–100) | `Password:ConsecutiveFailureLimit` |
| Whether that limit is enforced | **Enforce** (or Legacy) | `Password:ConsecutiveFailureMode` |
| Failed two-factor attempts before lockout | 5 | **hardcoded** |
| Two-factor lockout duration | 15 minutes | **hardcoded** |
| Consecutive failed two-factor codes before the factor accepts none | **100** (the password's limit) | `Password:ConsecutiveFailureLimit` |

`Users.FailedLoginAttempts` counts **consecutive** wrong passwords, and one SQL `UPDATE` with an
`OUTPUT` clause counts each one, in this order: reaching the limit (or a row already hard-locked) locks
with **no expiry** (the *hard lock*); otherwise every 5th consecutive failure locks for 15 minutes (a
*timed lock*); otherwise a lock whose expiry has passed is returned to active. The count is **kept** when
a timed lock ends, so a guesser who waits gets 5 more tries per window and reaches the hard lock after 100,
instead of trying for ever (NIST SP 800-63B-4 §3.2.2). Deleted, inactive and pending accounts are not
counted, and nothing is ever counted against a live administrator's lock.

The three lock columns (`Status`, `FailedLoginAttempts`, `LockoutEndUtc`) tell the locks apart with no
schema change: an administrator's lock has a count of 0; a timed lock a count above 0 and an expiry ahead;
the hard lock a count above 0 and no expiry. `AccountLockState.Kind` is the one classifier every path
asks. Only five statements write those columns (the failure, the success, the clear after a reset or a
change, the lapse repair, and an administrator's status action); the whole-row user update does not,
so a profile edit can no longer write a stale lock back.

What lifts an automatic lock (timed or hard) and restarts the count: a sign-in that **proved the
password** (the password form, or its second step), a completed password reset, a successful password
change, or an administrator's Unlock, Lock or Activate. Never a session renewal (refresh, authorize, the
code exchange, userinfo, the organization set-up session), a provider sign-in, an emailed code, or a
recovery without the password. Those
renewals still work while the account holds an automatic lock — only an administrator's lock refuses
them — so strangers cannot sign the owner out of their devices. Under the hard lock a sign-in is answered
`User.AccountLockedResetRequired` (403), a provider sign-in too; under a timed lock,
`User.AccountLockedUntil`. The second step of a sign-in (`POST /auth/2fa/verify`) completes under the hard
lock only when the password opened its challenge. Each transition writes one log line (`account.locked`, `account.hard-locked`,
`account.unlocked`, `account.familiar-admitted`) with the account id and the count and never the address,
and the hard lock also writes the audit row `user.hard-locked`.

An account pending deletion is never locked: a lock its owner could not lift would outlast the grace
period. Its sign-in and its recovery (`POST /auth/deletion/recover`) are bounded by the per-address
ceiling below instead, checked before the password hash and answered with the generic invalid-credentials
error, and both read the real client address. `Password:ConsecutiveFailureMode` = `Legacy` is the hot
rollback for the first 16 days after the change: no new hard lock, a lapse restarts the count, and no
ceiling on pending deletions; an existing hard lock keeps its exits.

At **every** second-factor door the counter follows the same rule, and it is taken **before** the code is
checked: the sign-in second factor (`POST /auth/2fa/verify`), switching two-factor on and off
(`POST /auth/2fa/enable`, `POST /auth/2fa/disable`), the account-deletion recovery door
(`POST /auth/deletion/recover`), the email-verification code (`POST /auth/verify-email`) and the
organization ownership-transfer code. One conditional `UPDATE` counts the
attempt and, at the fifth, sets the lock; a locked factor matches nothing, so requests that arrive together
still get at most five codes checked. A correct sign-in code clears the counter in the same transaction that
consumes the challenge. The two constants live in `TwoFactorAuth.MaxFailedAttempts` and
`TwoFactorAuth.LockoutMinutes`.

The same statement caps the counter (X12): `(@Hard IS NULL OR FailedAttempts < @Hard)`, with `@Hard` the
password's `Password:ConsecutiveFailureLimit` (100; NULL under `Legacy`). A count at the limit matches
nothing, ever — at every door above that verifies a second factor, a pending one included, except the
recovery door below — and is answered
`TwoFactor.LockedAdminResetRequired` (403), never the timed `TwoFactor.LockedOut`. Only a correct code settles
the count, and none can be presented, so neither waiting nor a password reset lowers it. The reservation
whose count reaches the limit is the one transition: it writes one `two-factor.hard-locked` line and publishes
`UserHardLockedEvent` (factor `SecondFactor`), which records `user.hard-locked` and emails the owner and the
administrators who could reset the factor. The exit is a rebind: the owner resets the password by email, then
an administrator's reset (`POST /api/v1/users/{id}/two-factor/reset`), which answers
`TwoFactor.PasswordResetRequiredFirst` (403, nothing revoked) until `Users.LastPasswordChangeUtc` is later than
`TwoFactorAuth.ModifiedAt` — both stamped by the database's clock — or the owner's emergency script, whose
first lines state the same rule.

**Switching two-factor on and off are guarded twice more.** Setup, enable and disable first need a session
whose sign-in, or whose last proof of the person inside the session, is no older than
`TwoFactor:ReauthenticationMaxAgeMinutes` (default 15, hot), measured on the
session row the token's `sid` names — a refreshed token keeps its session, so refreshing does not make an old
sign-in recent; an older session, or a token with no session, is answered 403 `Auth.ReauthenticationRequired`
before anything is read or counted. The person then proves themself where they stand, in a small window, with
what a sign-in of the same account would ask for and nothing signed out (`auth/reauthentication`). What counts
past the sign-in is what that one proof proved, never what the session ever proved, so a stolen session and a
stolen password never pass for two factors. And the factor row and the account flag the sign-in gate reads
(`Users.IsTwoFactorEnabled`) change together, in one transaction of `ITwoFactorStateStore` — nothing else
writes the flag, so a stale copy of the user saved by an unrelated path can no longer switch two-factor off.
Disable accepts an authenticator code or a recovery code, signs out every other session and browser after the
commit, and emails the owner; enable emails the owner too (both only when email sending is on, `Email:Enabled`).
Enable is written only while the pending row still holds the secret the code was checked against, so of two
concurrent enables one wins and the other shows no codes.
An account's first factor also needs a code emailed to its confirmed address while
`Email:Enabled` is on (with email off nothing could deliver it, and the factor binds with the notice alone): it
is checked after the authenticator code,
under the same five-failure lock, and spent by the transaction that switches two-factor on — so a password alone no
longer binds an attacker's authenticator app.
A first passkey asks for the same code, and so does the next one of an ordinary account whose only factor is a
passkey (OI-358 B), with one exception (OI-280 PR B): within
`Passkeys:CodeSignInProofMinutes` (5 minutes by default, 1 to 15) of a proof by an emailed code — the sign-in by
code, or the code given in the proof window — that proof stands for it, and no second code is sent, except on an
account that holds a platform permission, which is asked for the code every time. The owner
accepted the price (D-S20-21): a session stolen within that time adds a passkey without the second code; a session
that has not yet proved the account's password must give it first, and one that has, nothing more.
The emailed code is bound and removed the same way (`email/enable`, `email/confirm`, `email/disable`): a recent
sign-in, one transaction for the row and the flag, and every other session signed out when it replaces an app or is
switched off. Replacing an authenticator app by the emailed code also needs a session that proved two factors;
replacing the emailed code by an app needs a code emailed for that purpose, or a recovery code. Neither
replacement can leave a row that names no factor: the bind and the swap are each one conditional statement, and the
database refuses such a row.
On the recovery door, a locked factor is refused (`TwoFactor.LockedOut`) without its code being checked, and
shown as it is, never masked as a wrong code. The consecutive-failure limit applies there too, with one exception (owner
decisions, X12): a deletion the account's own signed-in session asked for recovers under the timed lock alone
(`ReserveUnderTheTimedLockOnlyAsync`), about 96 guesses a day, since no way out of the hard lock reaches an
account waiting for deletion. A deletion asked through the public no-login page proved the mailbox alone and
recovers under the cap.

Since September 2026 that automatic lock is not absolute. A *familiar source* — a client address with a
successful sign-in for the account in the last 30 days, or a device holding a live session — may still sign in
while the lock stands: with the password under a timed or a hard lock, until the count passes the limit by a
further 5 (105 with the defaults), and with a provider under a timed lock only. A password success lifts the
lock; a provider success is admitted and lifts nothing. An administrator's lock (count 0) is never relaxed,
and a completed password reset never touches it. Independently, each client address is refused after the same
five wrong passwords against the account within one window, before the password is verified; refusals do not
extend the window.

**The email-unconfirmed check happens after password verification, deliberately** — checking it first
would let an attacker enumerate which addresses are registered.

### Sessions

**Sessions do not idle out.** A session ends when its refresh token expires (7 days), when the user logs
out, or when it is revoked. `Session:IdleTimeoutMinutes` exists in configuration and **no code reads
it**; the same is true of `Session:LifetimeHours`, `Session:ExtendOnActivity` and
`Session:ExtensionHours`. The real session lifetime is `Jwt:RefreshTokenLifetimeDays`.

**Out of the box there is no cap on concurrent sessions.** `Session:MaxConcurrentSessions` ships as `0`,
which means unlimited. Set it to a positive number to impose a cap. What happens at the cap depends on a
second key:

- `Session:TerminateOldestOnMax` = `true` (the default) — the least-recently-used sessions are ended and
  the new sign-in proceeds. Eviction runs *after* the new session row is written, so the current sign-in
  always survives.
- `Session:TerminateOldestOnMax` = `false` — the new sign-in is **refused** before any token is minted,
  and a failed login attempt is recorded.

Two further session keys are read and do work: `Session:TerminateSessionsOnPasswordChange` and
`Session:TerminateSessionsOnPasswordReset`, both `true`, both overridable per request.

### Token authentication: JWT with RS256

A JWT (JSON Web Token) is a signed, self-describing token: the API can trust its contents without a
database lookup because the signature covers them.

| Token type | What it is | Lifetime | Configuration key |
|---|---|---|---|
| **Access token** | A signed JWT carrying the user's identity and authority | **15 minutes** | `Jwt:AccessTokenLifetimeMinutes` |
| **Refresh token** | 32 random bytes, lowercase hex (64 characters). The server stores only a keyed hash of it | **7 days** | `Jwt:RefreshTokenLifetimeDays` |

**The refresh token is not a JWT and is not signed.** It is opaque random material, hashed with
HMAC-SHA256 (a hash-based message authentication code) before storage, so a database leak does not yield
usable tokens.

#### What the access token actually contains

| Claim | Contents | Present when |
|---|---|---|
| `sub` | User id | always |
| `email` | User email | always |
| `jti` | A new GUID per token | always |
| `iat` | Issued-at, Unix seconds | always |
| `name`, `given_name`, `family_name` | Display names | always |
| `sid` | Session id — **constant across refreshes** | when a session id is supplied |
| `locale`, `timezone`, `theme` | User preferences | when set on the user |
| `roles` | One claim per role code | per role |
| `permissions` | One claim per permission code | per permission |
| `org_perm` | One claim per organization permission, value `"{organizationId}:{code}"` | per organization membership permission |
| `exp`, `nbf`, `iss`, `aud` | Standard registered claims | always |

**The audience claim is not always the same value.** For a token minted through the authorization-code
flow, `aud` is the *application's* code. For every other path it is the platform default `Jwt:Audience`.
That matters: an application-scoped token does **not** validate through
`JwtTokenService.ValidateAccessToken`, which pins the platform audience.

#### Why RS256 (asymmetric) over HS256 (symmetric)?

```text
Symmetric (HS256):
  Same key to sign AND verify = must share secret with all verifiers

Asymmetric (RS256):
  Private key: Signs tokens (kept secret on auth server)
  Public key: Verifies tokens (safely distributed to any service)
  Result: Other services verify tokens without knowing the signing secret
```

The signing key is RSA-2048. The bearer handler pins the algorithm list to `RS256` only, so a token
presented with a different algorithm is rejected rather than downgraded. Clock skew tolerance is 60
seconds (`Jwt:ClockSkewSeconds`, restart-required).

#### Refresh-token rotation and reuse detection

**Refresh tokens rotate on every use by default** (`Jwt:RotateRefreshTokens`). The old token is marked
revoked with the reason `Rotated`, pointing at its replacement.

**Presenting a rotated token is treated as theft.** The system revokes every token the account holds,
publishes a reuse-detected event, and returns an error. A token revoked in *bulk* (for example by a
logout-everywhere) is deliberately **not** treated as reuse — it returns a plain "session ended" error —
because otherwise one stale tab would cascade into a full account revocation.

#### Revoking a token that has already been issued

An access token is valid until it expires, unless it is blacklisted. The blacklist supports three scopes:
a single token (`jti`), a whole session (`sid`), and every token a user holds issued before a given
instant.

**The blacklist is an in-process dictionary, backed by a database table.** It is written through a
channel and rehydrated from `RevokedTokens` **at startup**. There is no periodic re-read; the only timer
is a five-minute cleanup pass. The multi-instance consequence is stated in section 11.

### Sign-in by emailed code, and accounts without a password

**Every visitor sees two ways in: the password, and a six-digit code emailed to the address** (OI-215). Which
one comes first is the deployment's choice (`Registration:PasswordAtSignUp` off puts the code first), or the
way that last worked in that browser for that account (OI-358): kept with the account in the browser's own list,
after a sign-in only, so two people who share a browser never change each other's start. Before the code, only
what the visitor already knows decides the page: the options, their own click, and an add-only reason from the
proof window's way out, "sign in again". Nothing about the address — whether it has an account, a password, an app or
authority — changes the page, the answer, its timing class or the number of messages: the start sends one
message to every address, and only its kind differs (a sign-in code, the registration code, or a notice), seen
only by the mailbox's holder. After the code matched, the server names the next step.
**One exception, while passkeys run** (OI-280, D-S20-10): after the address and **Continue** (**Continue with email** in code mode), the page asks
whether the address holds a live passkey here (`POST auth/passkeys/lookup`). A holder whose passkey last worked
in that browser gets the passkey screen, and the code goes out only when chosen from its other ways. So does a
holder listed in that browser before its ways were kept, until its next sign-in, and every holder where the
passkey was asked for: by a door that answered `Auth.PasskeyRequired`, by an application (`mfa_passkey`), or by
"sign in again". Any other holder gets the next step with **Sign in with a passkey** under its main button
(OI-358), or the passkey screen when that step's code could not be sent; every other address —
unknown, without a passkey, or one the question could not answer in time — goes on to the next step, said nothing. The
price the owner accepted: anyone can learn whether an address holds a passkey here, at that question's own
limit per client address (20 a minute), and a penetration test that follows OWASP will report it. An address
without a passkey reads exactly as an unknown one, so nothing more is learnt. While passkeys are off, the
sentence above holds whole.

**Both starts classify the same way.** The registration's own start (`registration/start`, kept for API
clients) sends the sign-in code to an address that has an account, as the sign-in page's start does; its
answer keeps its shape. Both starts refuse while email is off (below), so a code is minted only while email is
on, and never for an account without a message to that account's mailbox: the code in a mailbox is always one
its holder can use.

**No code step while email is off.** With `Email:Enabled` off, both starts — `email-code/start` and
`registration/start` — refuse every address with `403 User.EmailCodeSignInUnavailable`, before the address is
normalized or classified (at `registration/start` a closed sign-up is checked first and keeps
`User.SelfRegistrationClosed`), and so do
the three steps that take a code — `email-code/verify`, `email-code/sign-in` and `email-code/recover` — before
any lookup and without charging an attempt. The registration's start reuses the sign-in page's refusal: the
same row, the same reason. Until this release it answered 200 with email off and stored a code nobody could
receive; a client that called it so now gets the 403. Sign-up needs email too: a development machine signs up with email on
(in Development the API writes the code each start sends to its log) or with a local mail sink.

**The guessing bound survives a new code.** A code has five tries, and an exhausted code is replaced by the
next start. On top of that, every wrong code at any step that checks one — the registration's verify and
completion included — counts against the address, under the pending row's lock, in a window that opens at the
first wrong code and lasts 24 hours. A new code never resets it. Once `Email:MaxWrongCodesPerDay` (default 20)
is reached, every code for that address is refused with `EmailVerification.WrongCodeLimitReached`, a right one
too, until the window passes; the password, a provider and "forgot password" stay open. The ceiling is the same
for every address, with an account or without, so it tells a guesser nothing about the address. The price,
accepted: whoever spends an address's twenty keeps a passwordless person on "forgot password" for a day.

**Confirming an address and deleting an account from the public page have a count of their own each** (OI-346).
Both take an emailed code without a sign-in, and both stop at `Email:MaxWrongCodesPerDay` wrong codes for one
account, over every code issued to it. The count is read from the codes' own rows, until 24 hours after each
expired, under a lock on the account that also holds the reservation of the attempt: codes that arrive together
cannot pass the number, and a new code does not reset it. A right code is refused too once the number is reached.
The confirmation answers with `EmailVerification.WrongCodeLimitReached`; the deletion keeps its one answer for
every refusal, and the log names the reason. Deleting from inside the app reads the deletion's count and stops at
twice the number, so nothing entered at the page can use up the app's part. The price: whoever spends an account's
number closes that one step for it for a day, while the password reset and the deletion inside the app stay open.

**The emailed code is a first factor only for an account without a password** (D-215-1). The session records
`EmailCode` for any sign-in the code opened, and adds `EmailCodeFirstFactor` (bit 128) when the account had
no password at that moment. That bit is a primary method, never proves a password, and has no `amr` value
(RFC 8176 has none for email). So an account without a password, signed in by code and finished with its
authenticator app, is two-factor: it manages its app and holds platform authority fully. A password account
that signs in by code for convenience holds `EmailCode` alone, so anything that needs a first factor asks for
its password — binding the authenticator app included: its setup and its enable refuse such a session with
`Auth.ReauthenticationRequired`, or the mailbox holder could bind an app and lock the owner's next password
sign-in behind a code the owner does not have.

**Full proof.** The sign-in by code does not finish for a password account that holds any platform permission,
or when the proof window's way out asked for full proof: the answer is `passwordRequired` and the ordinary
password sign-in continues it. The rule reads the platform claims, never `TwoFactor:EnforceForPlatformAdmins`:
keyed on the switch, a mailbox holder would reach an administrator whenever it is off.

**The waiver.** An account whose second factor is the emailed code is asked for no second step after a sign-in
by code — the code just proved that mailbox, as the provider waiver below — and the server writes one log line
under its own signal code with the account id only. An account with the authenticator app is still challenged.

**What this opens, stated plainly.** While email is on, whoever controls the mailbox of a password account
without an authenticator app can sign in without the password and without changing it. Before, the same
person needed the password reset, which changes the password and so is noticed. The owner accepted this
(D-215-2). Platform administrators **with a password** are excluded by the full-proof rule, and accounts with
the app still need it.

**A platform administrator without a password.** Such an account signs in by code, so its mailbox is its first
factor and its authenticator app its only second proof. With the app bound, the app is still asked. Three ways
lead to one that has neither a password nor the app:

1. platform authority granted to an account that has no password and no app;
2. the owner removes the password (allowed only with the app bound) and then switches the app off, which is
   refused only while `TwoFactor:EnforceForPlatformAdmins` is on;
3. another administrator resets the account's app, which checks that administrator's grants and the account's
   lock, never whether the account has a password.

Without the app, whoever holds the mailbox holds the account, and with `TwoFactor:EnforceForPlatformAdmins` on,
the code session is sent to enrol an app, which the mailbox holder can do. Wherever administrators without a
password exist: keep `TwoFactor:EnforceForPlatformAdmins` on (it refuses way 2), give such accounts the
authenticator app before the authority, and before resetting such an administrator's app, confirm who is
asking through a channel other than that mailbox.

**Proving the mailbox confirms the address and touches nothing else.** Three proofs do it for an account whose
address was not confirmed yet (one an administrator created, or a sign-up from before verify-first): a
sign-in by emailed code, a password set through the emailed reset link, and a Google or Apple sign-in whose
verified address is the account's own. All three go through one method
(`AuthenticationHelper.ConfirmAddressAsync`) and one statement that names no password column. A password the
account already has stays, with the change an administrator may have asked for at the first sign-in; a
platform administrator who signs in by code is therefore asked for that password too. What stays open, known
and accepted by the owner: an account that signed up before verify-first with someone else's address, and was
never confirmed, keeps the password it was made with.

**Removing a password** is the owner's own action, under six conditions: a recent sign-in that proved the
password (and the app when it is on — an emailed code never suffices); email on and the address confirmed; a
confirmation on the screen; an email and every other credential revoked, whatever the session setting says; and
an audit entry. A seventh holds for an account with any platform permission: its authenticator app must be
bound (`User.PasswordRemovalRequiresAuthenticatorApp`), so the mailbox alone never opens an account that
administers the platform. It is refused while the emailed code is the account's second factor. An account
without a password can come back from its deletion grace period by code (`email-code/recover`), with its app
when bound; the emailed code is spent only after the app's code was accepted.

### Two-factor authentication

**Two second factors exist: TOTP (time-based one-time password) from an authenticator app, and — as an
opt-in for an account without an app — a six-digit code emailed at each sign-in. Recovery codes stand behind
either.** There is no SMS second factor. An account has at most one of the two
(`CK_TwoFactorAuth_SingleFactor`), a factor row names at least one (`CK_TwoFactorAuth_HasFactor`), and binding
one replaces the other. The shared secret is encrypted at rest with the per-user key described below, and
recovery codes are hashed with Argon2id. The emailed code is stored only as a keyed hash under its own purpose
(`TwoFactorEmailCode`, scoped to the sign-in it was sent for), is emailed by the server itself when a sign-in
opens its challenge, once, and again only when the person asks — at most three per sign-in and ten a day per
account, the automatic send included — and has a five-failure lock of its own. A refused or failed automatic
send never fails the sign-in: the answer then carries no `twoFactorEmailCode`, and the page offers the send.
**No two-factor policy counts it**, because whoever holds the mailbox can also reset the password: a platform
administrator under `TwoFactor:EnforceForPlatformAdmins` needs the app, and a session finished with the emailed
code never counts as two-factor for a step-up or a policy.

**A provider sign-in and the emailed code.** After a Google or Apple sign-in, an account whose second factor is
the emailed code is asked for nothing more when the provider controls that account's own mailbox: the provider
verified the address, it is the account's address (compared after the usual trim and lower-casing, with no dot or
plus folding), and the provider runs that mailbox itself — `gmail.com` or `googlemail.com`; `icloud.com`,
`me.com`, `mac.com` or Apple's private relay. A Google token's `hd` claim is not enough: it says Google runs the
account's identity for that domain (Workspace, Cloud Identity), not its mail.
Otherwise (an outside address the provider checked once, or another address) the emailed code is the second step,
sent to the account's mailbox as after a password. An account with the authenticator app is challenged after a
provider as always. The waiver writes one log line, `two-factor.provider-mailbox-waived`, with the account and
the provider. Either way the session records what was proved — `ExternalIdentity` after a waiver,
`ExternalIdentity | EmailCode` after a code — the access token's `amr` is empty for both, and no policy counts
either. A verify-email link is never followed by an emailed code, and an account waiting for deletion recovered
through a provider still finishes with a recovery code.

**A TOTP code is accepted once (replay protection).** A code is checked against its own 30-second step and
one step either side, so it stays valid for about 90 seconds. The check reports the absolute step the code
matched (Unix seconds / 30), and every path that accepts a code claims that step with one conditional
`UPDATE` of `TwoFactorAuth.LastUsedTimeStep`: it settles the factor only while the step is **newer** than the
last one accepted. The same code presented again on another challenge — at the same instant or later — and an
older code after a newer one, match no row and answer `TwoFactor.CodeAlreadyUsed`; nothing is written, and the
attempt stays counted like any refused code. (On the challenge it already completed, a code finds that
challenge spent and answers `TwoFactor.ChallengeInvalid`, as before.) Sign-in claims the step inside the transaction
that consumes the challenge; switching two-factor off removes the factor only while the step is newer, in the
statement that removes it; account recovery claims it before the deletion request is cancelled; switching
two-factor on writes the enabling code's step in the same statement that enables the factor, so that code cannot
sign in afterwards. Only these statements of `TwoFactorStateStore` write the column (a pending secret that setup
replaces has it cleared: a new secret has no accepted code).

No setting relaxes the claim: a reused step is always refused, and each refusal is logged as a warning,
"Reused two-factor code rejected", which never contains the code. The rollout switch that could once let a
reused step through was removed with its branch; an incident is handled by deploying the previous API build.

**What it does not stop.** A phishing page that relays the code and uses it *before* the user does still
wins; only phishing-resistant sign-in closes that. On the recovery door, an account whose factor row is
switched off while the account still says two-factor is on is checked without a step claim (logged), because
the claim settles only an enabled factor.

### Rate limiting

**There are two independent limiters, in two processes, with different partition keys.** Reading them as
one list is the single most common misunderstanding of this system.

#### Auth API (in-process)

The API defines named policies and **no global limiter, by design** — a general policy was
removed because no endpoint used it. The three below are the ones the sign-in and token endpoints spend;
all three partition on the client IP address `IClientAddressResolver` resolves (the gateway's proven `X-Forwarded-For`, otherwise the socket address),
except the `token` requests whose client assertion verifies, which partition on their application (OI-178):
only such a request counts there, each assertion once, and a copy or an assertion that does not verify counts
on its address.

| Policy | Permits | Window | Queue limit | Configuration keys |
|---|---|---|---|---|
| `login` | **20** | 60 s | 0 | `RateLimiting:LoginPermitLimit`, `RateLimiting:LoginWindowSeconds` |
| `password-reset` | **10** | 60 s | 0 | `RateLimiting:PasswordResetPermitLimit`, `RateLimiting:PasswordResetWindowSeconds` |
| `token` | **300** | 60 s | 0 | `RateLimiting:TokenPermitLimit`, `RateLimiting:TokenWindowSeconds` |
| `token`, per application once its client assertion verifies (OI-178) | **3000** | 60 s | 0 | `RateLimiting:TokenApplicationPermitLimit`, `RateLimiting:TokenApplicationWindowSeconds` |

The `login` policy covers far more than sign-in. It is also applied to registration, external login,
forgot-password, every email-verification endpoint, the account-deletion request,
confirm and recover endpoints, two-factor verification and its emailed code (`verify/email-code`), the
confirmation of the emailed second factor (`email/confirm`), the two secret-management challenge endpoints,
the two anonymous invitation endpoints, and two endpoints on the users controller. **Those endpoints
therefore share one per-IP bucket**, which is worth knowing when a test or a script trips a 429 it did
not expect.

The `token` policy covers three endpoints: `POST /auth/token` and `POST /auth/revoke` (OI-171), and a
server-side application's sign-out from its server, `POST /auth/end-session/server` (OI-183). A server-side application
renews all of its users' tokens from one address, and nothing at any of them can be guessed, so they have
a budget of their own apart from the sign-in one.

**Not rate-limited at the API layer at all:** `POST /auth/refresh`,
`GET /auth/authorize`, and the two-factor setup, enable and disable endpoints —
except the ones that email a code: `email-code`, `email/enable` and `email/disable` take the
`two-factor-email-code` policy.

#### API Gateway (edge)

The gateway defines the policies below, plus two for sign-up (`register` and `registration-followup`), partitioning on the **socket** address rather than `X-Forwarded-For` —
it is the edge, and trusting the header there would let a caller pick a fresh partition per request.

| Policy | Permits | Window | Queue limit | Configuration key prefix (owned by the API) |
|---|---|---|---|---|
| Global limiter | 1,000 | 60 s | 100, oldest-first | `GatewayRateLimiting:Global*` |
| `auth` | 20 | 60 s | 0 | `GatewayRateLimiting:Auth*` |
| `token` | 300 | 60 s | 0 | `GatewayRateLimiting:Token*` (on `POST /auth/token`, `POST /auth/revoke` and `POST /auth/end-session/server` only) |
| `api` | 100 | 60 s | **10** | `GatewayRateLimiting:Api*` |
| `admin` | 120 | 60 s | 0 | `GatewayRateLimiting:Admin*` |

Those numbers live in **three** places that must agree — the settings registry default, the API's
`GatewayRateLimiting` section, and the gateway's own `RateLimiting` section. A parity test fails the
build if they drift, because drift is invisible at runtime: the console would display one limit while the
gateway enforced another.

#### Both hosts return the same 429

**Gateway and API rejections are the same problem.** Both set the status and a `Retry-After` header in
whole seconds, rounded up, and write no body of their own; the status-code pages write this one:

```json
{
  "title": "Too Many Requests",
  "status": 429,
  "detail": "Too many requests. Please try again later.",
  "instance": "/api/v1/auth/login",
  "code": "Http.RateLimited",
  "traceId": "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-00"
}
```

A 429 has a `title` and no `type`. There is no `retryAfter` member: **read the wait from the `Retry-After`
header.** When the limiter supplies no wait, the API sends 5 seconds and the gateway sends 60.
*In code:* the `OnRejected` callbacks, `Auth/Auth_API/Program.cs` lines 1018-1052 and
`Auth/API_Gateway/Program.cs` lines 334-374.

### Security headers

One middleware, shared by both hosts, writes these on every response.

| Header | Value | Overwrite behaviour |
|---|---|---|
| `X-Frame-Options` | `DENY` | always overwritten |
| `X-Content-Type-Options` | `nosniff` | always |
| `X-XSS-Protection` | `1; mode=block` | always |
| `Referrer-Policy` | `strict-origin-when-cross-origin` | always |
| `Content-Security-Policy` | `default-src 'self'; frame-ancestors 'none'` | **only when not already set** |
| `Permissions-Policy` | `geolocation=(), microphone=(), camera=()` | always |
| `Server`, `X-Powered-By` | removed | — |

Two conditions matter:

- **The CSP is never overwritten.** An endpoint that sets its own Content Security Policy wins. Endpoints
  that return HTML rely on this.
- **HSTS is applied only outside Development.** When it is applied: max-age 365 days, `includeSubDomains`,
  `preload`.

*In code:* `Auth/Auth.Shared/Http/SecurityHeadersMiddleware.cs`; `Auth/Auth_API/Program.cs` lines
889-898, 912-916.

### Cross-Origin Resource Sharing

CORS controls which browser origins may call the API. The policy provider rebuilds from **live**
configuration and caches by a fingerprint of the origin list plus the credentials flag, so changing
origins in the console takes effect without a restart.

- `Cors:AllowedOrigins` — the explicit origin list. Empty-string entries are treated as removal
  tombstones and dropped.
- `Cors:AllowCredentials` — shipped `true`.
- **Startup fails outside Development if the origin list is empty.**
- **`"*"` does not mean "allow everything".** It is treated as "not an explicit list", which outside
  Development yields a **deny-all** policy.

### Field-level encryption at rest

Three fields are encrypted in the database with a key that is unique per user: the TOTP secret, the phone
number, and the external provider's refresh token.

| Property | Value |
|---|---|
| Cipher | AES-256-GCM |
| Stored payload | `"v2:"` followed by Base64 of nonce ‖ tag ‖ ciphertext |
| Nonce / tag / key sizes | 12 / 16 / 32 bytes |
| Additional authenticated data | `"{purpose}:{userId}"` |
| Key wrapping | The per-user data encryption key (DEK) is itself protected by the Data Protection key ring |
| Unwrapped key cache | In-process, 15-minute sliding expiry |

**The additional authenticated data means a ciphertext fails closed if it is moved.** Copy an encrypted
value into another user's row, or another column, and decryption fails rather than returning the wrong
plaintext.

**SQL Server Always Encrypted is not used.** No column in the schema is declared `ENCRYPTED WITH`.
Protection is entirely application-side. A deployed connection string may carry
`Column Encryption Setting=Enabled`; that flag is inert here.

### Vulnerabilities mitigated

| Vulnerability | How AuthSystem addresses it |
|---|---|
| **SQL injection** | Parameterized queries via Dapper — user input is never concatenated into SQL |
| **XSS** (cross-site scripting) | Content Security Policy headers on both the API and the two SPAs; React escapes rendered text by default |
| **CSRF** (cross-site request forgery) | The API is token-authenticated: a browser sends a bearer token, not an ambient cookie, so classic CSRF does not apply to most of the API surface. The cookie-authenticated exceptions are the first-party refresh (a per-app `__Host-` cookie, `HttpOnly`, `Secure`, `SameSite=Strict`, host-only) and the SSO sign-out confirmation (`auth_idp`: `HttpOnly`, `Secure`, `SameSite=Lax`, host-only); password sign-in sets `auth_idp`. They are defended by SameSite plus an exact `Origin` allow-list, `IdentityProvider:FirstPartySpaOrigins`, separate from CORS: a refresh cookie is read only for a listed Origin, and every sign-in exit (`POST /auth/login` and the six others) as well as `end-session` and the cookie sign-out refuse any other browser Origin with 403 `Auth.FirstPartyOriginRequired`. **No anti-forgery token is issued or validated anywhere in this repository**; the Origin check is the mechanism. |
| **Brute force** | Two separate controls. **Rate limit:** 20 requests per 60 seconds per client IP on the `login` policy. **Account lockout:** every 5th consecutive failed password locks the account for 15 minutes — for strangers — and 100 in a row lock it until the password is reset; a source the account recently signed in from still may, and each address is capped at the same five on its own (see Account lockout). |
| **Session hijacking** | Refresh-token rotation with reuse detection; the identity-provider cookie is `HttpOnly` and `Secure`; the access token is never written to disk by either SPA |
| **Protocol downgrade** | HTTPS redirection always on; HSTS outside Development |

---

## 4. Identity-Provider Capabilities

**AuthSystem is already a working OAuth 2.0 authorization server.** This is shipped behaviour, not a
roadmap item: a third-party application can sign users in through it today.

**It is not yet an OpenID Connect (OIDC) provider, and this section does not claim it is.** It issues no
`id_token`, which is the one thing OIDC adds on top of OAuth 2.0. What it borrows from OIDC is the
discovery convention — the fixed `/.well-known/` paths described below — so that a client library can
find the token endpoint and the public signing key without being told. An OIDC client library pointed at
this system will complete the code exchange and then find no `id_token` waiting for it. The discovery
document is written to signal exactly that, and the omission is deliberate rather than an oversight.

### The flow

The only supported flow is **authorization code with PKCE** (Proof Key for Code Exchange). PKCE means the
client generates a random verifier, sends only its hash up front, and proves possession of the original
when redeeming the code — so an intercepted code is useless.

| Fact | Value | Hardcoded or configurable |
|---|---|---|
| Authorize endpoint | `GET /api/v1/auth/authorize`, anonymous, **no rate-limit policy** | — |
| Token endpoint | `POST /api/v1/auth/token`, anonymous, `login` rate-limit policy, form-encoded | — |
| Grants supported | `authorization_code`, `refresh_token` — anything else is refused | hardcoded |
| Client authentication | **none** for a public client (PKCE is mandatory); **private_key_jwt** with a sign-in key for a server-side application's code exchange and refresh, whose refresh tokens are then bound to the key (OI-171) | — |
| `response_type` accepted | `code` only | hardcoded |
| `code_challenge_method` accepted | **`S256` only** — `plain` is refused | hardcoded |
| Verifier / challenge format | `^[A-Za-z0-9\-._~]{43,128}$` | hardcoded |
| `state` maximum length | 512 characters | hardcoded |
| Authorization-code lifetime | **60 seconds** | `IdentityProvider:AuthorizationCodeLifetimeSeconds` |
| Code material | 32 random bytes written as 64 hex characters, stored as an HMAC-SHA256 hash | — |
| Code binding | application id, user id, the exact redirect URI, the challenge, the client IP | — |
| Code consumption | Atomic and single-use; a second attempt is logged as a replay | — |
| PKCE verification | Base64-URL of SHA-256 of the verifier, compared in constant time | — |

**Failures split into two kinds, deliberately.** An unknown or inactive `client_id`, or a redirect URI
that is not registered for that application, returns **400 without redirecting** — the system will not
bounce a user to an unverified location. Everything else redirects back to the registered URI with an
OAuth error code and the original `state`.

### Single sign-on across applications

After a successful sign-in the API sets a session cookie, and a later `/authorize` call for a *different*
application reuses it instead of prompting again.

| Property | Value |
|---|---|
| Cookie name | **`auth_idp`** (`IdentityProvider:IdpSessionCookieName`, restart-required) |
| `HttpOnly`, `Secure`, `SameSite` | `true`, `true`, `Lax` — all hardcoded |
| `Domain` | **not set** — the cookie is host-only and never a parent-domain cookie |
| Lifetime with «Stay signed in» | 7 days (`IdentityProvider:IdpSessionLifetimeDays`): a persistent cookie, and no inactivity limit |
| Lifetime without it (the default) | A browser session: the cookie has no expiry, so it ends when the browser closes; the session also ends after 30 minutes without use (`IdentityProvider:IdpBrowserSessionIdleMinutes`, 0 = no limit) and after 10 hours at most (`IdentityProvider:IdpBrowserSessionLifetimeHours`) |
| Who decides | The person, through the box, by default; a deployment's administrator may hide it and decide for everyone (`IdentityProvider:StaySignedInMode`: always a browser session, or always the ticked lifetime), for new sign-ins only |
| A new sign-in | Ends the IdP session the same browser held before, whoever it belonged to; the same person's refresh tokens born from it move to the new session first, only while that session is still live (with `IdentityProvider:ApplicationSessionsEndWithSsoSession` on, the default; with it off and single logout on, an application's chains move from a dead session too) |
| The platform apps' own sign-in, and an application's | Lasts as long as the IdP session it began with: once that session ends (signed out, replaced, past its maximum, or idle without the box), the next refresh is refused with `Auth.RefreshTokenRevoked`. Always for the console and the accounts app; for an application while `IdentityProvider:ApplicationSessionsEndWithSsoSession` is on (the default, OI-155 PR C). Each accepted refresh counts as a use of that session |
| Server-side record | An `IdpSessions` row storing only an HMAC-SHA256 hash of the token, whether it stays signed in (`IsPersistent`), and its last use (`LastActivityAt`) |
| Never in a response body | The token is `[JsonIgnore]`; only `FirstPartySessionResultFilter` moves it into the cookie, for every sign-in exit (`[IssuesFirstPartySession]`) |
| Who may set it | Every sign-in exit refuses a browser `Origin` outside `IdentityProvider:FirstPartySpaOrigins` once that list is filled (403 `Auth.FirstPartyOriginRequired`); requests with no `Origin` (server clients) pass |

**Step-up re-authentication is supported.** `prompt=login` forces a fresh sign-in at AuthSystem (an
external provider answers by its own session; see the
[integration guide](APPLICATION_INTEGRATION_GUIDE.md#asking-for-a-fresh-sign-in-promptlogin)); otherwise the
smaller of the application's own `ReauthenticationMaxAgeMinutes` and the request's `max_age` is compared
against the age of the session cookie. Step-up is evaluated **before** the application-entitlement check,
deliberately, so a stale cookie cannot be used to enumerate which applications a user may reach.

### Discovery

Three endpoints are unversioned and anonymous, because the OIDC specification requires fixed paths.

| Path | Returns |
|---|---|
| `GET /.well-known/openid-configuration` | The discovery document |
| `GET /.well-known/jwks.json` | The JSON Web Key Set — the public signing key |
| `GET /.well-known/public-key.pem` | The same key as PEM text |

The discovery document advertises exactly what is implemented:
`response_types_supported = ["code"]`, `grant_types_supported = ["authorization_code","refresh_token","client_credentials"]`,
`code_challenge_methods_supported = ["S256"]`, and
`token_endpoint_auth_methods_supported = ["none","private_key_jwt"]` (the second for machine clients' `client_credentials` grant and for a server-side application's `authorization_code` and `refresh_token` grants, each with a key of its own purpose, with `token_endpoint_auth_signing_alg_values_supported = ["ES256"]`). It does not claim an `id_token` signing algorithm and
does not advertise scopes, because neither is implemented.

**The key set publishes exactly one key.** See section 15 for what that means for rotation.

---

## 5. Authorization Model

### How an endpoint is gated

An endpoint declares the permission it needs as an attribute. That attribute is not a static policy — it
names one, and a policy provider builds the policy on demand for any name beginning with `Permission:`.

```text
[RequirePermission("users:read")]
   -> policy name "Permission:users:read"
      -> RequireAuthenticatedUser() + PermissionRequirement("users:read")
         -> handler reads the "permissions" claims off the JWT
```

**The check is claim-only for platform permissions — no database call.** The permissions are already in
the token.

### Wildcard semantics

Wildcards are **prefix matches**, and the boundary is a colon.

1. The literal permission `*` grants everything.
2. An exact match grants, case-insensitively.
3. A held permission ending in `:*` matches when the required code starts with that prefix followed by a
   colon, or equals the prefix exactly.

**So `crm:*` matches `crm:leads:read` and `crm`, but not `crmx:read`.** Mid-string wildcards such as
`a:*:c` are not supported.

**The trap this creates:** a namespaced grant such as `crm:users:*` does **not** satisfy `users:read`.
They are different prefixes.

### Organization scope

Organizations are a shipped bounded context with 26 use cases and 7 tables of their own.

- The token carries one `org_perm` claim per (organization, permission) pair, with the value
  `"{organizationId}:{code}"`, split on the first colon only.
- The fallback path fires only when the required code starts with `org:` **and** the request carries a
  route value naming the organization (`orgId`, else `id`).
- **When the token carries zero `org_perm` claims for that organization**, one live database lookup of the
  caller's membership permissions is attempted. This covers an organization created during the current
  session, whose permissions are not yet in the token. If the token carries *some* claims for that
  organization but not the required one, **no** lookup happens and the request is denied.
- Eight organization permission codes are in use: `org:update`, `org:members:read`,
  `org:members:manage`, `org:members:invite`, `org:apps:read`, `org:apps:manage`,
  `org:permissions:read`, `org:permissions:manage`.
- Three built-in membership roles exist: `org-owner` (holding `org:*`), `org-admin`, `org-member`.

### What a clean publish seeds

A clean database publish seeds **8 roles** — `super-admin`, `admin`, `user-manager`, `auditor`, `user`,
`org-owner`, `org-admin`, `org-member` — and a permission row for **every code the API enforces**, under
the global `*` and one wildcard per platform area (`users:*`, `roles:*`, `permissions:*`,
`applications:*`, `auditlogs:*`, `apikeys:*`, `webhookkeys:*`).

The built-in platform roles are granted by code in `18_PlatformPermissions.sql`:

- **`super-admin`** holds `*`. It alone holds `secrets.manage`, `system-settings:manage` and
  `privacy-policy:manage`; they are withheld from `admin` on purpose.
- **`admin`** holds the seven area wildcards, plus `organizations:read`, `organizations:manage`,
  `platform-settings:manage`, `notification-templates:*`, `notification-layouts:manage` and
  `privacy-policy:read`.
- **`user-manager`** holds `users:read`, `users:create`, `users:update`, `users:delete`, `users:manage`,
  `users:reset-two-factor` and `roles:read`, code by code and never `users:*`, which would add giving roles
  and permissions and destroying accounts; **`auditor`** holds `auditlogs:read` and
  `users:read` (not `auditlogs:export`); **`user`** holds nothing.

`PermissionSeedCoverageTests` keeps the two sides in step: every enforced code has a seeded row, every
seeded code other than a wildcard is enforced somewhere, and no seed deactivates a permission.

---

## 6. Data and Persistence

### The schema

**52 tables**, grouped into six folders in the database project.

| Group | Tables | What lives there |
|---|---:|---|
| `Authentication/` | 7 | Sessions, refresh tokens, login attempts, known devices, external logins |
| `Core/` | 11 | Users, roles, permissions, applications and their join tables |
| `Notifications/` | 6 | Notification types, templates, versions, translations, layouts, outbox |
| `Organizations/` | 7 | Organizations, memberships, invitations, ownership transfer |
| `Security/` | 16 | Audit logs, API keys, webhook keys, two-factor, authorization codes, deletion records, encryption keys |
| `System/` | 5 | Platform settings, privacy-policy versions and artifacts, settings overrides |
| **Total** | **52** | |

### Data access

**Dapper over hand-written SQL is the only data-access mechanism.** There is no object-relational mapper
(ORM) that generates queries, no change tracker, and no migrations engine. 39 of the 44 files in the
persistence folder use Dapper directly.

- **Six stored procedures are defined; only four are ever called.** The four that are:
  `sp_GetUserById`, `sp_GetUserByEmail`, `sp_CreateRefreshToken`, `sp_RevokeAllUserTokens`. They are
  invoked as `EXEC` text, never with `CommandType.StoredProcedure`. The other two —
  `sp_RevokeRefreshToken` and `sp_ValidateRefreshToken`, whose names suggest they are central — are
  called by nothing. Three more, which wrote the lock columns by rules the API no longer follows, left the
  project with X12 and are dropped from existing databases by the post-deployment script.
- **The SQL is SQL Server-specific.** Bracketed identifiers, `MERGE` upserts, `DATEADD`, and the four
  `EXEC` calls. Porting to another engine means rewriting all 38 repositories and the database project,
  not swapping an implementation.
- **The connection factory returns an already-open connection.** Calling `Open()` on it throws, and the
  failure surfaces as a confusing HTTP 400 rather than an obvious error.
  *In code:* `Auth/Auth.Infrastructure/Persistence/SqlConnectionFactory.cs` lines 22-24.
- **Sorting is allow-listed.** Every list endpoint takes `sortBy` and `sortDirection`, and the accepted
  field names are constants in the Domain layer. An unrecognized value returns 400 rather than reaching
  the SQL.

### Domain model shape

- 51 entity classes, of which **only 8 are aggregate roots**: `Application`, `NotificationLayout`,
  `NotificationTemplate`, `NotificationType`, `Organization`, `Permission`, `Role`, `User`.
- **Only 3 value objects** exist: `Email`, `PermissionCode`, `PhoneNumber`. Each has a private
  constructor, a validating `Create` factory returning `ErrorOr<T>`, and an unvalidated `From` factory
  used only when rehydrating from the database.
- 21 static error catalogs supply every domain error; handlers return them rather than throwing.

### How the schema is deployed

The database project is an SSDT project that builds to a **DACPAC** (data-tier application package) — a
single file describing the desired schema. Publishing it compares that description against the live
database and generates the change script.

**There are no rollback scripts.** Rolling back means restoring a backup.

**The seed is the current state, not a history.** The post-deployment script includes every file in
`dbo/Scripts/SeedData/`, and every insert is guarded by `IF NOT EXISTS`, so a fresh database reaches the
final state on its first publish and a repeat publish overwrites nothing. A change that an existing
database also needs ships as a temporary, dated upgrade script, deleted once every deployment has run
it. A database created before commit `8ae40fbe` must first be upgraded with the scripts as they were at
that commit. Both procedures are in `Auth/Auth_DB/README.md`.

---

## 7. Subsystems and Background Work

### Notifications

**All notification content lives in the database, not in resource files or code.** An administrator edits
templates in the console; nothing needs a redeploy to change an email.

| Fact | Value |
|---|---|
| Notification types seeded | **16** |
| Templates seeded | **15** — `welcome-email` is the one seeded type with **no** template |
| Translation rows | **105** (15 templates × 7 languages) |
| Layouts seeded | **1** |
| Template language | Liquid, rendered through the Fluid sandbox |
| Delivery | SMTP (Simple Mail Transfer Protocol) through MailKit |

**Sending is queued through an outbox by default.** `Notifications:UseOutbox` is `true`, so a handler
writes a row and returns; a background dispatcher claims a batch and sends it. The dispatcher polls every
30 seconds (`Notifications:PollIntervalSeconds`), claims 20 rows at a time
(`Notifications:BatchSize`), retries up to 5 times (`Notifications:MaxAttempts`) before dead-lettering,
and reclaims rows stuck for more than 5 minutes (`Notifications:StaleClaimMinutes`).

### Localization

**Seven languages, on both sides, and they are the same seven.** English, Arabic, Turkish, French,
Chinese, Urdu and Persian — codes `en`, `ar`, `tr`, `fr`, `zh`, `ur`, `fa`. Arabic, Urdu and Persian are
right-to-left.

The backend has four resource families — application messages, domain errors, middleware messages and
validation messages — each with one neutral English file plus six culture files. The language for a
response is chosen in this priority order: **query string → cookie → `Accept-Language` header → the
custom `X-Language` header.** A value naming a language the system does not support is ignored — the
provider declines it, the next source is tried, and the answer comes back in English if none of the four
names a supported language. No request is ever rejected for asking for a language that does not exist.

### Account deletion

A user-initiated deletion is a scheduled, recoverable process rather than an immediate purge: a grace
window (`AccountDeletion:GraceDays`, 30 days) during which the user can recover, a one-time-password
confirmation step, and then an irreversible execution by a background worker. Destroyed identifiers are
recorded as hashes in a reservation registry so a deleted address cannot immediately be re-registered by
someone else; the reservation window is derived from the longest-lived record keyed to that address.

**The key that hashes those identifiers is permanent.** Rotating it breaks the registry. Section 15 lists
it explicitly.

### System settings

**Configuration is layered, and part of it is live.** A database table of sparse overrides sits on top of
the configuration files, is loaded by a custom configuration provider, and is edited through the admin
console. Settings are consumed through `IOptionsSnapshot`/`IOptionsMonitor`, so most take effect without
a restart. A registry marks which fields require a restart and the console shows a pending-restart state
for them. Section 17 gives the full precedence chain and the restart-required list.

### Background services

Seven hosted services run inside the API process, and one inside the gateway.

| Service | What it does |
|---|---|
| `SystemSettingsRefreshService` | Re-reads the database settings layer on a 5-minute safety-net timer |
| `TokenRevocationBackgroundService` | Drains the revocation channel into the `RevokedTokens` table |
| `NotificationTemplateStartupCheck` | Verifies the seeded templates on startup |
| `NotificationOutboxDispatcher` | Claims and sends queued notifications |
| `EmailLogoRenditionStartupTask` | Prepares email-sized logo renditions |
| `EncryptionMigrationService` | One-shot re-encryption pass, only when explicitly enabled |
| `AccountDeletionWorker` | Executes deletions whose grace period has expired |
| `GatewayRuntimeSettingsPoller` *(gateway process)* | Pulls limits and CORS origins from the API |

---

## 8. Performance Architecture

**No benchmark, load test or profiling artifact exists in this repository.** The design decisions below
are real; any number attached to them would not be. This section states the decisions and their
mechanisms, not measured figures.

### 1. Dapper: direct SQL execution

Instead of a full ORM that generates SQL, AuthSystem uses **Dapper** — a micro-ORM that maps result rows
onto objects and leaves the SQL to you.

| Aspect | Full ORM (e.g. Entity Framework) | Dapper (micro-ORM) |
|--------|-----------------------------------|---------------------|
| Query execution | Auto-generated SQL, may be inefficient | Hand-written, explicit SQL |
| Memory overhead | Higher (object tracking, change detection) | Minimal (no tracking) |
| SQL control | Abstracted away | Full control |
| Complexity | Higher abstraction | Direct and transparent |

That table is the design rationale for the choice. **Entity Framework is not a dependency of this system
and appears nowhere in it** — it is named here only as the comparison baseline.

The cost of the choice is stated honestly in section 6: every query is SQL Server-specific, and there is
no engine portability.

### 2. Async/await: non-blocking operations

Every database call is asynchronous and accepts a `CancellationToken`. A request that is abandoned by the
client is cancelled rather than run to completion; the exception middleware recognizes that case and
writes no response.

### 3. Connection pooling

ADO.NET pools connections per connection string, so a repository call reuses an open physical connection
instead of paying a new handshake.

**Note the local convention:** `SqlConnectionFactory.CreateConnectionAsync` returns a connection that is
**already open**. Callers must not call `Open()` again.

### 4. In-memory caching

Caching is entirely in-process. There is no cache server and no distributed cache abstraction.

| Cache | What it holds | Expiry |
|---|---|---|
| Token blacklist | Revoked token, session and user entries | Each entry is kept as long as the tokens it covers can be accepted: a user-level entry 24 h 5 min past revocation (the longest access-token lifetime plus the largest clock skew), a session entry at least that long, a token entry until its exp plus 5 minutes; loaded from `RevokedTokens` before the server starts, re-read every 5 minutes, cleanup pass every 5 minutes |
| `TemplateCache` | Notification template and layout source, including "no such template" | 15-minute absolute ceiling, plus immediate eviction when a template is published |
| `FluidTemplateRenderer` parsed cache | Liquid templates already parsed, keyed by their exact source text | Bounded at 1,024 entries; no time expiry |
| `PolicyArtifactCache` | Rendered privacy-policy documents | No expiry at all — entries are replaced when a revision is published |
| Per-user key cache | Unwrapped data encryption keys | 15-minute sliding expiry |

**Permission checks are not cached, because they need no cache.** An endpoint permission check reads the
`permissions` claim off the already-validated token with no input/output at all. The one exception is the
organization fallback described in section 5, which performs a live database query per request when the
token carries no organization claims for that organization.

### Configuration is not simply "loaded at startup"

A database override layer sits on top of the files and is refreshed both on demand and on a 5-minute
timer, and most settings are read through snapshot interfaces. Section 17 gives the precedence chain and
names the settings that genuinely require a restart.

---

## 9. API Design & Patterns

### RESTful design

| Principle | Implementation |
|-----------|---------------|
| **Resources as nouns** | `/users`, `/roles` (not `/getUsers`) |
| **HTTP verbs for actions** | GET (read), POST (create), PUT (update), DELETE (remove) |
| **Stateless** | Each request carries all needed information — the bearer token |
| **Main URL shape** | `/api/v1/{resource}/{id}/{sub-resource}` |

**Three route families deliberately break that shape**, and a client author needs to know all three:

1. **Administration endpoints** sit under an extra segment: `/api/v1/admin/platform-settings`,
   `/api/v1/admin/system-settings`, `/api/v1/admin/Secrets`.
2. **The public privacy policy** is unversioned and outside `/api`: `/privacy`.
3. **Discovery endpoints** are unversioned by specification: `/.well-known/*`.

URL matching is case-insensitive, so `/api/v1/users` and `/api/v1/Users` reach the same action.

### Single responsibility per endpoint

```text
GET    /api/v1/users         -> List users
GET    /api/v1/users/{id}    -> Get one user
POST   /api/v1/users         -> Create user
PUT    /api/v1/users/{id}    -> Update user
DELETE /api/v1/users/{id}    -> Delete user
```

### API versioning

**One version exists: `v1`.** There is no v2 controller anywhere in the tree.

- Routes carry the version as a path segment. Every versioned controller's route template requires the
  literal segment, so **the URL is what actually selects the version**.
- Three version readers are registered — the URL segment, an `X-Api-Version` header, and an
  `api-version` query parameter — but the header and query readers cannot select a version on their own,
  because the route template demands the segment.
- The default version is `1.0`, assumed when unspecified, and the response reports supported versions.
- **Two controllers sit outside versioning entirely:** the discovery controller (declared version-neutral,
  because OIDC requires fixed paths) and the public policy controller (routed at `/privacy`).

### Database access isolation

Only repositories talk to the database, and only `Auth.Infrastructure` contains repositories.

```text
CORRECT:
Controller -> ISender -> MediatR handler -> Repository interface -> Repository -> Database

WRONG:
Controller -> Database (bypassing every layer)
Handler    -> Dapper directly (bypassing the repository)
```

---

## 10. Design Principles

### DRY (Don't Repeat Yourself)

Shared logic is centralized in reusable services. Password hashing exists in one place
(`Argon2PasswordHasher`) and is used by login, registration, API-key verification, recovery-code
verification and the step-up challenge. A bug fixed there is fixed everywhere.

### SOLID Principles

| Principle | Application in AuthSystem |
|-----------|--------------------------|
| **Single Responsibility** | One handler per use case — 190 of them, each in its own folder with its command and validator |
| **Open/Closed** | New external identity providers and notification channels are added by registering a new strategy in a keyed factory, with no change to the resolving code |
| **Liskov Substitution** | Repository implementations are substitutable behind their interfaces, which is what makes the handlers unit-testable with mocks. **It does not make the database engine substitutable** — every repository contains SQL Server-specific SQL |
| **Interface Segregation** | There are 38 repository interfaces, one for each entity type that is persisted on its own, so a handler depends on one narrow contract rather than a data-access god interface. **There is no separate read/write split** |
| **Dependency Inversion** | Interfaces are declared in `Auth.Domain` and `Auth.Application`; implementations live in `Auth.Infrastructure` and are wired by dependency injection at startup |

---

## 11. Deployment & Operations

> For the step-by-step production procedure — storage modes, IIS and shared hosting, the gateway, and
> bring-your-own-key migration — see
> [PRODUCTION_DEPLOYMENT_GUIDE.md](PRODUCTION_DEPLOYMENT_GUIDE.md).

### Technology requirements

Two rows below are verifiable from the repository. The rest are **suggested starting points, not measured
requirements** — nothing in this repository sizes the system.

| Component | Verified from source | Note |
|---|---|---|
| **.NET runtime** | .NET 10.0 | Every C# project targets `net10.0` |
| **SQL Server** | SQL Server 2019 or later | The database project targets the SQL Server 2019 schema provider |
| **Operating system** | Windows | The only hosting configuration present is IIS with `AspNetCoreModuleV2`. The `Dpapi` secret mode is Windows-only by construction; `PlainText` or `Certificate` would be required elsewhere |

| Component | Suggested starting point | Basis |
|---|---|---|
| RAM | 2 GB minimum, 4 GB+ comfortable | **Not measured.** No sizing exercise exists in this repository |
| CPU | 2 cores minimum, 4 cores+ comfortable | **Not measured** |
| Disk | 10 GB minimum, more with audit-log volume | **Not measured** |

### Deployment method

| Method | Status |
|---|---|
| **IIS on Windows, in-process hosting under `AspNetCoreModuleV2`** | The only method this repository configures |

**There is no container image, no compose file, no orchestration manifest and no managed-cloud publish
profile in this repository.**

Be careful with `web.config`, because the two halves of the product treat it differently. Neither .NET
application's `web.config` is in git — it is produced by `dotnet publish` and then edited on the server
to set the IIS hosting model to `inprocess` and the environment name to `Production`, and it is
deliberately ignored because the deployed copy carries secrets. The two SPAs are the opposite case:
their `web.config` files **are** tracked, under `apps/<app>/public/`, and the build copies each one into
that application's output folder.

**There is no continuous integration and no continuous delivery.** The workflows folder exists and is
empty. Deployment is Visual Studio "Publish" for the two .NET applications, a manual database publish,
and a manual file copy for the two SPAs.

### What is and is not in source control

This matters more than it sounds, because an operator who assumes "configuration is in git" loses
everything below.

| File | Tracked? |
|---|---|
| `Auth_API/appsettings.json`, `appsettings.Development.json` | **yes** |
| `API_Gateway/appsettings.json`, `appsettings.Development.json` | **yes** |
| Both SPAs' `public/web.config` and `.env.production` | **yes** |
| `appsettings.Production.json` (either process) | **no** — ignored |
| `web.config` (either .NET process) | **no** — ignored |
| `appsettings.*.local.json` | **no** — ignored |
| Publish profiles (`*.pubxml`), database publish profiles | **no** — ignored |

**A clean clone has no production configuration at all.** The ignored files are ignored because they hold
secrets: a deployed `Auth_API/web.config` carries the database connection string including its password,
the SMTP password and the Data Protection certificate password as literal environment-variable values.
Back those up out of band, encrypted.

### Horizontal scaling

The API can run as multiple instances behind a load balancer, but **three pieces of state are per-process
and must be handled explicitly.** These are prerequisites, not optimizations.

1. **The Data Protection key ring must be a shared folder.** `DataProtection:KeyPath` must point every
   instance — API and gateway — at the same directory. Instances that do not share it cannot read each
   other's protected values, including the encrypted secrets file and every per-user encryption key.
2. **Token revocation does not propagate between instances.** The blacklist is in-process and is
   rehydrated from the database only at startup. A logout handled by instance A is invisible to instance
   B until B restarts. Plan for it, or terminate sessions at the edge.
3. **Rate limits are per instance.** Both limiters are in-process fixed windows, so N instances multiply
   every configured limit by N. Divide the configured numbers by the instance count, or enforce limits at
   a shared edge.

Stateless in the ordinary sense still holds: any instance can validate any access token, because
validation needs only the public key.

### Database deployment

The procedure is manual, and every step is listed here so that nothing is hidden behind the word
"deploy". Run these from the repository root unless stated otherwise.

1. **Build the database project.** Open `Auth/Auth_DB/Auth_DB.sqlproj` in Visual Studio and build it, or
   build it with the SSDT tooling. Success looks like a `.dacpac` file appearing in the project's output
   folder.
2. **Publish the DACPAC** against the target database, from Visual Studio's Publish dialog or with the
   `SqlPackage` command-line tool. Success looks like a completed publish report naming the objects
   created or altered.
3. **The post-deployment script then runs automatically**, running every seed script in
   `dbo/Scripts/SeedData/` by include. You do not run these yourself.

Three things to know before you rely on this:

- **Nothing runs it for you.** There is no pipeline, no migration runner, and no startup-time schema
  check.
- **There are no rollback scripts.** Recovery from a bad publish is a database restore.
- **Four publish profiles exist and none of them is in git**, so the canonical target for a given
  environment is not recorded in this repository.

---

## 12. Monitoring & Observability

### Structured logging (Serilog)

Both processes use Serilog. Serilog captures structured properties internally, which is what makes the
logs queryable once a structured sink is attached.

**Both processes write plain text, not JSON.** Each sink uses an output template. No JSON formatter is
registered and no JSON formatting package is referenced by either project. A sink that renders JSON can
be swapped in, but nothing in this repository does so.

| Configuration | Auth API | API Gateway |
|---|---|---|
| **Output format** | Plain text via output template | Plain text via output template |
| **Sinks** | Console + rolling file | Console + rolling file |
| **Rolling interval** | Daily | Daily |
| **Retention** | `retainedFileCountLimit: 30` — the last **30 files**, about 100 MB each at most, so a busy day takes several | `retainedFileCountLimit: 30` — the last **30 files**, about 100 MB each at most, so a busy day takes several |
| **Enrichment** | `FromLogContext`, `WithMachineName`, `WithThreadId` | `FromLogContext`, `WithMachineName`, `WithThreadId` |
| **Configured log path** | `Logs/auth-api-.log` | `logs/gateway-.log` |

Serilog appends the date to the stem, so the files on disk are named `auth-api-20260815.log` and so on.

**Both paths are relative.** The base is the process content root, which under IIS in-process hosting is
the deployed application folder. This repository cannot state a physical server path; to find it, look at
the application's physical path in IIS and append the configured folder.

Only the four Serilog minimum-level keys are editable from the console and take effect immediately. Sinks
and enrichers are built once at startup.

### Health checks

**There are four health endpoints across the two processes, and the database check is not on `/health`.**

| Host | Path | Checks run | Status on failure |
|---|---|---|---|
| Auth API | `/health` | `self` — the process is running | — (always healthy) |
| Auth API | `/ready` | `database` (SQL Server, 5-second timeout), `signing-key`, `revocation` (the token revocation list was loaded at startup) and `retention-sweep` (`Degraded` when no retention sweep has succeeded in this process for a day plus one poll plus an hour; a younger process is Healthy whatever its sweep did) | `Degraded` / **`Unhealthy`** |
| API Gateway | `/health` | `self` — the process is running | — |
| API Gateway | `/ready` | `auth-api` — an HTTP probe against the API's `/ready` | Unhealthy |

Use `/health` for a load-balancer liveness probe and `/ready` for readiness. The response body is the
same shape on both hosts:

```json
{
  "status": "Healthy",
  "totalDurationMs": 12.3,
  "checks": [
    { "name": "database", "status": "Healthy", "durationMs": 4.1, "tags": ["ready"] }
  ]
}
```

An `error` field appears only when error details are enabled — in Development, or when
`HealthChecks:ExposeErrorDetails` is `true`. That flag is read per request, so it can be toggled live.

**All four endpoints are reachable only by addressing their process directly.** They are exempt from
gateway-token validation but are not in the gateway's route allowlist.

### Correlation IDs

**The gateway stamps `X-Correlation-ID` on every proxied request** — note the capitalized `ID` — reusing
the caller's value if one was supplied, otherwise minting a new GUID. It includes that value in its own
request log line.

**The Auth API does not attach it to anything.** There is no correlation middleware and no Serilog
enricher for it in the API. The only place the API uses the value is when an unhandled exception occurs:
it is echoed back in the error response body. It does not reach the API's own log lines, and
`AuditLogs.CorrelationId` **is not a column** — the repository hardcodes null for it.

**End-to-end tracing across the two processes is therefore not wired up today.** Treat this as a gap, not
a feature.

### Application performance monitoring

Serilog's structured properties are compatible with the usual application performance monitoring (APM)
destinations, once a suitable sink is added:

- **Application Insights** (Azure)
- **Elastic Stack** (ELK)
- **Seq** (structured log server)
- **Grafana + Loki** (open source)

None of these is configured in this repository.

---

## 13. Disaster Recovery & Business Continuity

### Backup strategy

| Component | Backup method | Frequency | Retention |
|-----------|--------------|-----------|-----------|
| **Database** | SQL Server full + differential backup | Full: daily; differential: every 6 hours | 30 days |
| **Configuration** | **Manual, out of band.** Only the base and Development `appsettings` files are in git. `appsettings.Production.json`, both `web.config` files, `appsettings.*.local.json` and every publish profile are deliberately git-ignored because they hold secrets — nothing in the repository backs them up for you | On every change | Indefinite, encrypted |
| **Secret store** | The encrypted `secrets.dpapi` file plus the Data Protection key ring, plus the `.pfx` in Certificate mode; or `appsettings.Production.json` in PlainText mode. The file holds the whole HMAC keyring (every key, its dates, which one issues) and the signing keyring (S12) | After every key change: each HMAC keyring stage, promote, reinstate, retire or emergency rotation; each signing keyring stage, promote, retire or emergency; and each gateway import | Keep each copy taken after a keyring change until every *Verifies until* and *Accepted until* date in the keyring panels has passed: an older copy may lack the key that credentials issued since are fingerprinted under. Destroy every copy older than a signing key promote once its window has passed: it still holds the demoted private key. See also the permanence note in section 15 |
| **Audit logs** | Database backup, plus optional CSV export from the console | Daily | Per compliance requirement (typically 1–7 years) |

### Recovery objectives (recommended targets)

These are targets to agree with the business, not measured capabilities of this system.

| Metric | Target | Description |
|--------|--------|-------------|
| **RPO** (Recovery Point Objective) | 6 hours | Maximum acceptable data loss |
| **RTO** (Recovery Time Objective) | 1 hour | Maximum acceptable downtime |

### Incident response

1. **Detection** — alerts on failed-authentication spikes, rate-limit rejections, or health-check
   failures. Nothing in this repository raises these alerts; they must be built on the log stream.
2. **Containment** — account lockout, token blacklisting, session revocation, tightening rate limits from
   the console.
3. **Investigation** — the gateway's request log carries `X-Correlation-ID`; the API's does not, so
   correlate by timestamp, user id and path when tracing into the API.
4. **Recovery** — database restore, key rotation (section 15), forced password reset.
5. **Post-incident** — audit-log review, root-cause analysis, policy updates.

---

## 14. Integration Capabilities

### Current integration points

| Integration | Method | Status |
|-------------|--------|--------|
| **The two web applications** | The typed API client, bearer tokens, and the identity-provider session cookie | Shipped |
| **REST API consumers** | Bearer JWT | Shipped |
| **Third-party applications (single sign-on)** | Authorization code with PKCE, discovery and JWKS — see section 4 | Shipped |
| **Google sign-in** | The applications' own button and Google's authorization-code method with PKCE: the API exchanges the code with the client secret (`POST /api/v1/auth/external/google/code`, first-party `Origin` only), then validates Google's ID token; unverified provider emails are rejected; no Google script runs in the applications | Shipped, **disabled by default** (`ExternalAuth:Google:Enabled`); needs the client id, the client secret and the two `/google-callback.html` redirect URIs at Google |
| **Apple sign-in** | Apple ID-token validation, issuer pinned, key set cached 24 hours | Implemented, **disabled by default** (`ExternalAuth:Apple:Enabled`) |
| **Service-to-service** | API keys, sent in the `X-Api-Key` header | Shipped |
| **Webhook callers** | Webhook keys, sent as a `?whk=` query parameter | Shipped |
| **.NET client library** | `Auth.Sdk` — see the honest note below | Ships in the solution, referenced by nothing |

### The SDK, stated honestly

`Auth.Sdk` builds a package named `AuthSystem.Sdk` version 1.0.0 that gives a third-party .NET
application three authentication schemes and a permission attribute. It is in the solution and **no
project references it**; there is no package manifest, no pack target, and no publishing configuration.

It also carries a defect worth knowing before adopting it: **it adds the `X-Gateway-Token` header
twice** — once when the named HTTP client is registered and again on the resolved client. A two-value
header can never match the middleware's single-value comparison, so every SDK call through a
token-validating gateway is rejected with **403**. Separately, the SDK attaches only the gateway token
and never an `Authorization` header, while the API-key and webhook-key `validate` endpoints require an
authenticated caller with a permission.

### Future integration roadmap

These are **not built**. Nothing below exists in the repository today.

| Integration | Description | Priority |
|-------------|-------------|----------|
| **LDAP / Active Directory** | Sync users from corporate directories | High |
| **SAML 2.0** | Enterprise SSO federation | Medium |
| **Outbound webhook notifications** | Push events to external systems | Medium |
| **Azure AD / Entra ID** | External identity provider integration | Medium |

On outbound events specifically: an integration-event abstraction exists, but its only implementation is
a no-op. **Nothing leaves the process.** See section 19.

### API keys and webhook keys

Both are long random values with an environment-tagged prefix, created and revoked from the console, and
both can be revoked at any time. **They are hashed differently, and the difference is deliberate.**

| | API key | Webhook key |
|---|---|---|
| Prefixes | `ak_prod_`, `ak_stag_`, `ak_dev_`, `ak_` | `wk_prod_`, `wk_stag_`, `wk_dev_`, `wk_` |
| Hash | **Argon2id** — same treatment as a password | **HMAC-SHA256**, deterministic |
| Why | Verification tries candidates fetched by prefix, so a slow hash is affordable | A deterministic hash allows lookup by value in one query |
| Scopes | Yes — each key joins to a set of permissions | **None** — webhook keys have no scope concept |
| Extra field | — | `TargetUrl` |
| Transport | `X-Api-Key` header | `?whk=` query parameter |

**Audit coverage is partial, and the gap is worth stating.** Creating and revoking an API key each write
an audit entry. **Using** one does not — validation updates the key's last-used timestamp and writes no
audit row. Creating or revoking a **webhook** key writes no audit entry at all, because its events have
no handler.

**Per-key rate limits are stored but never enforced.** See section 19.

---

## 15. Secret Management & Key Rotation

This section is the single home for storage modes, key material, provisioning and rotation. Nothing about
keys is described anywhere else in this document.

### The three storage modes

**There are exactly three modes**, selected by `SecretManagement:StorageMode`:

| Mode | Where secrets live | When to use it |
|---|---|---|
| **`PlainText`** | In the configuration file named by `SecretManagement:PlainTextTargetFile` | Development; and the only option on a non-Windows host |
| **`Certificate`** | Encrypted in `secrets.dpapi`, protected by an X.509 certificate you own | Shared hosting, and any server you may need to migrate — the certificate travels with you |
| **`Dpapi`** | Encrypted by the Windows Data Protection API, which ties the ciphertext to the machine or account | A single fixed Windows server |

DPAPI is Windows' built-in Data Protection API: it encrypts data so that only the same machine, or the
same user account, can decrypt it.

**The shipped defaults differ by file, and the difference trips people up.** The settings class default is
`PlainText`. The base `appsettings.json` sets **`Certificate`** for both processes. The Development file
explicitly sets **`PlainText`**, with a comment calling that the actual contract for Development.

**In Certificate mode, a missing certificate is fatal outside Development.** The process refuses to start.
Inside Development it falls back to PlainText with a warning.

### Where key material lives

| What | Configuration key | Default when unset |
|---|---|---|
| Encrypted secrets file | `SecretManagement:SecretFilePath` | `%LOCALAPPDATA%\AuthSystem\Secrets\secrets.dpapi` |
| Data Protection key ring | `DataProtection:KeyPath` | `%ProgramData%\AuthSystem\Keys` |
| Protecting certificate | `DataProtection:Certificate:PfxPath`, or `:Thumbprint` to load from the Windows store | none — Certificate mode fails without one |
| Certificate password | The environment variable named by `DataProtection:Certificate:PasswordEnvironmentVariable`, default `AUTH_DP_CERT_PASSWORD` | — |
| Superseded certificates | `DataProtection:Certificate:AdditionalPfxPaths` — kept so old key-ring entries stay readable after rotation | `[]` |

**Point the API and the gateway at the same key ring folder.** Both use the Data Protection application
name `AuthSystem`, and both must be able to read the same protected values.

### The secrets that must exist or the process will not start

| Secret | Configuration key | Rotatable? |
|---|---|---|
| JWT signing key (RSA private key, PEM) | `Jwt:PrivateKeyPem` | Rotatable |
| Refresh-token HMAC key | `Jwt:RefreshTokenHmacKeyPlain` | Rotatable |
| Gateway token (API side) | `Gateway:ExpectedToken` | Rotatable |
| Account-deletion identifier HMAC key | `AccountDeletion:IdentifierHmacKeyPlain` | **PERMANENT — never rotate** |
| Gateway token (gateway side) | `Gateway:Token` | Rotatable |

**The account-deletion identifier key is permanent.** Every reservation in the deletion registry is a hash
computed under it. Rotate it and the registry can no longer recognize a destroyed identifier, which means
a deleted email address becomes re-registerable before its reservation window has run out. Back it up;
never regenerate it.

Four further keys are secret-managed but not startup-required: `ExternalAuth:Apple:PrivateKeyPem` (the
Apple `.p8` signing key), the SMTP password `Email:Password`, Google's client secret
`ExternalAuth:Google:ClientSecret`, and Cloudflare's Turnstile secret `BotDefense:TurnstileSecret`.

**A startup guard refuses to boot if any crown-jewel secret is present in plaintext Production
configuration.** It checks `Jwt:PrivateKeyPem`, `Jwt:PrivateKeyPath` (a plaintext key file),
`Jwt:RefreshTokenHmacKeyPlain`, `AccountDeletion:IdentifierHmacKeyPlain`,
`ExternalAuth:Apple:PrivateKeyPem`, `ExternalAuth:Google:ClientSecret` and `BotDefense:TurnstileSecret`, and
it runs *before* the secret provider is layered.

**Vendor-issued secrets are transcribed, never generated (S13).** The Turnstile secret is issued by
Cloudflare for the deployment's widget, like Google's client secret by Google: the system cannot mint a
correct one, so `KeyMaterialGenerator` never generates it and `RequiredSecretsRegistry.VendorIssued`
lists it apart from the startup-required keys. An administrator sets it with
`PUT /api/v1/admin/Secrets/turnstile-secret` (and removes it with `DELETE`); it is stored as
`TurnstileSecretKey` and reaches the bot check as `BotDefense:TurnstileSecret` after the next restart,
because the secret provider loads once. In Production one of Cloudflare's published testing secrets is
refused at the endpoint, and a testing sitekey by the settings validator; the posture reports either in
use as Critical. With neither key set the bot check is Unconfigured and refuses nothing, which the
posture's `bot.keys-missing` says (Critical in Production while the mode is not Off). With one key
missing, or a testing key in Production, it is Misconfigured, and `BotDefense:FailMode` decides what
Enforce does
([PRODUCTION_DEPLOYMENT_GUIDE.md](PRODUCTION_DEPLOYMENT_GUIDE.md#u-the-bot-check-cloudflare-turnstile-botdefense)).

### Provisioning

- **`SecretManagement:AutoGenerateKeys` is `true` by default**, and generation happens only when the
  secrets file does not exist. Generated sizes: RSA 2048; HMAC key, gateway token and pepper 32 bytes
  each.
- **Set it to `false` after the first successful startup**, so that a missing secret fails loudly instead
  of being silently regenerated — a silent regeneration invalidates every outstanding token.
- **With it `true`, generation still never replaces a key that live data depends on.** Outside
  Development, every generation path (plain text, first start, identifier-key top-up, pepper) counts the
  rows written under the key it would replace before anything is written, and refuses to start if there
  are any: a lost secrets file on a used system is no longer taken for a first start. The seeded System
  user and administrator are not such rows, so a brand-new database generates. An unreadable database
  refuses too. Development generates with a Warning. The deliberate way past a refusal, when no backup
  exists, is `AUTH_ALLOW_KEY_REGENERATION` set to today's UTC date, honoured on that date only
  ([PRODUCTION_DEPLOYMENT_GUIDE.md §D.1](PRODUCTION_DEPLOYMENT_GUIDE.md#d1-startup-refusals-about-key-material)).
- **The signing key and the gateway token are checked at boot.** The winning signing-key source must hold
  a private RSA key of at least 2048 bits, no source at all refuses (it used to mean an unsaved random
  key), and outside Development a `Jwt:PrivateKeyPath` without a file refuses instead of falling through.
  A gateway token shorter than 16 characters refuses. `/ready` signs and validates a probe token rather
  than reading the public key, which a public-only key still exports.
- **Bring your own keys** by importing them through the administration endpoints below (Certificate and
  Dpapi modes) or by writing them into `appsettings.Production.json` (PlainText mode). This is what makes
  a server migration possible without logging every user out. See
  [PRODUCTION_DEPLOYMENT_GUIDE.md §F — Provision your own keys (BYOK)](PRODUCTION_DEPLOYMENT_GUIDE.md#f-provision-your-own-keys-byok--painless-migration).

### The step-up confirmation that guards destructive operations

**Every generate and import operation requires a second confirmation from the same administrator.** It
is easy to miss when reading the endpoint list, because the confirmation is a separate pair of calls
rather than a field on the operation itself.

| Property | Value |
|---|---|
| The code | 6 numeric digits, Argon2id-hashed, emailed to the requesting administrator |
| Code entry window | `Email:OtpExpirationMinutes` (class default 15, shipped 5) |
| Maximum attempts | **5**, hardcoded. The attempt is claimed by a conditional database update *before* the hash is verified, so slow hashing cannot be used to buy extra guesses |
| Approval window after verifying | **5 minutes**, hardcoded and deliberately not configurable |
| What the approval is bound to | The requesting administrator, the exact operation, and a SHA-256 hash of the payload. All three are re-checked when it is spent |
| Reuse | Single-use, consumed by a conditional update |
| Error messages | Unknown id, wrong owner, wrong code, expired and exhausted all return the *same* error |
| Issuance throttle | 3 challenges per 60 seconds per administrator |

Every secrets endpoint also carries `[RequirePermission("secrets.manage")]`, and the whole controller is
gated by `SecretManagement:EnableAdminApi`.

### What rotation actually does

**There is exactly one active RSA signing key at a time.** There is no key list, no dual-key window, and
the key set publishes a single entry. Validation pins that one key.

**Rotating the RSA key invalidates every access token already issued.** Holders must refresh. Because
access tokens live 15 minutes, the blast radius is one 15-minute window, not seven days.

**Refresh tokens are unaffected by RSA rotation.** They are random values hashed with HMAC-SHA256, not
signed with the RSA key. Only an emergency rotation of the *HMAC* key invalidates them (and
`generate/hmac` and `import/hmac`, which are emergencies); a routine rotation through the HMAC keyring
(stage a key, then promote it) keeps every refresh token working through the old key's overlap
window. See *Rotating the HMAC key without signing anyone out* in the deployment guide.

### How to rotate, step by step

Every step below is an HTTP call to the administration API. Run them against your deployed API host, as
an administrator holding `secrets.manage`, with `SecretManagement:EnableAdminApi` set to `true`.

1. **Request a challenge.** `POST /api/v1/admin/Secrets/challenges` — name the operation you intend.
   Success: a challenge id in the response, and a 6-digit code arrives in that administrator's inbox.
2. **Verify the challenge.** `POST /api/v1/admin/Secrets/challenges/{id}/verify` with the code. Success:
   a confirmation that the challenge is approved. **You now have 5 minutes.**
3. **Perform the operation.** One of `POST .../generate/rsa`, `.../generate/hmac`,
   `.../generate/gateway-token`, `.../import/rsa`, `.../import/hmac`, `.../import/gateway-token`.
   Success: the response confirms the new material was stored. For the HMAC key, use the keyring
   instead (`keyring/hmac/stage`, then `keyring/hmac/promote`): `generate/hmac` and `import/hmac`
   sign everyone out. For the signing key, use the signing keyring (`keyring/rsa/stage`, a restart of
   the API, then `keyring/rsa/promote` 24 hours later): `generate/rsa` and `import/rsa` are its
   emergency, effective at the restart, and every token the old key signed is refused from then on.
4. **Verify the result.** Fetch `GET /.well-known/jwks.json` and confirm the published key changed (after
   a signing keyring promote, the new key is listed first and the previous one after it for about a
   day). Then sign in once and confirm you receive a working token.

**One command-line escape hatch exists** for the case where the API cannot start. Run it from the
`Auth/Auth_API` directory; it prints an encrypted value and exits without starting the server:

```bash
dotnet run -- --generate-rsa-key
```

The HMAC key has no such flag: the secrets file's generator provisions it, and the setting the old
`--generate-hmac-key` output was meant for, `Jwt:RefreshTokenEncryptedKey`, no longer exists.

### External secret managers are not supported

**No external secret manager is integrated, and none can be configured.** The three modes above are the
complete list. Integrating a vault would require writing a new configuration provider; none exists today.

---

## 16. Testing

### What is tested today

**There is one backend test project and one frontend test setup.** Both are unit-level.

| Backend | Value |
|---|---|
| Project | `Auth/Auth_API.Tests` — the only test project in the solution |
| Framework | xunit 2.9.3, with Moq 4.20.72 and FluentAssertions 8.11.0 |
| Source files | **176** `.cs` files, of which **171** contain test cases |
| Test attributes | **1,412** `[Fact]` and **68** `[Theory]`, fed by **241** `[InlineData]` rows and **2** `[MemberData]` sources |

| Frontend | Value |
|---|---|
| Unit runner | Vitest with jsdom and Testing Library |
| Unit test files | **40** |
| Unit test cases | **276** `it()` / `test()` calls counted in source |
| End-to-end runner | Playwright |
| End-to-end spec files | **5** |

### What is not tested

Stating this plainly matters more than the counts.

- **There is no database in the backend test project.** No test opens a SQL connection.
- **There is no HTTP host harness.** No test spins up the API and issues a request.
- **There are therefore no integration tests** in the usual sense. Repository SQL is exercised by parsing
  the repository source text and the database project's scripts, not by executing queries.
- **There are no load tests and no performance tests.** No load-testing tool or script exists anywhere in
  the repository.

### Guard tests worth knowing about

Several tests exist to fail the build on a *class* of drift rather than to test one handler. An architect
evaluating maintainability should know these exist:

| Guard | What it locks down |
|---|---|
| Gateway route coverage | Every controller prefix must have a gateway route, or the whole feature 404s |
| Gateway rate-limit parity | The same limit lives in three files and they must agree |
| System-settings apply coverage | A value saved in the console must materialize on its exact configuration key |
| Required-secrets coverage | Both secret generators must provision every required secret |
| Localization baseline parity | Every culture carries the same keys *and* the same format placeholders |
| Domain-error resource coverage | Every domain error code has a translation entry |
| User hard-delete SQL | Parses the schema for foreign keys, so a new table referencing users fails the build unless the purge covers it |
| Post-deployment script composition | Every included seed script must end with its own batch separator |

### Coverage

**No coverage percentage is enforced anywhere, and none can be quoted.** A coverage collector is
referenced by the test project, but there is no threshold, no report task, and no pipeline to check its
output. The workflows folder is empty. Any coverage figure in older documentation was an aspiration, not
a measurement.

### Running the tests

Backend, from the `Auth/` directory. Success looks like a summary line reporting zero failures:

```bash
dotnet test
```

Frontend unit tests, from the `Auth_UI/` directory. Success looks like every test file reported as
passed:

```bash
pnpm test
```

End-to-end tests, from the `Auth_UI/` directory. These need the `DEV_HTTPS_CERT` and `DEV_HTTPS_KEY`
environment variables set, Playwright browsers installed with `pnpm exec playwright install`, and — for
two of the five specs — the API running with seeded credentials:

```bash
pnpm e2e
```

### Manual security checklist

The following is a **manual** review checklist, not automated coverage. Nothing in the repository runs it.

- [ ] SQL injection attempts on all input fields
- [ ] XSS payload testing on all text inputs
- [ ] Rate-limit enforcement verification, on both the API and the gateway
- [ ] Token expiration and blacklisting
- [ ] Permission escalation attempts, including wildcard prefix edge cases
- [ ] Brute-force lockout verification
- [ ] Session fixation testing
- [ ] Gateway-token bypass attempts against the API directly

---

## 17. Configuration Reference

### Where a value can come from

.NET configuration is "last provider wins". This system adds several providers, and the resulting order
matters when a value appears in two places.

```text
newly minted pepper material, in memory (only on the boot that mints it)
  > database settings overrides (edited in the admin console)
    > encrypted secrets file (or generated secrets, in PlainText mode)
      > command-line arguments
        > environment variables
          > appsettings.{Environment}.local.json   (git-ignored)
            > appsettings.{Environment}.json
              > appsettings.json
```

Two qualifications keep that ordering honest:

- **The database layer never touches secret keys.** The override provider skips any key marked
  secret-owned and any field the registry does not mark editable, and the write path rejects the same
  keys. So "database beats secrets" is true on paper, but the two key sets are disjoint by construction.
- **The secrets file does beat environment variables**, including a connection string supplied through
  `ConnectionStrings__AuthDb`. That is why the escape hatch `AUTH_IGNORE_SECRET_CONNECTIONSTRING` exists.

### Environment variables the code reads

| Variable | Effect |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | Selects the environment configuration files and gates every Development-only branch |
| `ConnectionStrings__AuthDb` | Supplies the database connection string (double underscore maps to `ConnectionStrings:AuthDb`) |
| `Email__Password` | Supplies the SMTP password |
| `AUTH_DP_CERT_PASSWORD` | Default name of the variable holding the Data Protection certificate password |
| `AUTH_DISABLE_DB_SETTINGS` | `true` skips the whole database settings layer |
| `AUTH_IGNORE_SECRET_CONNECTIONSTRING` | `true` stops the secrets file from overriding the connection string |

### Key reference

Values shown are what the shipped `appsettings.json` sets. Where the settings-class default differs, both
are given, because the class default is what runs if the key is deleted.

#### Connection

| Key | Controls | Shipped value |
|---|---|---|
| `ConnectionStrings:AuthDb` | SQL Server connection for everything | A placeholder naming the environment variable, not a real connection string. **Startup refuses to boot without a real value.** |

#### `Jwt`

| Key | Controls | Shipped | Hot or restart |
|---|---|---|---|
| `Jwt:Issuer` | The `iss` claim and the accepted issuer | placeholder | **restart** |
| `Jwt:Audience` | The `aud` claim and the accepted audience | placeholder | **restart** |
| `Jwt:AccessTokenLifetimeMinutes` | Access-token lifetime | `15` | hot |
| `Jwt:RefreshTokenLifetimeDays` | Refresh-token lifetime — **and the real session length** | `7` | hot |
| `Jwt:KeyId` | The `kid` of the one key a deployment has before its first signing keyring change; not a system setting since S12 (settings file or environment only). Every staged key is named by its RFC 7638 thumbprint | `auth-key-1` | **restart** |
| `Jwt:RotateRefreshTokens` | Issue a new refresh token on each refresh | `true` | hot |
| `Jwt:ClockSkewSeconds` | Validation clock tolerance | `60` | **restart** |
| `Jwt:PrivateKeyPath` | RSA PEM file — signing-key source, priority 1 | empty | restart |
| `Jwt:PrivateKeyEncrypted` | Protected RSA PEM — priority 2 | empty | restart |
| `Jwt:PrivateKeyPem` | Inline RSA PEM — priority 3. **Secret-owned** | absent | restart |
| `Jwt:RefreshTokenHmacKeyPlain` | The HMAC keyring's current key, which fingerprints refresh tokens and every other opaque credential. **Secret-owned, required** | absent | restart |
| `Jwt:PublicKeyPem` | **No reader — has no effect.** The public key is derived from the private key at runtime | absent | — |

If no key source resolves, the service **generates an ephemeral in-memory RSA key**. That is a valid
startup, and every token it signs dies with the process.

#### `Password`

Covered in full in section 3. The keys are `Password:MinimumLength`, `:RequireUppercase`,
`:RequireLowercase`, `:RequireDigit`, `:RequireSpecialCharacter`, `:HistoryCount`, `:MaxFailedAttempts`,
`:LockoutDurationMinutes`, `:ConsecutiveFailureLimit`, `:ConsecutiveFailureMode`, `:Argon2MemorySize`, `:Argon2Iterations`, `:Argon2Parallelism`, `:SaltSize`,
`:HashSize`, plus the nested `Password:Pepper:*` and `Password:BreachedPasswordCheck:*` groups.

#### `Session`

| Key | Controls | Shipped | Read by code? |
|---|---|---|---|
| `Session:MaxConcurrentSessions` | Cap on live sessions; `0` = unlimited | `0` | yes |
| `Session:TerminateOldestOnMax` | Evict the oldest versus refuse the sign-in | `true` | yes |
| `Session:TerminateSessionsOnPasswordChange` | End sessions on password change | absent from every file; class default `true` | yes |
| `Session:TerminateSessionsOnPasswordReset` | End sessions on password reset | absent from every file; class default `true` | yes |
| `Session:LifetimeHours` | — | `24` | **no reader — has no effect** |
| `Session:ExtendOnActivity` | — | `true` | **no reader — has no effect** |
| `Session:ExtensionHours` | — | `1` | **no reader — has no effect** |
| `Session:IdleTimeoutMinutes` | — | `30` | **no reader — has no effect** |

#### `Gateway`

| Key | Controls | Shipped |
|---|---|---|
| `Gateway:TokenHeaderName` | Header the API expects the shared token in | `X-Gateway-Token` |
| `Gateway:ValidationEnabled` | Reject requests that did not come through the gateway | `true` (`false` in Development) |
| `Gateway:ExemptPaths` | Path prefixes that skip validation | `/.well-known/`, `/health`, `/ready`, `/swagger`, `/openapi`, `/uploads/` |
| `Gateway:ExpectedToken` | The value compared, constant-time. **Secret-owned, required** | absent |

#### `SecretManagement` and `DataProtection`

Covered in full in section 15. Note one dead key: **`SecretManagement:RequiredPermission` has no
reader** — every secrets endpoint hardcodes `[RequirePermission("secrets.manage")]` as a compile-time
attribute.

#### `RateLimiting` and `GatewayRateLimiting`

Covered in full in section 3. The API section holds only four keys —
`RateLimiting:LoginPermitLimit`, `:LoginWindowSeconds`, `:PasswordResetPermitLimit`,
`:PasswordResetWindowSeconds`. **The keys `RateLimiting:PermitLimit`, `:WindowSeconds` and `:QueueLimit`
no longer exist**; there is no general API rate limit, by design.

#### Remaining sections

| Section | Keys | What it governs |
|---|---|---|
| `Cors` | `Cors:AllowedOrigins`, `Cors:AllowCredentials` | Browser origins permitted to call the API |
| `HealthChecks` | `HealthChecks:ExposeErrorDetails` | Whether failed-check details appear in the health body |
| `Email` | 13 keys under `Email:*` | SMTP host, port, credentials, sender, link base URL, one-time-password lifetimes and throttles |
| `Notifications` | 7 keys under `Notifications:*` | Outbox behaviour and the new-device alert |
| `Registration` | `Registration:AllowSelfRegistration`, `Registration:AllowExternalProvisioning` | Whether strangers may create accounts — through the public sign-up endpoint, and through a first sign-in with Google or Apple. Both ship open; both are read per request |
| `IdentityProvider` | 5 keys under `IdentityProvider:*` | Accounts application origin, this API's public origin, code lifetime, session cookie name and lifetime |
| `ExternalAuth` | 12 keys under `ExternalAuth:*`: 10 in the settings file, and the two secrets (Google's `ClientSecret`, Apple's `PrivateKeyPem`) only in the encrypted secrets file | Google and Apple configuration, plus avatar import |
| `AccountDeletion` | 13 keys under `AccountDeletion:*` | Grace period, worker cadence, retention horizons, policy version, the permanent identifier key |
| `DataController` | 9 keys under `DataController:*` | Legal identity of the data controller. All ship empty, and **the privacy policy cannot be published until they are filled** |
| `ImageStorage` | 9 keys under `ImageStorage:*` | Upload folder, public URL prefix, size and dimension limits, accepted content types |
| `PrivacyPolicyPublication` | `PrivacyPolicyPublication:PhysicalPath` | Where rendered policy documents are written. **Must be non-blank or startup fails** |
| `GeoIp` | `GeoIp:Enabled`, `GeoIp:DatabasePath` | Optional sign-in location lookup. Ships disabled, and no database file ships |
| `Serilog`, `Logging`, `AllowedHosts` | See section 12 | Only the four minimum-level keys are console-editable and hot |

### Settings that require a restart

Changing any of these in the console has no effect until the process restarts, and the console shows a
pending-restart state for them:

`Jwt:Issuer`, `Jwt:Audience`, `Jwt:ClockSkewSeconds`, `Password:Argon2MemorySize`,
`Password:Argon2Iterations`, `Password:Argon2Parallelism`, `Password:Pepper:Enabled`,
`IdentityProvider:IdpSessionCookieName`, `GeoIp:Enabled`, `GeoIp:DatabasePath`,
`ImageStorage:RequestPath`, `AccountDeletion:RunEncryptionMigration`.

Everything else in the registry is hot.

---

## 18. API Endpoints Reference

### The surface, counted

**26 files match `*Controller.cs`. One of them is the shared base class, so there are 25 routable
controllers.**

By verb: **GET, POST, PUT and DELETE only.** **There is no `PATCH`, `HEAD` or `OPTIONS` action
anywhere in the system.**

The **Permission-gated** column counts how many of that controller's actions carry a
`[RequirePermission]` attribute. Where it is lower than the action count, the remaining actions are
authenticated but self-service — a user acting on their own data, or on an organization where membership
decides the answer.

| Controller | Base path | Actions | Authentication | Permission-gated | Gateway policy |
|---|---|---:|---|---:|---|
| `AuthController` | `/api/v1/auth` | 27 | 16 anonymous, 11 authenticated | 0 | `auth` |
| `TwoFactorController` | `/api/v1/auth/2fa` | 14 | 2 anonymous, 12 authenticated | 0 | `auth` |
| `UsersController` | `/api/v1/users` | 29 | Authenticated | 20 | `api` |
| `OrganizationsController` | `/api/v1/organizations` | 23 | Authenticated | 17 | `api` |
| `ApplicationsController` | `/api/v1/applications` | 15 | 14 authenticated, 1 anonymous (public branding by `client_id`) | 14 | `api` |
| `PermissionsController` | `/api/v1/permissions` | 9 | Authenticated | 9 | `api` |
| `RolesController` | `/api/v1/roles` | 7 | Authenticated | 7 | `api` |
| `ApiKeysController` | `/api/v1/apikeys` | 5 | Authenticated | 5 | `api` |
| `WebhookKeysController` | `/api/v1/webhookkeys` | 5 | Authenticated | 5 | `api` |
| `AuditLogsController` | `/api/v1/audit-logs` | 5 | Authenticated | 5 | `api` |
| `InvitationsController` | `/api/v1/invitations` | 3 | 2 anonymous, 1 authenticated | 0 | `api` |
| `DashboardController` | `/api/v1/dashboard` | 6 | Authenticated | 5 | `api` |
| `ImagesController` | `/api/v1/images` | 1 | Authenticated | 0 | `api` |
| `NotificationTemplatesController` | `/api/v1/notification-templates` | 14 | Authenticated | 14 | `api` |
| `NotificationLayoutsController` | `/api/v1/notification-layouts` | 6 | Authenticated | 6 | `api` |
| `NotificationTypesController` | `/api/v1/notification-types` | 2 | Authenticated | 2 | `api` |
| `NotificationOutboxController` | `/api/v1/notification-outbox` | 3 | Authenticated | 3 | `api` |
| `PrivacyPolicyController` | `/api/v1/privacy-policy` | 8 | 7 authenticated, 1 anonymous (`GET published`) | 7 | `api` |
| `PublicPolicyController` | `/privacy` (unversioned) | 3 | Anonymous | 0 | `api` |
| `PlatformController` | `/api/v1/platform` | 1 | Anonymous (public branding) | 0 | `api` |
| `PlatformSettingsController` | `/api/v1/admin/platform-settings` | 2 | Authenticated | 2 | `admin` |
| `SystemSettingsController` | `/api/v1/admin/system-settings` | 5 | Authenticated | 5 | `admin` |
| `SecretsController` | `/api/v1/admin/Secrets` | 19 | Authenticated, behind the admin-API feature flag | 19, all `secrets.manage` | `admin` |
| `DiscoveryController` | `/.well-known/*` (unversioned) | 3 | Anonymous | 0 | none — global limiter only |
| `GatewayRuntimeSettingsController` | `/api/v1/internal/gateway-settings` | 1 | Anonymous | 0 | **not routed** — gateway calls it directly |

### The response contract

**There is no envelope.** A successful response body is the data transfer object itself. There is no
`success`/`data`/`errors` wrapper anywhere in the success path.

- Property names are **camelCase**.
- **Null properties are omitted** from responses entirely.
- **Enums serialize as their string names**, not numbers.
- `DateTime` values are always emitted with a trailing `Z`.

List endpoints return a per-entity paged class — there is no generic `PagedResult<T>` — with this shape:

```json
{
  "users": [],
  "totalCount": 0,
  "pageNumber": 1,
  "pageSize": 20,
  "totalPages": 0,
  "hasPreviousPage": false,
  "hasNextPage": false
}
```

The collection property is named after the entity, so it is `users` here and `logs` on the audit-log
endpoint. **Page size is capped between 1 and 100; anything larger returns 400.**

### The error contract

**Every error from the API and from the gateway is `application/problem+json`, and `code` is always
present.** The decision is [ADR 0001](../docs/adr/0001-error-contract.md); every code a client can receive
is published in [`docs/api/error-codes.json`](../docs/api/error-codes.json). The one exception is for a
person, not for a program: their own browser window reads a page for a 429 or a 5xx
([ADR 0001, section 8](../docs/adr/0001-error-contract.md#8-the-page-a-person-reads-2026-12-31)).

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.5",
  "title": "Not Found",
  "status": 404,
  "detail": "User with ID '3f2a8c1e-5b7d-4e0a-9c6f-1d2e3f4a5b6c' was not found.",
  "instance": "/api/v1/users/3f2a8c1e-5b7d-4e0a-9c6f-1d2e3f4a5b6c",
  "code": "User.NotFound",
  "traceId": "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-00"
}
```

- **`code` is the error code.** Program against it, and against nothing else. A handler error keeps its
  catalog code; an error the framework produces carries a transport code such as `Http.NotFound` or
  `Http.Unauthenticated`; a 401 may carry a reason instead: `Http.TokenExpired`, `Http.TokenRevoked` or
  `Http.SessionRevoked`.
- **`type` and `title` are the framework's defaults** for the status (an RFC 9110 link and the reason
  phrase; a 429 has no `type`). They never carry the code.
- **`detail` is the published sentence for `code`**, translated according to the request's language. It is
  never exception text.
- **`errors`** appears **only on a validation result with two or more failures**, as an array of
  `{ code, pointer }`: `pointer` is the RFC 6901 pointer of the request-body member (`#/newPassword`), left
  out when the failure is not about one. A validation code names the rule (`Password.TooLong`), never the
  field.
- **`traceId`** is added by the framework. There is no `correlationId` and no `retryAfter` member;
  `Retry-After` is a header on 429 and 503.

Status-code mapping: validation → 400, unauthorized → 401, forbidden → 403, not found → 404, conflict →
409, failure and unexpected → 500. Exceptions never reach the body: a dependency outage is 503
`Http.Unavailable` with `Retry-After`, a foreign-key violation (SQL error 547) is 409
`Persistence.ReferenceConflict`, and anything else is 500 `Http.Unexpected`.

The responses that used to have a shape of their own now follow it:

| Case | `code` |
|---|---|
| Rate-limit rejection (429), from either host | `Http.RateLimited`, with a `Retry-After` header — see section 3 |
| Gateway-token rejection (403) | `Auth.InvalidGatewayToken` |
| Blacklisted token (401) | `Http.TokenRevoked` or `Http.SessionRevoked` |
| Image upload failure | An `Image.*` code, such as `Image.FileTooLarge` (400) or `Image.StorageUnavailable` (500) |

### The OpenAPI document

**The OpenAPI document is served only in Development, at `/openapi/v1.json`.** It is produced by .NET 10's
native OpenAPI support.

**The API serves no interactive documentation page in any environment** — there is no browsable API
explorer of any kind. In Production it exposes no API description at all.

---

## 19. Configured but Inert

An architect deserves to know what is present in configuration, schema or code but does nothing. Every
row below was verified in source. **None of these is a feature.**

### Settings with no reader

| Setting | Reality |
|---|---|
| `Session:LifetimeHours` | Nothing reads it. The real session lifetime is `Jwt:RefreshTokenLifetimeDays` |
| `Session:ExtendOnActivity` | Nothing reads it |
| `Session:ExtensionHours` | Nothing reads it |
| `Session:IdleTimeoutMinutes` | Nothing reads it. **Sessions do not idle out** |
| `SecretManagement:RequiredPermission` | Nothing reads it; the permission is a compile-time attribute |
| `Jwt:PublicKeyPem` | Nothing maps it into configuration; the public key is derived from the private key |
| `Services:AuthApi:HealthUrl` (gateway) | Zero readers in code |

### Columns that are written but never acted on

| Column | Reality |
|---|---|
| `Users.PasswordExpiresUtc` | Round-tripped by the repository; no code ever sets a new value. There is no password expiry |
| `Users.IsSystemUser` | **The column does not exist.** The flag is always `false` at runtime; guards that work check a well-known user id instead |
| `Applications.MaxConcurrentSessions` | Stored, validated, returned and sortable — **never enforced.** Only the global `Session:MaxConcurrentSessions` is applied |
| `Applications.SessionTimeoutMinutes` | Same shape; no sign-in or session path consumes it |
| `Applications.RequireEmailVerification` | Same shape; no authentication path consumes it |
| `AuditLogs.ActionType`, `.IsSuccess`, `.ErrorMessage`, `.CorrelationId` | **These columns do not exist.** The repository hardcodes `"System"`, `true` and `null` when hydrating, so **every audit row reports success** |

### Filters accepted but never applied

| Filter | Reality |
|---|---|
| Audit-log `actionType` | The parameter is accepted and never added to the query |
| Audit-log `isSuccess` | Same — and meaningless anyway, since the column does not exist |

### Rate limits that limit nothing

| Item | Reality |
|---|---|
| `ApiKeys.RateLimitPerMinute`, `.RateLimitPerDay` | Columns only since OI-128 PR B: no longer accepted, returned or read (still sortable). Per-key throttling belongs to the application that receives the key |

### Dead SQL and dead schema flags

| Item | Reality |
|---|---|
| Five of the nine stored procedures | Defined, called by nothing |
| `Column Encryption Setting=Enabled` in a deployed connection string | **Inert.** No column is declared `ENCRYPTED WITH`; protection is application-side |

### Events published to nobody

| Item | Reality |
|---|---|
| `WebhookKeyCreatedEvent`, `WebhookKeyRevokedEvent` | Published, **zero handlers.** Creating or revoking a webhook key writes no audit entry |
| Integration events generally | The only implementation of the publisher is a no-op. **Nothing leaves the process.** No message broker is involved anywhere |

### Known-broken integration surface

| Item | Reality |
|---|---|
| `Auth.Sdk` gateway header | Sent **twice**, so every SDK call through a token-validating gateway is rejected 403 |
| SDK calls to the `validate` endpoints | The SDK never attaches an `Authorization` header, but those endpoints require one |
| Console `/organizations` route | Has no route-level permission guard, unlike `/users`, `/roles` and `/api-keys`. The page itself decides what to show |
| `pnpm gen:api` target | Points at the HTTP port `5100` while both applications default to the HTTPS port `5101`. Both work; the mismatch is real and confusing |
| GeoIP lookup | The dependency is present, `GeoIp:Enabled` is `false`, the database path is empty, and no database file ships |

---

*Document Version: 2.0*
*Last Updated: August 2026*

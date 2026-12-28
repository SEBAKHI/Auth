# Application Integration Guide

## What this guide covers

You have your own application, and you want AuthSystem to be the thing that decides who its users are and
what they are allowed to do. This guide shows you how to wire the two together.

A few words are used constantly below, so here is what each one means the first time you meet it.
**API** is an application programming interface — the set of HTTP addresses your code calls.
**SDK** is a software development kit — in this repository, a .NET library your application references so
it does not have to hand-write the HTTP calls.
**JWT** is a JSON Web Token — a signed string a caller presents to prove who they are.
**JWKS** is a JSON Web Key Set — the public keys AuthSystem publishes so anyone can check a JWT's
signature without asking AuthSystem about every single request.
**OAuth 2.0** and **OpenID Connect (OIDC)** are the two standards AuthSystem follows when a human signs in
through a browser.
**PKCE** is Proof Key for Code Exchange — an OAuth extension that makes the browser sign-in safe for
applications that cannot keep a secret.
**IdP** is identity provider, which is what AuthSystem is playing the role of here.
**SPA** is a single-page application — a website that runs as JavaScript in the browser.

There are two audiences for this document, and both are served. If your application is written in .NET,
you can use the shipped SDK. If it is written in anything else, skip to
[Integrating without .NET](#integrating-without-net) — everything AuthSystem needs from you is plain HTTP
and standard OAuth, and the SDK is a convenience, not a requirement.

**Scope of the code samples.** Every SDK sample here is written against version `1.0.2` of the SDK,
targeting .NET 10. Your consuming project must also target `net10.0` and must be an ASP.NET Core web
application, because the SDK depends on the ASP.NET Core shared framework.
*In code:* `Auth/Auth.Sdk/Auth.Sdk.csproj:4,9,10,30`

**Honesty note about this SDK.** No project in this repository references the SDK, nothing packages it,
and there is no continuous-integration pipeline that builds or tests it. It is unexercised code. Two of
its three authentication schemes do not work against a default-configured server. Read
[Known limitations](#known-limitations--read-this-before-you-write-code) before you plan an architecture
around it.
*In code:* `Auth/Auth.sln:40` is the only reference to it anywhere in the repository.

## The four ways a caller can reach your application

| Way in | Scheme name | Where the credential travels | Who uses it | Status today |
|---|---|---|---|---|
| A person signing in through a browser | — (produces a JWT) | the browser, via OAuth authorization-code + PKCE | your human users | **Works** |
| JWT Bearer | `Bearer` | `Authorization: Bearer <token>` header | any caller holding a token AuthSystem issued | **Works** |
| API key | `ApiKey` | `X-Api-Key: <key>` header | another server calling yours | **Works** with SDK 2.0 and a machine key — see [6D](#6d-endpoints-another-system-reaches-with-an-api-key) |
| Webhook key | `WebhookKey` | `?whk=<key>` in the URL query string | a system posting webhook callbacks to you | **Works** with SDK 2.0 and a machine key — see limitation 4 |

The first two rows are the same scheme seen from two ends. The browser flow is how a token comes into
existence; the `Bearer` scheme is how your application checks one.
*In code:* `Auth/Auth.Sdk/AuthSystemConstants.cs:11,16,21`

---

## Known limitations — read this before you write code

These are shipped defects, not warnings about misuse. Each one is stated plainly, with the file and line
that proves it, and with what you should do about it today.

**1. Resolved: the SDK sent its gateway token twice.** Each of its named HTTP clients attaches the
`X-Gateway-Token` header once, in its registration, and nothing adds it again per call.
*In code:* `Auth/Auth.Sdk/Extensions/ServiceCollectionExtensions.cs`; `Auth/Auth.Sdk/AuthSystemClient.cs`
(`CreateClient`).

**2. Resolved in SDK 2.0: key validation no longer needs a platform user.** Your server validates an API
key or a webhook key as itself, with its [machine key](#machine-credentials), on
`POST /api/v1/app/machine/apikeys/validate` and `POST /api/v1/app/machine/webhookkeys/validate`. The
old paths, `POST /api/v1/apikeys/validate` and `POST /api/v1/webhookkeys/validate`, wanted a signed-in
user holding `apikeys:validate` or `webhookkeys:validate`, so your server had to store a platform
password; they are gone, and answer like any unknown route. The auth server now answers only about your
own application's keys: another application's key gets exactly the answer of an unknown key.
*In code:* `Auth/Auth_API/Modules/MachineCredentialChecks/Controllers/MachineCredentialChecksController.cs`.

**3. Resolved in SDK 2.0: "invalid" and "could not check" are different answers.** The validate calls
carry your machine token on their own HTTP client, `AuthSystem.MachineApi`, which never reads the token
store. A key the auth server calls invalid is a 401 for your caller. A check that could not be made (the
auth server throttling, failing, unreachable or slower than 10 seconds for the whole check, or your
machine key refused) is a 503 with `Retry-After`, never "invalid key", and nothing is cached for it.
*In code:* `Auth/Auth.Sdk/AuthSystemClient.cs`; `Auth/Auth.Sdk/Handlers/UnavailableAnswer.cs`.

**4. A webhook-key caller can never satisfy `[RequirePermission]`.**
The webhook-key handler creates a caller identity carrying an identifier, an application id, a name, a
target URL and an environment — and no permission claim of any kind. The SDK's permission check looks only
at the `permissions` and `permission` claims, so it always denies.
*In code:* `Auth/Auth.Sdk/Handlers/WebhookKeyAuthenticationHandler.cs:60-68`;
`Auth/Auth.Sdk/Authorization/PermissionRequirementHandler.cs:40`.
**What to do today:** protect webhook endpoints with a bare
`[Authorize(AuthenticationSchemes = AuthSystemConstants.WebhookKeyScheme)]` and enforce anything finer in
your own code.

**5. The SDK's token store is shared by the whole process, not per user.**
`ITokenStore` is registered as a singleton holding exactly one set of tokens, and the lock that guards
refreshing is `static`. In a multi-user web application, one user calling `LoginAsync` overwrites the
tokens for everybody, and every outbound call the SDK makes then carries that one user's token. This is a
design for a service identity, not for end users.
*In code:* `Auth/Auth.Sdk/Extensions/ServiceCollectionExtensions.cs:95`;
`Auth/Auth.Sdk/TokenManagement/InMemoryTokenStore.cs`; `Auth/Auth.Sdk/TokenManagement/TokenRefreshHandler.cs:16`.
**What to do today:** never sign your end users in with `LoginAsync`. Send them through the browser flow
in [Step 2](#step-2-how-a-person-actually-signs-in). Use `LoginAsync` only for a single machine identity,
if at all.

**6. Two-factor sign-in cannot be completed through the SDK.**
When a user has two-factor authentication switched on, the server answers the login call with HTTP 200, no
token, `requiresTwoFactor: true`, and a challenge token to present next. The SDK sees a missing token and
returns `false` with no explanation, and its internal model does not even carry the challenge field, so
there is nothing to continue with. An account that owes a new password is answered the same way, with
`requiresPasswordChange: true` and a ticket in the place of the challenge, and ends the same way in the SDK.
*In code:* `Auth/Auth.Sdk/AuthSystemClient.cs:227-231`; `Auth/Auth.Sdk/Models/LoginResult.cs`;
the real shape is `Auth/Auth.Application/DTOs/LoginResponse.cs:33,44,51,56,62`.
**What to do today:** same answer as limitation 5 — send people through the browser flow, which handles
both properly in the accounts application.

**7. When a token refresh fails, the SDK sends the request with no `Authorization` header at all.**
The refresh code comments that it will "send with current (possibly expired) token", but it returns before
the line that attaches the header. The request goes out completely unauthenticated, and you get a 401 that
looks like an expired session rather than a failed refresh.
*In code:* `Auth/Auth.Sdk/TokenManagement/TokenRefreshHandler.cs:76-82` returns before the header is
attached at `:86`.
**What to do today:** watch your logs for the SDK's "Token refresh failed with status" warning; that
warning, not the 401, is the real cause.

---

## Step 1: Register your application in AuthSystem

Nothing else in this guide works until AuthSystem knows your application exists. Registering it creates a
row that carries the identity your application will be known by, the list of addresses AuthSystem is
allowed to send users back to, and the list of people allowed in.

**Where you do this.** AuthSystem ships two web applications, and this one happens in the admin console.
The console is a React single-page application for administrators; the other application, called accounts,
is the self-service site your end users see. In local development the console runs at
`https://localhost:5173` and accounts runs at `https://localhost:5174`; both are HTTPS-only on purpose, so
the browser keeps the identity-provider session cookie.
*In code:* `Auth_UI/apps/console/vite.config.ts:15`, `Auth_UI/apps/accounts/vite.config.ts:14`.

**The steps, in order.**

1. Open the admin console in a browser and sign in as a user who holds the `applications:create`
   permission, or who is a member of the `super-admin` role. Go to the **Applications** page at
   `/applications`. If you cannot see that page in the sidebar, your account does not hold
   `applications:read` and you must ask an administrator.
   *In code:* `Auth_UI/apps/console/src/routes.tsx:175-186`.
2. Create the application. Give it a **Code**, a short machine-readable identifier such as `crm-web`. This
   Code is the single most important value in this whole guide: it is your OAuth `client_id`, and it is
   also the audience stamped into every access token issued for your application.
3. **Note that the Code is stored upper-cased.** If you type `crm-web`, the stored Code is `CRM-WEB`, and
   that upper-case form is what appears in tokens. Use the upper-case form when you configure the SDK's
   `Audience` setting.
   *In code:* `Auth/Auth.Domain/Entities/Application.cs:200`.
4. Register every address AuthSystem may send a signed-in user back to — your redirect URIs. The match is
   exact and case-sensitive over the whole string, so `https://app.example.com/callback` and
   `https://app.example.com/callback/` are two different values, and a URI you did not register is
   rejected outright.
   *In code:* `Auth/Auth.Domain/Entities/Application.cs:288-291`.
5. Grant your users access. A new application's access mode is **Restricted**, which means only users with
   an explicit access row may sign in. Until you grant access, every sign-in attempt ends with
   `error=access_denied` — including yours.
   *In code:* the database default is `Auth/Auth_DB/dbo/Tables/Core/Applications.sql:24` (`DEFAULT 2`), the
   entity default is `Auth/Auth.Domain/Entities/Application.cs:205`, and the check that refuses entry is
   `Auth/Auth.Application/Features/Authentication/Authorize/AuthorizeCommandHandler.cs:285-293`.
6. *Optional:* set the **Initiate login URI**, the address in your application that starts its own sign-in
   (OpenID Connect Core 1.0 §4, "Initiating Login from a Third Party"). When someone accepts an
   organization invitation that gives them one of your application's roles, AuthSystem sends their browser
   there with `iss=<issuer>` appended (`?iss=`, or `&iss=` when the address already has a query). Start
   your usual authorization request from it: while the person's AuthSystem session is live, it completes
   without a password prompt. Compare `iss` with the issuer you trust before you start. Without this
   address, invitees are sent to your **Base URL** when the application has a redirect URI and that Base
   URL is `https` (or `http` on localhost), and otherwise
   stay on their organization page. It must be absolute `https` (`http` only on localhost), with no
   fragment and no user information; the destination only ever comes from this registration.
   *In code:* `Auth/Auth.Application/Common/ApplicationLaunchTarget.cs`.

**What success looks like.** The application appears in the console's Applications list, its detail page
shows your redirect URIs, and the users you granted appear under its access list. If you prefer HTTP to
the console, the same thing is `POST /api/v1/applications` with a body carrying `code`, `name` and
`redirectUris`, and it requires the `applications:create` permission.
*In code:* `Auth/Auth_API/Modules/ApplicationManagement/Controllers/ApplicationsController.cs:207-208`;
request shape at `Auth/Auth_API/Modules/ApplicationManagement/Contracts/CreateApplicationRequest.cs`.

**Creating roles and permissions** — the things that end up inside a token — is covered in the sibling
document [DEVELOPER_GUIDE.md](DEVELOPER_GUIDE.md).

---

## Step 2: How a person actually signs in

**Your application never sees a user's password.** It does not show a login form, it does not collect
credentials, and it does not call the login endpoint on a user's behalf. Sign-in happens on AuthSystem's
own accounts application, and your application receives a short-lived code that it trades for tokens. This
is the standard OAuth 2.0 authorization-code flow with PKCE, and it is the flow AuthSystem advertises in
its discovery document.

**The whole journey, step by step.**

1. Your application generates a random string called the **code verifier**, and a **code challenge** that
   is the URL-safe base64 encoding of the SHA-256 hash of that verifier. It keeps the verifier and sends
   only the challenge. The challenge must be 43 to 128 characters from the set `A-Z a-z 0-9 - . _ ~`.
   *In code:* the pattern is
   `Auth/Auth.Application/Features/Authentication/Authorize/AuthorizeCommandHandler.cs:46-47`.
2. Your application sends the user's browser to AuthSystem's authorize address:

   ```text
   GET https://auth.example.com/api/v1/auth/authorize
       ?response_type=code
       &client_id=CRM-WEB
       &redirect_uri=https://app.example.com/callback
       &code_challenge=<the challenge from step 1>
       &code_challenge_method=S256
       &state=<a random value you will check on the way back>
       &scope=profile%20email%20phone
       &ui_locales=ar
       &ui_theme=dark
   ```

   `response_type` must be exactly `code` and `code_challenge_method` must be exactly `S256`; nothing else
   is accepted. `state` is optional but you should send one — it is echoed back untouched and is how you
   detect a forged callback. It is capped at 512 characters.

   `scope` names the parts of the user's data your application wants: space-separated words from
   `openid`, `profile`, `email`, `phone` and `organizations.read` (the discovery document's
   `scopes_supported`; the last one opens the
   [application directory](#reading-your-users-organizations-the-application-directory)). It is
   optional; without it the grant is `openid` alone: the token's `scope` is `openid`, and the access token
   still carries the user's `email`, `name`, `given_name` and `family_name` (see the
   [claims reference](#claims-reference)). Scopes decide the token's granted `scope`; they do not remove
   those claims from the access token.
   - **`openid` always comes back** in `scope` (the token response and the token), requested or not, and
     no id_token is issued yet. If your library treats `openid` as "expect an id_token", leave `openid` out
     of the request — the example above does — and tell us which library you use.
   - **A name AuthSystem does not know is refused.** Names are case-sensitive, so `OpenID`, a claim name
     sent by mistake such as `phone_number`, or a value over 512 characters sends the browser back to your
     `redirect_uri` with `error=invalid_scope` and your `state` — before any login page.
   - **`offline_access` is accepted and changes nothing**: refresh tokens are issued either way.
   - **A known scope your application is not allowed is dropped, never refused.** An administrator ticks
     each application's allowed scopes in the console; `openid` is every application's. The sign-in works,
     and the token response's `scope` says what was actually granted.

   *In code:* the parser is `Auth/Auth.Domain/ValueObjects/ScopeSet.cs:99`; the check is
   `AuthorizeCommandHandler.cs:198-206`, the grant `AuthorizeCommandHandler.cs:323`.

   `ui_locales` and `ui_theme` make the AuthSystem pages your user may pass through (sign-in,
   registration, organization creation) look like your application: **send your application's current
   language and colour mode**, the ones the user sees right now. Both are optional, and neither can make
   the request fail.
   - **`ui_locales`** (OpenID Connect): your language, as a language tag such as `ar` or `ar-EG`, or
     several separated by spaces, most preferred first. The pages show in the first one AuthSystem has
     (the discovery document's `ui_locales_supported`: `en`, `ar`, `tr`, `fr`, `zh`, `ur`, `fa`); only
     the part before the first `-` counts, so `zh-Hant` is `zh`. If you send it and none matches, the
     pages show in **English**. If you leave it out, they show in the language the person last chose on
     AuthSystem, or else in English. Only the first 10 tags are read, and a tag longer than 35 characters
     is skipped.
   - **`ui_theme`**: `light`, `dark` or `system` (follow the device), exactly as written. Any other
     value is ignored. Send `system` when your application follows the device: the pages then do the same.
   - **A hint, not a setting.** It lasts for this sign-in only, in that browser tab, and is written to
     nothing the user owns: not their profile, not their saved choice on AuthSystem. A language or mode
     the person picks on those pages wins over yours. The emails AuthSystem sends along the way (a
     verification code, a second-factor code) go out in the account's own language, because they go to
     the account's owner, who is not always the person at the browser; a new account takes the language
     of the page it was created on.

   *In code:* the resolution is `Auth/Auth.Domain/ValueObjects/PresentationHints.cs:81-97`, and the
   same table, `docs/api/ui-locales-cases.json`, tests both it and the accounts application's copy in
   `Auth_UI/packages/i18n/src/flow-hints.ts`.
   *In code:* `Auth/Auth_API/Modules/Authentication/Controllers/AuthController.cs:502-556`;
   validation at `AuthorizeCommandHandler.cs:144-232`.
3. **If the user has no valid AuthSystem session,** AuthSystem keeps your request on the server and
   redirects the browser to the accounts application's login page with two values: your
   application's code and a short random reference to the request,
   `?client_id=<your code>&auth_request=<64 lowercase hex characters>`, followed by the resolved
   `ui_locales` and `ui_theme` when you sent them (`&ui_locales=ar&ui_theme=dark`). Neither your `redirect_uri` nor
   your `state` travels to the accounts pages, so a web application firewall in front of them has no
   address in a link to refuse. The request stays resumable for
   `IdentityProvider:AuthorizationRequestLifetimeMinutes` (60 by default), and nothing changes in what
   your application sends or receives.
   *In code:* the redirect is built by `AccountsRedirectAsync` in `AuthorizeCommandHandler.cs` from the
   configured `IdentityProvider:AccountsBaseUrl`; the accounts side reads it in
   `Auth_UI/packages/auth/src/return-to.ts`.
   With `IdentityProvider:AuthorizationRequestHandlesEnabled` off (the rollback lever), the page carries
   your whole authorize URL as `returnTo` instead, and the accounts application only ever honours a
   `returnTo` that points back at the authorize endpoint on the auth origin — anything else is treated as
   an open-redirect attempt and ignored.
4. **The user signs in on the accounts application** — password, two-factor if enabled, external provider
   if configured. None of this touches your application. When it succeeds, the accounts application sends
   the browser to `/api/v1/auth/authorize/resume` with the same two values, and AuthSystem runs your
   stored request again, every check of step 2 included. A reference that expired or was altered ends on
   the accounts page «Sign-in request expired», which tells the user to start again from your
   application (and links to its registered base URL when that is an `https` address).
   *In code:* `Auth_UI/packages/auth/src/pages/login.tsx:99-102`.
5. **AuthSystem checks that this user is allowed into your application.** If they are not, the browser is
   redirected to your registered `redirect_uri` with `error=access_denied` and your `state`. No reason is
   given to the client; the detail is in the server log.
   *In code:* `AuthorizeCommandHandler.cs:285-293`.
6. **If they are allowed,** the browser arrives at your `redirect_uri` with a one-time code and your
   `state`:

   ```text
   https://app.example.com/callback?code=<one-time code>&state=<your state>
   ```

   That code is valid for 60 seconds by default and can be used exactly once. A second attempt to use it is
   logged as a replay. The code, like the refresh token, is opaque: today it is 64 lowercase hex characters,
   chosen so that no web application firewall in front of your callback has a character to object to, but
   do not validate its length or alphabet.
   *In code:* the lifetime default is
   `Auth/Auth.Application/Configuration/IdentityProviderSettings.cs:43`; replay detection is
   `Auth/Auth.Application/Features/Authentication/TokenExchange/ExchangeAuthorizationCodeCommandHandler.cs`
   (the branch taken when nothing was consumed).
7. **Your application exchanges the code for tokens** with a form-encoded POST from your server. There is
   no client secret: a browser or mobile application is a public client and relies on PKCE instead. A
   server-side web application can also prove who it is with a sign-in key
   ([confidential mode](#confidential-mode-bind-the-tokens-to-your-servers-key)).

   ```http
   POST /api/v1/auth/token HTTP/1.1
   Host: auth.example.com
   Content-Type: application/x-www-form-urlencoded

   grant_type=authorization_code&code=<the code>&redirect_uri=https%3A%2F%2Fapp.example.com%2Fcallback&client_id=CRM-WEB&code_verifier=<the verifier from step 1>
   ```

   The `redirect_uri` must be byte-for-byte the one the code was issued for, and the `client_id` must be
   the application the code was issued to.
   *In code:* `Auth/Auth_API/Modules/Authentication/Controllers/AuthController.cs:267-274`; field names at
   `Auth/Auth_API/Modules/Authentication/Contracts/OAuthTokenRequest.cs:11-27`; the checks are
   `ExchangeAuthorizationCodeCommandHandler.cs` (the client, redirect-URI and PKCE checks after the consume).
8. **What comes back** is a standard OAuth token response with snake_case field names:

   ```json
   {
     "access_token": "eyJhbGciOiJSUzI1NiIs...",
     "token_type": "Bearer",
     "expires_in": 900,
     "refresh_token": "64-lowercase-hex-characters",
     "refresh_expires_in": 604800,
     "scope": "openid profile email phone"
   }
   ```

   `expires_in` and `refresh_expires_in` are seconds. With the shipped defaults that is 15 minutes for the
   access token and 7 days for the refresh token; `refresh_expires_in` is an upper bound, since the
   refresh is refused earlier once the AuthSystem session it began from ends (see
   [How long the AuthSystem session lasts](#how-long-the-authsystem-session-lasts)). `scope` is the grant: what you asked for that your
   application is allowed, plus `openid`, space-separated (RFC 6749 §5.1). The access token carries the
   same string as its `scope` claim.
   *In code:* the response shape is
   `Auth/Auth.Application/Features/Authentication/TokenExchange/ExchangeAuthorizationCodeCommand.cs:36-60`;
   the lifetimes are `Auth/Auth.Application/Configuration/JwtSettings.cs:23,28`.
9. **When the access token nears expiry**, POST to the same address with
   `grant_type=refresh_token&refresh_token=<the refresh token>&client_id=<your Code>`. Refresh tokens
   rotate by default, so the response carries a new refresh token and the old one stops working — always
   store the newest one.
   **Send `client_id` with every refresh.** A refresh token belongs to the application it was issued to
   (RFC 6749 §6): a `client_id` that names another application, an unknown one or a switched-off one is
   answered 400 `Auth.InvalidClient`, and nothing about the token changes. Without `client_id` the refresh
   still works, but loses the one protection below.
   **Keep one refresh in flight at a time** per user session: when several requests get 401 together,
   let one of them refresh and the others wait for its result.
   **Never send the same refresh token twice, with one exception:** a refresh whose response never
   arrived (a timeout, a dropped mobile connection). Retry it once, at once, with the same refresh token and
   your `client_id`: within `Jwt:ApplicationRefreshReplayGraceSeconds` of the first attempt (30 seconds by
   default, at most 60, 0 when the server turns it off) the server answers it once more instead of treating
   it as theft. That answer is single-use: two retries sent together, a retry after the window, a retry
   without `client_id`, or any other second presentation is treated as a stolen token: every session of
   the user ends, in every application and on the sign-in page, and the user gets a security alert. On any
   doubt, sign the user in again rather than retrying.
   *In code:* the `client_id` check and the window are
   `Auth/Auth.Application/Features/Authentication/RefreshToken/RefreshTokenCommandHandler.cs:85-96,557-578`;
   the setting is `Auth/Auth.Application/Configuration/JwtSettings.cs:73-84`; the request is
   `Auth/Auth_API/Modules/Authentication/Controllers/AuthController.cs:495-504`.
   The refresh response carries `scope` too, and a refresh can only keep or narrow the grant: a scope an
   administrator removed from your application is gone from the next refresh on, while a scope added
   since the user signed in arrives only with a new authorize (a silent one with `prompt=none` is enough
   while the user's AuthSystem session lives). One exception, on a server that turns refresh-token
   rotation off (`Jwt:RotateRefreshTokens`, on by default): the stored grant is then never rewritten, so a
   scope removed and later allowed again comes back at the next refresh.
   *In code:* `Auth/Auth.Domain/Entities/RefreshToken.cs:208`; `RefreshTokenCommandHandler.cs:197`.
   *In code:* `AuthController.cs:296-314`; rotation default at `JwtSettings.cs:56`.

**The one thing to remember about the token you get back.** Its audience (`aud`) is your application's
Code, not AuthSystem's platform audience. That matters when you configure the SDK — see
[the audience rule](#the-audience-rule-read-this-twice).
*In code:* `ExchangeAuthorizationCodeCommandHandler.cs:144`;
`Auth/Auth.Infrastructure/Authentication/JwtTokenService.cs:139`.

### Asking for a fresh sign-in: `prompt=login`

Send `prompt=login` when your application needs to know who is at the keyboard now, not who signed in to
AuthSystem earlier: after your own sign-out, on a shared computer, before a sensitive action. AuthSystem
then asks the person to authenticate again (password, or an external provider, and the second factor when
the account has one) even when the browser has a live AuthSystem session. An external provider answers by
its own session, not necessarily by a fresh sign-in (see *An external provider answers by its own session* below).

- **One sign-in, with or without a session.** The demand is recorded when the browser leaves for the
  sign-in page, and the sign-in it leads to answers it: your request comes back with a code. It does not
  ask twice.
- **`prompt="create login"`** opens the registration page instead, with its sign-in link for an existing
  account. Either one answers the demand.
- **The demand answers only the request that raised it.** It is bound to that request's `code_challenge`
  (one more reason to make a new challenge for every request). A later request from your application on
  the same browser, with its own challenge, asks the person to authenticate again, even if the first one
  was never finished.
- **Two clocks.** The person has `IdentityProvider:StepUpTicketLifetimeMinutes` (30 by default) from the
  moment the demand is raised to finish signing in, registration with its emailed code included. After
  the sign-in, every step that follows it (a required password change, the organization page, "Continue
  without an organization") must be finished within `IdentityProvider:StepUpFinishWindowMinutes` (5 by
  default); after that, the same request asks the person to authenticate again (on the registration page,
  with its sign-in link, when the request carries `create`). A page left open, or brought back with the
  browser's Back button, then asks the person to authenticate instead of finishing the first person's
  sign-in. Both values are held to 1-60 minutes.
- **An external provider answers by its own session.** AuthSystem does not ask an external provider (for
  example Google or Apple) for a fresh sign-in, and does not check when the provider's own sign-in
  happened: the provider's session belongs to the person who opened it, and each provider answers by its
  own rules. So a provider session still open in the browser can answer the demand with one click and no
  password. The account's second factor is still asked when the account has one, and the sign-in opens a
  new AuthSystem session, which is what answers the demand. Your token does not tell you which way the
  person signed in: application tokens carry neither `amr` nor `auth_time` (the claims that would say how,
  and when). The console's and the accounts application's own tokens do, and a sign-in that a code emailed
  to the address opened lists nothing for that code there either: RFC 8176 has no value for email, so a
  person without a password who signs in by code and then with their authenticator app shows `["otp","mfa"]`.

  On a computer that several people use in turn, give each person, or each session at that computer, a
  browser *guest profile* or a *private window* (incognito), and have each person close every such window
  before the next person starts. Such windows open at the same time share one set of cookies, the
  provider's and AuthSystem's alike, and the browser drops them only when the last one closes. That is the
  browser's behaviour, not a guarantee from AuthSystem. Signing out of the provider in the browser ends the
  provider's session only; the AuthSystem session lives on by its own rules
  ([how long it lives](#how-long-the-authsystem-session-lasts)).
- **What it does not change.** A request without `prompt=login` is answered from the AuthSystem session as
  before, however old the session is, while it lives ([how long it lives](#how-long-the-authsystem-session-lasts)).
  `prompt=none` still answers `login_required` when there is no session. If your sign-out leaves the AuthSystem session alive, every application that
  does not send `prompt=login` still signs the next person at that browser in silently, and someone at the
  keyboard who starts such a request on purpose reaches the organization page for the session's owner:
  the rules above stop an accident (a page left open, Back), not a deliberate person, while that session
  lives.

*In code:* the demand and its evidence are `EvaluateStepUp` and `LoginRequiredAsync` in
`Auth/Auth.Application/Features/Authentication/Authorize/AuthorizeCommandHandler.cs`; the binding is
`Auth/Auth.Infrastructure/Authentication/StepUpTicketService.cs`; the two clocks are
`Auth/Auth.Application/Configuration/IdentityProviderSettings.cs`; the organization step's check is
`Auth/Auth.Application/Features/Organizations/OrganizationSetup/OrganizationSetupSession.cs`.

### When your application requires two-factor authentication

An administrator can tick **Require two-factor** on your application in the console. It is their choice,
per application, and off by default. With it on, AuthSystem itself decides whether a sign-in may reach your
application: the sign-in must have proved two factors, a first one (the password, an external provider, or
the emailed code of an account that has no password) and a code from an authenticator app or a recovery
code. An emailed code is never the second factor. You do not check anything yourself, and you cannot:
your tokens carry neither `amr` nor `auth_time`.

What the requirement does depends on one server-wide setting, `IdentityProvider:ApplicationMfaEnforcement`:

- **`Monitor`, the default.** Nothing changes for your users. The server logs, under the event code
  `app-mfa.would-require`, each sign-in it would have stopped, so an operator can see who would be
  affected before switching to `Enforce`.
- **`Enforce`.** Each of the three places below applies it, and the sign-in pages guide the person
  through it (below).

Under `Enforce`, your client meets it in three places:

- **At authorize.** A person whose session did not prove two factors is sent to the sign-in page, with a
  short reason the page shows, and comes back to you with a code once they have signed in with their
  second factor. If they come back without doing what the page asked (they cancelled), your
  `redirect_uri` receives `error=access_denied` with
  `error_description=application_requires_two_step_verification` and your `state`. Tell the person that
  your application requires two-factor authentication, and let them start again. An ASP.NET Core
  OpenID Connect handler sends `access_denied` to its `AccessDeniedPath`.

  What the person sees between your authorize request and your `redirect_uri`, all on AuthSystem's
  pages:

  - **An account with an authenticator app:** the sign-in page says your application needs their second
    factor. They sign in, enter the authenticator code, and come back to you with a code.
  - **An account without one:** the page says your application requires two-factor authentication. They
    sign in, set up an authenticator app (with a code emailed to their address first, while the server
    sends email), save their recovery codes, and come back to you with a code. They sign in once: when
    they had just signed in on AuthSystem's page for this same request, in the same browser tab, it goes
    straight to the set-up; otherwise (an older AuthSystem session, for example) it shows the sign-in
    form first. **Cancel** on that page brings them back with `access_denied` instead.
  - **A sign-in that does not count** (for example one made with an emailed code alone): the page asks
    them to sign in again, with their second factor.

  The page puts first the method the account signs in with (its password, or a code by email). That
  word, like the reason, travels only between AuthSystem's pages: your client never sends or receives
  it, and AuthSystem decides again, from the new sign-in, what your request needs.
- **With `prompt=none`.** Every such case answers `login_required`, as for a session that does not exist.
  Start an interactive authorize.
- **At the token endpoint.** Exchanging a code, or refreshing a token, whose sign-in did not prove two
  factors is refused with **403 `Application.TwoFactorRequired`**, in the usual problem shape (not an OAuth
  `error=invalid_grant` member: the API has one error shape, [ADR 0001](../docs/adr/0001-error-contract.md)).
  The code is spent, and a refused refresh ends that sign-in's session. Start a new authorize: it sends the
  person to sign in with their second factor. A refresh is refused this way even for a sign-in made before
  the requirement was switched on, so plan for it in your refresh handling. The person's sign-ins to other
  applications are not touched.

*In code:* the rule is
`Auth/Auth.Application/Features/Authentication/Common/ApplicationMfaPolicy.cs`; it is applied in
`AuthorizeCommandHandler.cs`, `ExchangeAuthorizationCodeCommandHandler.cs` and
`RefreshTokenCommandHandler.cs` under `Auth/Auth.Application/Features/Authentication/`.

### How long the AuthSystem session lasts

The AuthSystem session (single sign-on, SSO) is the browser's sign-in to AuthSystem itself: while it
lives, your authorize request comes back with a code and no password. Its length depends on a box the
person sees on the sign-in page, **Stay signed in**, which is never ticked in advance.

- **Unticked (the default): a browser session.** Its cookie has no expiry, so it ends when the browser
  closes. It also ends after `IdentityProvider:IdpBrowserSessionIdleMinutes` without use (30 by default;
  0 turns the limit off) and, in any case, after `IdentityProvider:IdpBrowserSessionLifetimeHours`
  (10 by default).
- **Ticked:** `IdentityProvider:IdpSessionLifetimeDays` (7 by default). It survives closing the browser
  and has no inactivity limit.
- **The administrator may decide instead.** A deployment can hide the box and decide for everyone
  (`IdentityProvider:StaySignedInMode`): always a browser session, or always the ticked lifetime. Your
  application cannot tell which applies and needs nothing different: the `prompt=none` and
  `login_required` expectations below hold either way.
- **What counts as use:** an authorize request that issues your application a code from the session
  (your silent `prompt=none` included), the organization step, and an accepted refresh of a refresh token
  your application received from a code issued from that session. A person who keeps working in your
  application keeps the session alive, even if your application never sends them back to the authorize
  endpoint, as long as your application refreshes more often than the idle limit: refreshing once per
  access-token lifetime (15 minutes by default) is enough. An authorize that refuses (`access_denied`, a
  demanded sign-in) is not a use.
- **Refresh only in response to the person's activity.** Every accepted refresh is a use, so a timer or a
  background refresh that runs while nobody is there keeps the AuthSystem session alive after the person
  has left, up to its maximum, and the next person at that browser signs in to other applications without
  a password. Refresh when the person does something that needs a fresh access token, not on a schedule.
- **A new sign-in replaces the browser's session.** When someone signs in on a browser that already holds
  an AuthSystem session, that earlier session ends, whoever it belonged to. When it is the same person
  signing in again (your `prompt=login`, or your re-authentication policy), the refresh tokens your
  application received from the earlier session move to the new one, so your refreshes keep counting as
  its use.

**What your application must expect.**

- `prompt=none` answers `login_required` once the session went idle, reached its maximum, or ended with
  the browser; an interactive authorize then shows the sign-in page. Treat `login_required` as "ask the
  person to sign in", not as an error.
- Your application's sign-in ends with the AuthSystem session it began from: once that session went idle,
  reached its maximum, or was signed out of, your next refresh is refused with `Auth.RefreshTokenRevoked`.
  Treat it as "signed out" and send the person to sign in. Your refreshes count as use of that session,
  so a person at work in your application stays signed in: without "Stay signed in", they are signed out
  after between (idle limit − one access token lifetime) and the idle limit without using any
  application, and at the browser session's maximum even while working; with it, at the session's
  lifetime. A sign-out also ends it: see [Single logout](#single-logout-a-sign-out-ends-your-session-too)
  below. A deployment can turn this off (`IdentityProvider:ApplicationSessionsEndWithSsoSession`); your
  refreshes then keep working after an idle or expired session.
- `refresh_expires_in` is an upper bound: the refresh can be refused earlier, when the AuthSystem session
  ends. Only [a phone app's sign-in](#a-sign-in-for-your-phone-app) is not tied to that session.
- A browser set to restore its previous session keeps browser-session cookies when it reopens. The time
  limits still apply there.

*In code:* the rule is `IdpSession.IsValidAt` in `Auth/Auth.Domain/Entities/IdpSession.cs`; the one
reader of the cookie is `Auth/Auth.Application/Features/Authentication/Common/IdpSessionReader.cs`; the
cookie lifetimes and the replaced session are
`Auth/Auth_API/Common/FirstParty/FirstPartySessionResultFilter.cs`; the settings are
`Auth/Auth.Application/Configuration/IdentityProviderSettings.cs`.

### A sign-in for your phone app

A phone app that signs in through your server can have its own sign-in, which lasts days and does not end
with the browser's session. Nothing changes for your website.

1. **Give the app its own return address**, for example `https://app.example.com/bff/app/callback` beside
   your website's `https://app.example.com/bff/callback`, and register it among your application's
   **server-side** redirect URIs ([confidential mode](#confidential-mode-bind-the-tokens-to-your-servers-key)).
   The address is all that tells the app from the website.
2. **Ask the deployment's administrator to list it** in `IdentityProvider:AppRedirectUris`. Until then it is
   an address like any other.
3. **Run the same flow**: open the authorize endpoint in the phone's system browser, and redeem the code from
   your server with your key and that same `redirect_uri`.

What is different for a listed address:

- **The sign-in lasts `IdentityProvider:AppSignInLifetimeHours`** (168 by default, 7 days) from the exchange
  of the code. It has no inactivity limit, and no refresh extends it.
- **`refresh_expires_in` is exactly what is left**, in seconds, at the exchange and at every refresh: it only
  goes down. When it is over, the refresh is refused with `Auth.RefreshTokenExpired`: send
  the person to sign in. Other refusals mean what they always mean.
- **The sign-in page only signs in.** It links to no registration and offers no external provider, and an
  address without an account is told so once its emailed code is typed. `prompt=create` opens it too.
- **A sign-out ends the app's session alone.** Your server's sign-out answers `sso_session_ended: false`, and
  that is expected: open no sign-out page for it. A sign-out in the phone's browser does not reach the app.

Two-factor requirements, the bot check, an administrator's lock, a password change and the end of the session
in the person's account apply as everywhere. The person may be signed in from a session the phone's browser
still holds: send `prompt=login` if every sign-in to the app must be proved.

*In code:* `IdentityProviderSettings.IsAppSignIn` and `RefreshToken.HasFixedEnd`; the design is
[ADR 0010](../docs/adr/0010-phone-app-sign-in.md).

### Single logout: a sign-out ends your session too

Single logout (SLO) means that signing out in one place signs the person out of every application they
signed in to in that browser. AuthSystem does it on its side: when the AuthSystem session of a browser is
ended on purpose, every application session that began from it ends too, yours included. Your
application needs no code for this, but it must react correctly to what it then sees.

**What ends it.** A sign-out in that browser: the console, the accounts application, the end-session
confirmation page, or a server-side application's [sign-out from its server](#signing-out-from-your-server-server_end_session_endpoint).
Also another person signing in on that browser. An AuthSystem session that goes idle or reaches its
maximum is not a sign-out: nothing ends at that moment, and your session ends at its next refresh
instead (above).

**What AuthSystem does.** For each session of that person whose refresh token was issued from a code of
that AuthSystem session: the refresh tokens are revoked, the session ends in the person's session list,
and AuthSystem's own API refuses the access tokens of that session.

**When your application learns it.**

- At its next refresh, which is refused with `Auth.RefreshTokenRevoked`. Treat it as "signed out": end
  your own session and send the person to sign in.
- An access token your application already holds stays valid until it expires, at most one access token
  lifetime later (`Jwt:AccessTokenLifetimeMinutes`, 15 by default): your application validates it itself
  (the SDK does). Your server can shorten this by asking: [introspection](#introspection-is-this-token-still-active)
  answers `active: false` for your own token from the sign-out on.
- At once, when your application registered a back-channel logout address: AuthSystem posts a signed
  logout token to your server within about a second of the sign-out, and your server ends the matching
  session. See [Back-channel logout](#back-channel-logout-being-told-when-a-session-ends). Delivery is
  best effort, so the refused refresh above stays your backstop.

**A sign-in that finishes after the sign-out.** A code your application redeems after the AuthSystem
session it was issued from has ended is refused with `Auth.AuthorizationCodeInvalid`, and no tokens are
issued. That session ends when the person signs out in that browser, and also when a sign-in there
replaces it, the same person's included: two applications signing the person in at the same moment can
see one code refused. Treat it as any refused code and start a new sign-in, which then goes through
without a password. This holds whether single logout is on or off.

**After the AuthSystem session went idle.** On a shared computer left unused past the idle limit, the
AuthSystem session usually ends as idle before anyone signs out: the next request that reads it ends it,
most often the sign-in step of the next application someone opens, or the console's own token refresh.
Your session born from it is refused at its next refresh. It is also affected by:

- another person signing in on that browser: it ends;
- the same person signing in again there: nothing ends at once, and your session does not move to their
  new AuthSystem session, so its next refresh is refused and your application signs them in again,
  without a password. (Where a deployment turned `ApplicationSessionsEndWithSsoSession` off, it moves
  instead, so their later sign-out there still ends it);
- a sign-out from the console or the accounts application in that browser, by the person it belongs to:
  it ends. A sign-out from a tab another person left open ends nothing of yours;
- the end-session confirmation page, if it was already open before the session ended (it is not shown
  for a session that has ended).

**Limits.** What single logout does not end:

- An AuthSystem session that goes idle or reaches its maximum, with nobody signing out or in: nothing
  ends at that moment. Your session ends at its next refresh, which is refused; the access token you
  already hold stays valid until it expires, at most one access token lifetime. Where a deployment
  turned `ApplicationSessionsEndWithSsoSession` off, your session ends only at its own expiry.
- Your own sign-out through the browser (`end_session_endpoint`) after the person's AuthSystem session
  has already ended: it finds nothing to end and ends nothing more.
- A browser session AuthSystem no longer keeps: an ended session's record is deleted after
  `DataRetention:IdpSessionDays` (30 by default), and a cookie still left in the browser then names
  nothing.
- A refresh token issued before AuthSystem recorded which session it came from: it ends at its own
  expiry.

A deployment can switch single logout off (`IdentityProvider:SingleLogoutEnabled`); a sign-out then ends
only the AuthSystem session, and your session ends at its next refresh if
`IdentityProvider:ApplicationSessionsEndWithSsoSession` is on.

*In code:* `EndSignInsBornFromIdpSessionAsync` in
`Auth/Auth.Infrastructure/Authentication/CredentialRevocationService.cs`; the decision is
`docs/adr/0005-single-logout.md`.

### Back-channel logout: being told when a session ends

Back-channel logout (OpenID Connect Back-Channel Logout 1.0) means AuthSystem tells your **server**,
server to server, that one of your application's sessions ended, instead of your application finding
out at its next refresh. Without it, an access token your application already holds keeps working for
up to one access token lifetime after a sign-out (15 minutes by default). With it, your server ends the
session within about a second.

**When AuthSystem tells you.** Whenever it ends a session of your application that it did not end at
your own request: a sign-out in the person's browser (single logout, above), the person ending a
session from their session list, an administrator ending a user's sessions, a password change, a
sign-out from every device, a locked or deactivated account, a reused refresh token (two parties held
it, so every session of the person ends, yours included even when it was your token that came back), a
forgotten device, the concurrent session limit, and your application's sessions ended because its
sign-in policy was narrowed (who may sign in). It does not tell you about an end your application
asked for itself (a refused refresh, a token revoked at the revocation endpoint, RFC 7009, whoever
presented it, your own [sign-out from your server](#signing-out-from-your-server-server_end_session_endpoint)),
which you already know from the answer. Switching your application off or deleting it ends its
sessions and tells it nothing, and nothing is sent when a session merely expires. A notice already
under way may still be sent for a few seconds after your application is switched off, deleted or its
address cleared: AuthSystem reads your registration again before every attempt, through a cache of
about five seconds. The discovery document says
`backchannel_logout_supported: true` and `backchannel_logout_session_supported: true`.

**Turning it on, in this order.**

1. Update your application to **SDK 2.2** or later, or add the type check below to your own token
   validation. Do this first: the logout token carries your application's audience and AuthSystem's
   signature, so an API that does not check the token type would accept it as a bearer token until
   it expires (two minutes). SDK 2.2's bearer scheme accepts only the types of an access token
   (`JWT`, `at+jwt`, `application/at+jwt`) and refuses `logout+jwt`.
2. Build and deploy the receiver (below).
3. In the console, open the application and set **Back-channel logout URI** to the receiver's address:
   absolute `https` (`http` only on `localhost`, `127.0.0.1` or `[::1]`, for development), no
   fragment, no user information, printable ASCII, at most 500 characters. An empty field turns it
   off for your application. In the API it is `backchannelLogoutUri` on the application (null on an
   update leaves it as it is, the empty string removes it).

**What arrives.** A `POST` with `Content-Type: application/x-www-form-urlencoded` and one field,
`logout_token`, a JWT signed with AuthSystem's current key (RS256, header `typ: logout+jwt` and
`kid`). Its claims:

| Claim | Value |
|-------|-------|
| `iss` | AuthSystem's issuer, as in your access tokens |
| `aud` | your application's code (`client_id`) |
| `iat`, `exp` | when it was signed; `exp` is `iat` plus 120 seconds |
| `jti` | a new GUID on every attempt |
| `sub` | the person's id, as in your access tokens |
| `sid` | the ended session: the `sid` of the access tokens of that session |
| `events` | `{"http://schemas.openid.net/event/backchannel-logout": {}}` |

There is no `nonce`. AuthSystem issues no ID token, so match `sid` against the `sid` of the access
tokens you keep for each session.

**The receiver.** One anonymous endpoint, `POST` only:

1. Read `logout_token` from the form. Missing or empty: answer `400`.
2. Verify it with the keys from `jwks_uri` (the same set your bearer scheme uses), RS256 only, and
   check: `typ` is `logout+jwt`; `iss` is AuthSystem's issuer; `aud` is your code; `iat` is within a
   few minutes of now and `exp` has not passed; `events` holds the member above; `nonce` is absent;
   `sid` is present. Any failure: answer `400`.
3. Refuse a `jti` you have already seen before its `exp` (keep each for its two minutes).
4. End your local session (or sessions) whose stored access-token `sid` equals the token's `sid`.
   Finding none is not an error: the session may already have ended. The same `sid` can arrive
   more than once, each time in a new token (a retry, or a second end of a session already ended,
   such as a spent authorization code presented again): treat a repeat as done.
5. Answer `200` (or `204`) with `Cache-Control: no-store`. Never redirect: a `3xx` is a failure.

And everywhere else in your application, refuse a `typ: logout+jwt` token as a bearer token (step 1).

**Delivery.** Best effort, from AuthSystem's memory: each attempt allows 5 seconds; a network error, a
timeout, a `5xx` or a `429` is retried twice (after about 5 and 30 seconds), each time with a fresh
token; a `403` is retried once after about 5 seconds, since a web application firewall in front of
your receiver may have refused one particular token (a strict rule on `--` in a form body matches
about one token in six); any other `4xx` and every `3xx` are not retried. At most two notices to your
application are in progress at a time, so a slow receiver delays only your own. A notice is lost when
AuthSystem restarts before sending it, when its queue is full, or when your receiver stays down past
the retries: your application then learns at its next refresh, as without back-channel logout. If
your receiver sits behind a firewall, exclude its path from rules that inspect form bodies.

**Addresses AuthSystem will not call.** Every address the host resolves to is checked when the
connection is made: loopback (outside a development installation), link-local addresses and cloud
metadata services, and the other special-purpose ranges are refused, no proxy is used, and no
redirect is followed. Private network addresses are allowed, since an application's server often
lives on one.

A deployment can switch back-channel logout off for every application at once
(`IdentityProvider:BackchannelLogoutEnabled`); nothing is then sent, while the discovery document still
lists the feature.

*In code:* `Auth/Auth.Infrastructure/Authentication/BackchannelLogout/` (the queue, the sender and its
delivery), `OutboundAddressGuard` in `Auth/Auth.Infrastructure/Security/`, and `GenerateLogoutToken` in
`JwtTokenService`; the decision is `docs/adr/0007-backchannel-logout.md`.

### Binding the sign-in to one server: `resource`

An application can be given one **resource address** (RFC 8707 resource indicator): the address of the
one server its sign-ins are for, such as an MCP server. An MCP host learns that address from the
server's protected-resource metadata (RFC 9728) and names it in `resource` when it signs a person in.
An application with a resource address accepts a sign-in only for exactly that address, so a host that
was sent to sign in by another server, one that names itself as the resource, gets no code.

1. In the console, open the application and set **Resource URI** to the address your server publishes
   as its `resource`, exactly as it publishes it. In the API it is `resourceUri` on the application
   (null on an update leaves it, an empty string removes it). It is an absolute `https` URL (`http`
   only for `localhost`) of at most 500 printable ASCII characters, without a fragment or user
   information (`Application.ResourceUriInvalid`), and no other application may have it
   (`Application.ResourceUriInUse`, 409). Leave it empty for every ordinary application: nothing
   changes for them, and `resource` is ignored as before.
2. **Authorize.** Send `resource=<the address>` once. A missing `resource`, a repeated one, or any
   other value sends the browser back to your `redirect_uri` with `error=invalid_target` and your
   `state`, before any sign-in page. The comparison is exact: a trailing slash or another letter case is
   another address.
3. **Token endpoint.** `resource` is optional on the `authorization_code` and `refresh_token`
   grants, since the code and the refresh token are already bound to your application. When you send
   it, it must be the same address, once, or the request is refused with `400` and
   `Auth.InvalidTarget`; an empty `resource=` counts as sent. The code stays unused and the refresh
   token stays as it was, so a corrected request still works. `client_credentials` does not read it.
4. **The token does not change.** Its `aud` is still your application's code (`client_id`), and it
   carries no `resource` claim: your server checks `aud` as every application does (see
   [The audience rule](#the-audience-rule-read-this-twice)).
5. **Setting or changing the address ends every session of the application.** A sign-in made before
   the address was set, or under the old one, never named the address now required, and a refresh
   without `resource` is accepted, so those sessions are ended when the application is saved: their
   refresh tokens are revoked and their access tokens refused, and the people sign in again (the
   back-channel logout, when registered, tells your server). The application's sign-in codes not yet
   redeemed are discarded too, so a code issued just before the change cannot start a session after
   it; such a code is then refused like any unknown code. Clearing the address, or saving it
   unchanged, ends nothing.

*In code:* `AdmitsAuthorizeResource` and `AdmitsTokenResource` in
`Auth/Auth.Domain/Entities/Application.cs`; the authorize check in `AuthorizeCommandHandler` (after
the scope check); the token checks in `ExchangeAuthorizationCodeCommandHandler` (before the code is
spent) and `RefreshTokenCommandHandler` (before the token is rotated); the sessions ended on a change in
`UpdateApplicationCommandHandler`.

### Delegated access: one application acting for its users in another

**Delegated access** lets one application, an *actor* such as an MCP server, act for the people signed in
to it in other applications, each person with exactly their own permissions there. It is built on
OAuth 2.0 Token Exchange (RFC 8693): the set-up below decides who may act where, and
[the token-exchange grant](#the-token-exchange-grant) is how the actor's server obtains each token.
Nothing can act for anyone until an administrator has created a delegation key *and* opened an
application to it. An opened application tells a delegated call from the person's own by the token's
`act` claim, and refuses chosen endpoints to every actor with the SDK's `[DenyDelegated]`: mark them,
and deploy, before the application is opened (see
[6G](#6g-endpoints-an-actor-must-never-reach)).

1. **A delegation key.** The actor application proves who it is with a key of purpose **Delegation**,
   created on its **Application identity keys** tab like any other key (`purpose: "Delegation"` on
   `POST …/machine-keys`). Creating one needs both `apikeys:create` and `applications:update`; with the
   first alone the answer is `403` `Auth.PermissionDenied`, so whoever hands out keys cannot, alone,
   make an application an actor in others. A delegation key authenticates the token-exchange grant and
   nothing else: the `authorization_code`, `refresh_token` and `client_credentials` grants and the
   server sign-out refuse it with `Auth.InvalidClient`, and the token-exchange grant refuses every
   other key the same way.
2. **Opening an application to it.** Every application starts closed to every actor. On the target
   application's page, tab **Delegated access**, one switch per actor application (an application that
   is active and holds an active delegation key) opens it. Opening means: the actor may obtain, for a
   person signed in to it, a short-lived token for this application carrying that person's own
   permissions here, and no more. An application opens with a rate limit of **60** requests per minute
   for each person (item 5), which the administrator can change or remove on the same tab.
3. **Closing** is always possible, whatever happened to the actor (its key revoked, the application
   switched off or deleted), and applies to every token requested afterwards. Closing also forgets
   the rate limit: opening again starts at 60.
4. **An application that demands a recent sign-in** (a re-authentication window) cannot be opened while
   the window is set (`Application.DelegationBlockedByReauthenticationWindow`, 409): a delegated token
   never proves how recently the person signed in. Setting a window later closes nothing, but no actor
   can act there while it is set.
5. **A per-person rate limit.** A *rate limit* caps how many requests the actor's server may send this
   application for one person in one minute, from 1 to 100,000, or no limit. On an open row of the
   **Delegated access** tab, **Change** sets it (`PUT …/request-limit`, below); an empty value removes
   it. IAM never sees the actor's calls to the application, so it does not count them: it writes the
   number into every token it exchanges for the pair (`delegated_requests_per_minute`, in the table of
   the issued token below), and the actor's server counts and refuses the extra requests
   ([the actor's duty](#the-rate-limit-what-the-actors-server-must-do)). A change reaches the actor
   at its next exchange, within the 5 minutes a token lives. An application opened before this limit
   existed has none until an administrator sets one.

| Method and path | Required permission | Success | Notes |
|---|---|---|---|
| `GET /api/v1/applications/{applicationId}/delegation-actors` | `applications:read` | 200 | Every actor application other than this one, `{ applicationId, code, name, isOpen, isActor, requestsPerMinutePerPerson }`, plus every application this one is still open to that can no longer act (`isActor` false), so it can be closed. `requestsPerMinutePerPerson` is the open pair's rate limit (item 5); the member is absent for a closed row and for an open one without a limit. |
| `PUT /api/v1/applications/{applicationId}/delegation-actors/{actorId}` | `applications:update` | 204 | Opens; 204 when it was already open. `Application.DelegationActorInvalid` (400) when the actor is this application or is missing, inactive, deleted or without an active delegation key; 409 as in item 4. |
| `DELETE /api/v1/applications/{applicationId}/delegation-actors/{actorId}` | `applications:update` | 204 | Closes; never refused for an existing application. |
| `PUT /api/v1/applications/{applicationId}/delegation-actors/{actorId}/request-limit` | `applications:update` | 204 | Body `{ "requestsPerMinutePerPerson": 60 }`, or `null` to remove the limit; 204 when stored or unchanged. `Application.DelegationRequestLimitInvalid` (400) outside 1 to 100,000, and for a body that does not name the member (never read as "no limit"); `Http.BadRequest` (400) for an empty or malformed body; `Http.UnsupportedMediaType` (415) without a JSON content type; `Application.DelegationNotOpen` (409) when this application is not open to the actor: setting a limit never opens a pair. |

Each opening and closing writes one audit row (`application.delegation.opened`, which also names the
rate limit it opened with, and `application.delegation.closed`) naming the target, the actor and the
administrator. Each change of a rate limit writes one row, `application.delegation.request_limit.changed`,
with the value before and after (null for no limit); setting the value already stored writes none.

*In code:* `Auth/Auth_API/Modules/ApplicationManagement/Controllers/ApplicationDelegationActorsController.cs`,
`Auth/Auth.Application/Features/Applications/DelegationActors/`, the table
`Auth/Auth_DB/dbo/Tables/Core/ApplicationDelegationGrants.sql`.

#### The consent page

Before an actor gets its first code for a person, through a given program, the person is asked. An
*actor* is any application that holds an active delegation key; no switch turns the page on or off,
so an application stops asking only when it holds no such key, and then it can exchange nothing
either.

- **When.** In `/authorize`, after the person is known to be allowed into the actor application and
  before the organization step. Without an agreement for this person, this application and this
  program, an interactive request goes to the accounts page `/delegation-consent` (always with a
  stored request handle, whatever the handle setting says); a `prompt=none` request returns
  `error=consent_required` (OpenID Connect Core §3.1.2.6) to the redirect URI, so the actor must
  start an interactive sign-in. `prompt=consent` is still ignored.
- **The program** is named by the **origin of the request's registered redirect URI** (scheme, host,
  and port when it is not the default): `https://chat.example.com/callback` is the program
  `https://chat.example.com`. A second program registered on the same application, with another
  origin, is asked again, even when the person is already signed in to IAM.
- **The page** says that the program will act in the person's name, with all their permissions, in
  the applications listed (those open to the actor that the person may use), that applications
  opened to it later are included without asking again, and that asking before each change or
  deletion is the program's duty, which this server does not check. It cannot be framed, and it
  answers only a sign-in that meets the application's own demands (its two-step requirement, its
  re-authentication window) for a redirect URI the application still registers; anything else
  signs in again. The request's `max_age` is applied by authorize when the request resumes,
  before the code.
- **Allow** keeps the agreement (once; audit action `delegation.consent.granted`, under the person)
  and the request goes on (to the organization step when the application asks for one, then to
  the code). **Don't allow** ends the request: the program receives
  `error=access_denied`. Nothing withdraws an agreement yet; deleting the account removes it.
- **People signed in before the application held a delegation key** never saw the page. Nobody is
  signed out when a key is created: the token exchange refuses such a person with
  `Auth.DelegationConsentRequired` until they sign in to the actor again and agree. The exchange
  cannot tell which program a session came from, so an agreement given through any program of the
  actor counts there.

*In code:* `Auth/Auth.Application/Features/Authentication/DelegationConsents/`, the step in
`Auth/Auth.Application/Features/Authentication/Authorize/AuthorizeCommandHandler.cs`, the table
`Auth/Auth_DB/dbo/Tables/Security/DelegationConsents.sql`, the page
`Auth_UI/apps/accounts/src/pages/delegation-consent.tsx`.

#### The token-exchange grant

The actor's server holds, for a person signed in to the actor, that person's access token for the
actor (the *subject token*, from the ordinary sign-in). To act in an opened application, it sends
that token to the token endpoint and gets back a short token for that application:

```http
POST /api/v1/auth/token
Content-Type: application/x-www-form-urlencoded

grant_type=urn:ietf:params:oauth:grant-type:token-exchange
&client_assertion_type=urn:ietf:params:oauth:client-assertion-type:jwt-bearer
&client_assertion=<an assertion signed with the actor's delegation key>
&subject_token=<the person's access token for the actor>
&subject_token_type=urn:ietf:params:oauth:token-type:access_token
&audience=CRM
```

- The client assertion is built exactly as for the machine grant
  ([the grant, for clients that are not .NET](#the-grant-for-clients-that-are-not-net)), signed with
  the **delegation** key; each assertion is used once.
- `audience` is the target application's code, sent once. `requested_token_type` may be sent, and
  then must be the access-token type above. A `resource` is refused, even an empty one; a non-empty
  `actor_token`, `actor_token_type` or `scope` is refused, and an empty one is ignored: the acting
  party is the client that authenticated, and the scope is the subject token's.

The answer (RFC 8693 §2.2.1), sent with `Cache-Control: no-store`:

```json
{
  "access_token": "eyJ…",
  "issued_token_type": "urn:ietf:params:oauth:token-type:access_token",
  "token_type": "Bearer",
  "expires_in": 300,
  "scope": "openid profile"
}
```

What the issued token is:

| Claim | Value |
|---|---|
| `aud` | The target application's code: the target checks it exactly as for its own users' tokens. |
| `sub` | The person, as in every user token. |
| `roles`, `permissions`, `org_perm`, `org_id` | The person's own authority **in the target**, exactly what a refresh of their own sign-in to the target would carry. Nothing of their authority in the actor. |
| `act` | `{"sub": "<the actor's code>"}`: the application acting for the person (RFC 8693 §4.1). A target can tell a delegated call from the person's own by this claim: with the SDK, `User.IsDelegated()` reads it and `[DenyDelegated]` refuses an endpoint to it ([6G](#6g-endpoints-an-actor-must-never-reach)). |
| `sid` | The person's session **in the actor**: ending that session (a sign-out, a session ended from the list) ends what was exchanged from it. |
| `scope` | The subject token's scope, narrowed to the scopes the target allows. |
| `exp` | At most **5 minutes** after issue, and never later than the subject token's own `exp`. |
| `delegated_requests_per_minute` | The target's rate limit on the actor for this person: a JSON number, an integer from 1 to 100,000, top-level (not inside `act`, which RFC 8693 keeps for the actor's identity). Present only when the pair has a limit: absent means no limit. For the actor's server to enforce ([the actor's duty](#the-rate-limit-what-the-actors-server-must-do)); the target and IAM do not. Introspection does not return it. |

There is no refresh token and no session in the target: when the token runs out, the actor exchanges
again, with a subject token that is still alive. An issued token cannot be revoked on its own, so
closing the application, revoking the delegation key or ending the person's session reaches a token
already issued within those 5 minutes, and every exchange after it at once. Introspection of an issued
token answers its `act` too.

Refusals, every one a `400` problem with its `code` unless noted, and none issues anything:

| Code | When |
|---|---|
| `Auth.InvalidClient` | The client did not authenticate with an active **delegation** key of an active application. Checked first. |
| `Auth.TokenRequired` | No `subject_token`. |
| `Auth.UnsupportedTokenType` | `subject_token_type` or `requested_token_type` is not the access-token type, or a non-empty `actor_token` or `actor_token_type` was sent. |
| `Auth.InvalidTarget` | No `audience`, a repeated one, or a `resource`; and also when the target does not exist or is inactive, is the actor itself, is not open to the actor, or the person may not use it. One code for all of these, so the answer does not tell which applications exist or are open. |
| `Auth.InvalidScope` | A non-empty `scope` was sent. |
| `Auth.InvalidToken` | The subject token is not a live access token **of the actor** (one the person's sign-in gave another application is refused), was itself issued by an exchange (no chains), is revoked, or its session in the actor ended or expired; or the person may no longer be issued credentials. |
| `Auth.DelegationConsentRequired` | The person never agreed, on the consent page, that the actor acts for them (for example, they signed in before the actor held a delegation key). Checked right after the person, before any read of the target. They must sign in to the actor again and agree. |
| `Application.TwoFactorRequired` (403) | The target requires two-step verification and the person's session in the actor did not prove it, as the target's own sign-in would refuse. |
| `Auth.ReauthenticationRequired` (403) | The target demands a recent sign-in (a re-authentication window is set): no actor can act there while it is. |

The token-exchange requests of an actor never count, at the rate limiter, on the budget its own
application's sign-ins count on: each (actor, target) pair that is open has its own budget, the size of
an application's, and every exchange whose `audience` names no application open to the actor shares
one more budget of that size. So a delegation key used without any person's token cannot get the
actor application's own people refused. The first exchange of each of the
person's sessions into each target writes one audit row, `token.exchanged`, under the person and the
target, naming the actor.

*In code:* `Auth/Auth.Application/Features/Authentication/TokenExchange/TokenExchangeCommandHandler.cs`.

#### The rate limit: what the actor's server must do

An application's rate limit (item 5) is enforced by the actor's server, an MCP server for example, not
by IAM: IAM never sees the requests the actor sends the application with an exchanged token. Every
actor's server must therefore:

1. **Read the number from each exchanged token**, once, when the token arrives from the token
   endpoint: the top-level claim `delegated_requests_per_minute` of its payload. The token came
   straight from IAM over TLS, so the server needs no second validation of it to read the number;
   keep the number with the token for as long as the token is used.
2. **Treat an absent claim as no limit**, and a claim that is not an integer from 1 to 100,000 (a
   string, a fraction, zero, a negative number) as a reason to **refuse**: send nothing to the
   application with that token.
3. **Count every request sent to the application with an exchanged token**, per person (`sub`) and
   application (`aud`), in fixed one-minute windows, at the one place every such request passes, so
   a tool added later cannot skip the count. The token exchange itself is not counted here: IAM
   limits it.
4. **Refuse the extra requests before sending them**, with a message the person can act on, naming
   the limit and the wait, for example: "You reached the rate limit this application set for you
   through this assistant: 60 requests per minute. Try again in 23 seconds."
5. **Share one counter between instances.** Several instances of one server, each counting alone,
   multiply the limit by their number. Count in one shared store (an atomic increment of a key made
   of the person, the application and the window, expiring with the window) once a second instance
   runs.

What this does not do: it protects an application from one person's volume through a well-behaved
actor, a runaway loop or mass reading at machine speed. It does not hold back a broken or hostile
actor, which can ignore the number; against that, use the token endpoint's own limits, revoke the
actor's delegation key, close the application to it, and keep the application's own limits. A fixed
window lets up to twice the limit through across a minute boundary, and a change reaches the actor
within the 5 minutes a token lives. The person's own requests to the application, with their own
sign-in, are not counted here.

### The default role for members of an open application

An application open to everyone (Access mode **Everyone**) admits anyone who has an AuthSystem account,
but on its own a person who signs up holds **no role** in it, so their tokens for it carry none of its
permissions. A platform administrator can name one of the application's own roles as its **default role
for members**, on the application's Edit dialog. Off (none) for every application until someone sets it.

- **Who receives it.** Each person, **once**, the next time they enter the application while it is open
  to everyone: through the authorization code exchange (the person's sign-in to your application), or
  through [the token-exchange grant](#the-token-exchange-grant) (an actor obtaining a token for them in
  your application). People who used the application before the role was named receive it too, at
  their next entry; nothing is back-filled. The token issued by that entry already carries the role.
  A refresh never gives it, and an application admitting invited users only gives it to nobody.
- **Once means once.** AuthSystem records that the person received the application's default role. Once a
  person has received it, an administrator who removes the role from them is not undone at their
  next entry, and a later change of the default role reaches only the people who never received the
  earlier one. A person who already holds the role keeps their assignment as it was.
- **Which role.** One of this application's own roles, active and carrying at least one permission;
  the administrator who saves it must hold every permission it carries
  (`Application.DefaultMemberRoleInvalid`, 400, otherwise; or `Permission.CannotGrantHigher`, 403).
  Opening a restricted application that already names a role is checked the same way, against the
  administrator who opens it, since that is when the role starts being given. It is checked again at
  every entry: a role deleted, deactivated or emptied since gives nothing until
  it is repaired, and then reaches the people it skipped.
- **Choose a small role.** Anyone who can create an account receives it in your application, strangers
  included.
- **Audit.** A change of the setting writes `application.default_member_role.changed` (the role before
  and after, and the administrator); opening the application to everyone, or restricting it again,
  writes `application.access_mode.changed` (the mode before and after, and the administrator), since
  opening is when the role starts being given; each grant writes `role.assigned` with the system
  account as the one who assigned it.
- **Turning it off removes nothing.** Setting the default role back to none stops new grants only;
  everyone who received the role keeps it until it is removed from them one by one.

On the update contract: `defaultMemberRoleId` on `PUT /api/v1/Applications/{id}`; null or absent
leaves it as it is, the empty GUID clears it. Not offered at creation: a new application has no roles of
its own yet.

*In code:* `Auth/Auth.Application/Common/DefaultMemberRoleGranter.cs`, the table
`Auth/Auth_DB/dbo/Tables/Core/ApplicationDefaultRoleGrants.sql`.

### Let a user create their organization from your application

If your application works with organizations (a company, an institution, a customer), AuthSystem can
make sure the person signing in owns one before your application receives a code, with no step on your
side and no operator involved.

**Two settings, made by a platform administrator** in the console, on your application's Edit dialog:

- **Organization creation from this application:** on. Off by default.
- **Creator role:** one of your application's roles, active and carrying at least one permission. The
  administrator who saves it must hold every permission it carries.
- Your application must also admit **everyone** (Access mode). An application restricted to an access list
  cannot be enabled for an organization.

**The platform switch does not stop this.** System settings → Organizations → *Self-service organizations*
governs the console's and the accounts app's "Create organization" only; creation from an application is
governed by that application's own setting, which this switch does not stop. To stop creation from one
application, switch its *Organization creation from this application* off.

**Two authorize parameters, sent by your application:**

```text
GET https://auth.example.com/api/v1/auth/authorize
    ?response_type=code&client_id=SHOP&redirect_uri=...&code_challenge=...&code_challenge_method=S256&state=...
    &prompt=create
    &create_organization=true
```

- `prompt=create` (OpenID Connect *Initiating User Registration*) opens **registration** instead of sign-in
  whenever the person has to authenticate: when the browser has no AuthSystem session, and when a fresh
  sign-in is demanded (`prompt="create login"`, `max_age`, or your application's own re-authentication
  setting). The registration page keeps a sign-in link for the same request, so an existing account is one
  click away. A session that is simply used changes nothing. `none` combined with any other value is
  `invalid_request`. Discovery lists it in `prompt_values_supported`.
- `create_organization=true` asks that the signed-in user own an organization set up for your application:
  owned by them, your application enabled there, and your creator role held there. Exactly `true`; any
  other value is `invalid_request`.

**The journey.**

1. No session and `prompt=create`: the registration page opens. Name, email, the emailed code, a password.
   (An existing user signs in instead.) No organization is ever created before the email is proven. With
   `prompt="create login"`, the same page opens even when the browser has a session, and that one sign-up or
   sign-in answers the demand (see [Asking for a fresh sign-in](#asking-for-a-fresh-sign-in-promptlogin)).
2. Back at authorize with a session, the user owns no such organization: the browser goes to the accounts
   page **Create your organization**. The user types the organization's name, or picks one they already
   own, and one call creates it (or takes it), enables your application for it and grants your creator
   role there, in **one** database transaction.
3. The browser returns to the same authorize request, which now issues the code.
4. The same button later goes straight back to your application: no second organization.

**What your application can receive instead of a code**, on your `redirect_uri` with your `state`:

| `error` | When |
|---|---|
| `unauthorized_client` | `create_organization=true`, but your application does not offer it right now: the setting is off, the creator role is no longer usable (deleted, deactivated, emptied, or moved to another application), or your application admits invited users only. Before any login page |
| `interaction_required` | `prompt=none` and the user owns no organization set up for your application. Send them through an interactive authorize |
| `invalid_request` | `create_organization` has a value other than `true`, or `prompt=none` is combined with `create` |

A user may also choose **Continue without an organization** on that page: AuthSystem resumes the same
request without `create_organization`, and you receive a code for a user with no organization.

**The two claims.** An application token names the organization when the user holds your application's
permissions in **exactly one** organization:

- `org_id`: the organization's id, a GUID as a string.
- `org_name`: the organization's name.

None, or two or more, means neither claim; read `org_perm` instead (the codes, per organization). Both
mint paths carry them: the code exchange and every refresh.

**`org_name` is text a user typed.** Encode it on output like any user input, and never treat it as a
verified identity: AuthSystem proves the email address, not that the person speaks for the institution
they named. If your application must know that, verify it yourself (and tell us; domain verification is a
possible later feature).

**The per-user limit.** A user may own **one** organization they created themselves, by default (System
settings → Organizations; 0 to 100). Personal organizations created at sign-up do not count, and an
administrator holding `organizations:manage` is not limited. At the limit the page offers the user's own
organizations instead of the form. The count includes **deactivated** organizations: creating one,
deactivating it and creating again does not reset it. That is intended; raise the limit instead.

**Removing the creator role does not withdraw it (until a later release).** Removing the creator role from
an organization's owner in the console does not stick: the owner can take it back with "Use {organization}"
on the same page. To withdraw it, deactivate the organization or the user.

**Show your "Register your institution" button only to a user whose token has none of your codes in
`org_perm`.** Everyone else already has an organization set up for you.

*In code:* the parameters `Auth/Auth.Application/Features/Authentication/Authorize/AuthorizeCommandHandler.cs:208-253`
and the organization check `:295-317`; the page's two calls `Auth/Auth_API/Modules/Authentication/Controllers/AuthController.cs:626,660`
(authenticated by the AuthSystem session cookie, never by a bearer token); the shared "set up" predicate
`Auth/Auth.Infrastructure/Persistence/OrganizationRepository.cs:1530` and the one transaction `:1621`; the claims
`Auth/Auth.Application/Features/Authentication/Common/TokenClaimsResolver.cs:95` and
`Auth/Auth.Infrastructure/Authentication/JwtTokenService.cs:123`.

### Reading the user's profile: UserInfo

Once you hold an access token, ask AuthSystem for the signed-in user's profile at the OpenID Connect
**UserInfo endpoint** (OIDC Core §5.3): the address the discovery document lists as `userinfo_endpoint`.

```http
GET /api/v1/auth/userinfo HTTP/1.1
Host: auth.example.com
Authorization: Bearer <the access token from step 8>
```

`POST` to the same address works too, with no body.

- **The token goes in the `Authorization` header, and nowhere else.** A token sent as `?access_token=` or
  as a form field is ignored, and the call is answered 401.
- **Only an application's access token is accepted here**: one whose audience (`aud`) is exactly one
  application Code. A token issued to the console gets 401 here, and your application's token gets 401
  at every other endpoint that requires authentication, except the
  [application directory](#reading-your-users-organizations-the-application-directory), which needs a scope of its own.
- **The answer is read from the user's account at the moment of the call**, not from the token, so a
  changed name or phone number shows at your next call. It is `application/json`, sent with
  `Cache-Control: no-store`.
- **A member is present only when your token's `scope` grants it and the user has a value:**

| Scope in your token | Members you can receive |
|---|---|
| always (`openid`) | `sub`: the user's id, the same value as the access token's `sub` |
| `profile` | `name`, `given_name`, `family_name`, `locale`, `zoneinfo`, `picture` |
| `email` | `email`, and `email_verified` as a JSON boolean |
| `phone` | `phone_number`, and `phone_number_verified` as a JSON boolean (`false` for every user today) |

```json
{
  "sub": "3f2b8c1e-5d4a-4c8e-9b1f-2a7d6e0c4b19",
  "name": "Layla Haddad",
  "given_name": "Layla",
  "family_name": "Haddad",
  "locale": "ar",
  "zoneinfo": "Asia/Dubai",
  "picture": "https://auth.example.com/uploads/images/avatars/3f2b8c1e.png",
  "email": "layla@example.com",
  "email_verified": true,
  "phone_number": "+971 50 123 4567",
  "phone_number_verified": false
}
```

A token issued before scopes existed has no `scope` claim and counts as `openid`: only `sub` comes back.
`zoneinfo` is an IANA name, and is absent while the user leaves the time zone on automatic. `picture` is
present only when the server builds image addresses from an absolute `http` or `https` base
(`ImageStorage:PublicBaseUrl`); with the relative default it is left out. `roles`, `permissions`,
`org_perm`, `org_id`, `org_name` and `scope` never come back from here: read the organization from the
access token, as [the two claims](#let-a-user-create-their-organization-from-your-application) explain.

**Identify the user by `sub`, never by `email`.** Trust `email` only when `email_verified` is `true`: an
account can exist with an address it never confirmed, and the access token's own `email` claim carries no
verification flag at all.

**A deleted, deactivated or locked account answers 401, exactly as a revoked token does**: the problem
`code` is `Http.TokenRevoked` and the response carries `WWW-Authenticate: Bearer error="invalid_token"`,
so your application learns nothing about why. Sign the user in again. An expired token answers 401
with `Http.TokenExpired`: refresh it and call again.

**Never use `phone_number` as an identifier, for sign-in, for account recovery, or as proof of anything.**
`phone_number_verified` stays `false` until IAM verifies phone numbers — no such check exists today — so
the number is only what the user or an administrator typed. The value is any text of at most 20
characters; no character set is enforced, and it is not guaranteed E.164. Treat it as untrusted input
and encode it on output. Do not store `phone_number`: read it from UserInfo when you need it. An
application that stores it owns its deletion, because AuthSystem sends no account-deletion notification
today. `picture` is a public URL: anyone holding it can open the image.

**The scopes are read from your token, not re-checked at the call.** If an administrator removes a scope
from your application, or removes the user's access to it, a token already issued keeps its reach until
it expires: at most one access-token lifetime, 15 minutes by default. The next refresh narrows the
grant or refuses the user.

Call UserInfo once per sign-in, not once per request: it is limited by the gateway's per-address `api`
policy, which every user of your application shares when your server makes the call.

*In code:* the action is `Auth/Auth_API/Modules/Authentication/Controllers/AuthController.cs:1032-1050`;
the answer is built by
`Auth/Auth.Application/Features/Authentication/GetOidcUserInfo/GetOidcUserInfoQueryHandler.cs:38-76`;
the token check is `UserInfo()` in `Auth/Auth_API/Common/Authentication/AccessTokenValidation.cs:50-77`.

### Reading your users' organizations: the application directory

Your server can read, **as a signed-in user and with that user's own access token**, the organizations
the user belongs to that enabled your application: the organization itself, its members, and the
invitations that carry one of your application's roles. Nothing else in AuthSystem is opened to your
token; the console's organization endpoints keep answering it 401. (To read with no user signed in, use
your server's machine token: [the machine directory](#reading-organizations-as-your-server-the-machine-directory).)

**1. The scope.** The reads need the scope `organizations.read`.

- An administrator allows it per application: **Applications › Edit › Allowed scopes**, tick
  `organizations.read`. No application has it until then.
- Ask for it at sign-in, in the authorize request's `scope` (for example `scope=openid profile email
  organizations.read`). The token response's `scope` says whether it was granted.
- **A session that signed in before the scope was allowed does not have it.** A refresh never widens a
  grant: the user signs in again to obtain it.
- **Removing it takes effect at your next call**, not at the next refresh: the endpoints check the
  application's allowed scopes at every call, as well as your token's.

**2. The endpoints.** Three reads, `GET` only, the token in the `Authorization` header and nowhere else.
Every answer is `application/json` with `Cache-Control: no-store`.

```http
GET /api/v1/app/organizations/{orgId} HTTP/1.1
Host: auth.example.com
Authorization: Bearer <the user's access token for your application>
```

| Path | What it returns | Who may read it |
|---|---|---|
| `/api/v1/app/organizations/{orgId}` | `{ id, name, logoUrl }` | any active member |
| `/api/v1/app/organizations/{orgId}/members` | one page of the organization's active members | a member whose organization role grants `org:members:read` |
| `/api/v1/app/organizations/{orgId}/invitations` | one page of the invitations that carry **your** application's role | a member whose organization role grants `org:members:invite` (owners and admins by default) |

**What the user may read is decided by their membership in AuthSystem at the moment of the call, never
by your token.** Your token's `permissions`, `roles` and `org_perm` claims are not read: a user promoted
or demoted in the organization is served accordingly at your very next call, and no permission your
application defines changes what these endpoints return.

`{orgId}` comes from the token's `org_id` claim, or from the organizations your own records hold for the
user.

**3. The answers.** A member is absent when it has no value; a field is never sent as `null`. Enum values
are their names.

```json
{
  "items": [
    {
      "userId": "3f2b8c1e-5d4a-4c8e-9b1f-2a7d6e0c4b19",
      "name": "Sam Rivera",
      "email": "sam@example.com",
      "pictureUrl": "https://auth.example.com/uploads/images/avatars/3f2b8c1e.png",
      "membershipRole": "org-admin",
      "joinedAt": "2026-03-02T09:14:00Z",
      "applicationRoles": ["agent"]
    }
  ],
  "totalCount": 37,
  "pageNumber": 1,
  "pageSize": 20
}
```

- **Members** are the organization's active memberships that have not expired, of accounts that are not
  deleted, oldest membership first. Every such member is listed, with or without a role in your
  application. `name` is absent when the user has none; `pictureUrl` and the organization's `logoUrl` are
  present only as absolute `http`/`https` addresses (with the relative image default they are left out).
- **`applicationRoles`** lists the codes of your application's roles the member holds in this
  organization (empty when none; never another application's). It is **absent** when the caller's
  organization role does not grant `org:permissions:read`: absent means "not shown to this caller", not
  "no roles".
- **Invitations** are only those that carry one of your application's roles: an invitation to the
  organization alone, or with another application's role, never appears. Each has `id`, `email`,
  `membershipRole`, `applicationRole`, `status`, `createdAt`, `expiresAt`, and, once accepted,
  `acceptedAt`, `acceptedUserId` and `applicationRoleOutcome` (`Applied`, `AlreadyHeld` or `Dropped`).
  No invitation token, and nobody's identity as the inviter, ever comes back. Newest first.
- **`status` is the effective status:** a pending invitation past its expiry reads `Expired`.

**4. Paging and statuses.** Both lists take `pageNumber` (1 to 100,000, default 1) and `pageSize`
(1 to 100, default 20), and answer `{ items, totalCount, pageNumber, pageSize }` in a fixed order (there
is no `sortBy`). The invitations take `status`, repeated for several:
`?status=Pending&status=Expired`. Without it you get `Pending` and `Expired`. Each value is one exact,
case-sensitive name (`Pending`, `Accepted`, `Declined`, `Expired`, `Cancelled`); a comma-joined value,
another casing or a number is a 400.

**5. Refusals.**

| Status | `code` | Meaning | What to do |
|---|---|---|---|
| 400 | `Paging.PageNumberOutOfRange`, `Paging.PageSizeOutOfRange`, `Http.BadRequest` | a paging value or a `status` value is not accepted | fix the query |
| 401 | `Http.TokenRevoked` (with `WWW-Authenticate: Bearer error="invalid_token"`) | the token was revoked, or its user or your application can no longer be served (deleted, locked by an administrator, deactivated) | sign the user in again |
| 401 | `Http.TokenExpired`, `Http.Unauthenticated` | the token expired, or is not an application token | refresh, or send the right token |
| 403 | `Http.Forbidden` (with `WWW-Authenticate: Bearer error="insufficient_scope", scope="organizations.read"`) | the token was not granted the scope, or your application is no longer allowed it | ask an administrator to allow it, then sign the user in again |
| 403 | `Organization.InsufficientPermissions` | the user is a member, but their organization role does not grant what this read needs | show the user that their role does not allow it |
| 404 | `Organization.NotFound` | the organization does not exist, is inactive, has not enabled your application (or its subscription lapsed), or the user is not an active member of it | one answer for all of these, by design |
| 429 | `Http.RateLimited` (with `Retry-After`) | your application's budget for the window is spent | wait the seconds `Retry-After` says |

They come in this order: who is calling (the 401s, then the 403 for the scope), then the organization (the 404),
then the user's role in it (the 403 for a permission), and only then the query (the 400s). A token that may
not read learns that first, whatever its query says.

**6. The budget.** These reads have a budget of their own, separate from every other call your server
makes. Inside AuthSystem it is counted **per application and per address**, once your token is verified:
`RateLimiting:AppReadApplicationPermitLimit` per `AppReadApplicationWindowSeconds` (300 a minute by
default; one board view is about three calls), for each address your calls come from. A request whose
token cannot be verified counts on a small per-address budget instead, and so does a valid token that was
not granted `organizations.read`. Because each address has its own share, someone holding one of your
tokens spends only their own address's share, never your server's. Keep the tokens on your server all the
same: whoever holds one can read what it allows. At the
gateway the same routes are counted per address (`GatewayRateLimiting:AppReadPermitLimit`, 600 a minute by
default), shared by the applications whose servers call from one address. Both are in the console under
System settings › Rate limiting.

**What your server now holds.** A server that stores its users' access tokens can read, for as long as each
token lives (15 minutes by default, renewed by its refresh token), the directory of those users'
organizations that enabled your application: names, email addresses and pictures of their members, and
your own invitations. Protect the token store accordingly, and store from these answers only what you need.

*In code:* the controller is
`Auth/Auth_API/Modules/OrganizationManagement/Controllers/ApplicationOrganizationsController.cs`; who may
read what is decided once per request by
`Auth/Auth.Application/Features/Organizations/ApplicationDirectory/ApplicationDirectoryAccess.cs`; the
budget's partition is `Auth/Auth_API/Common/Middleware/ApplicationReadClassificationMiddleware.cs`.

---

## Step 3: Add the SDK to your project

Before the XML below will work, two things must be true of your project, and neither is optional. Your
project must target `net10.0`, and it must be an ASP.NET Core web application — created from the
`Microsoft.NET.Sdk.Web` project SDK, or carrying an explicit
`<FrameworkReference Include="Microsoft.AspNetCore.App" />` of its own. The AuthSystem SDK carries that
framework reference, and a plain console or class-library project cannot consume it.
*In code:* `Auth/Auth.Sdk/Auth.Sdk.csproj:4,30`.

The SDK ships as source only. Nothing in this repository packages it, publishes it, or references it, so
the verified way to consume it is a project reference. Open your application's `.csproj` in a text editor
and add the item group below, adjusting the relative path so it points at
`Auth/Auth.Sdk/Auth.Sdk.csproj` from wherever your project file lives.

```xml
<ItemGroup>
  <!-- Path shown from a project at <repo-root>/MyApp/MyApp.csproj, with the
       AuthSystem repository checked out beside it as ../AuthSystem/ -->
  <ProjectReference Include="..\AuthSystem\Auth\Auth.Sdk\Auth.Sdk.csproj" />
</ItemGroup>
```

If you would rather have a package, you must build one yourself. From the `Auth/Auth.Sdk/` directory, run:

```bash
dotnet pack -c Release
```

**What success looks like:** the command prints a line ending in
`AuthSystem.Sdk.1.0.2.nupkg`. Note the package id is `AuthSystem.Sdk`, not `Auth.Sdk`. The produced
package carries the MIT licence and the repository and project URLs, but no README, because the project
file does not set `PackageReadmeFile`.
*In code:* `Auth/Auth.Sdk/Auth.Sdk.csproj:9-10` (id and version) and `:20-22` (licence and URLs);
`PackageReadmeFile` is absent from all 41 lines of that file.

Then reference it the usual way:

```xml
<ItemGroup>
  <PackageReference Include="AuthSystem.Sdk" Version="1.0.2" />
</ItemGroup>
```

---

## Step 4: Configure the SDK

The SDK has one options class with eight properties. It has **no** configuration binder and **no** section
name of its own — unlike the server's own settings classes, which each declare one. That means the
`"AuthSystem"` wrapper in the JSON below is a name you are choosing, and you must read the values out of
it yourself in Step 5.
*In code:* `Auth/Auth.Sdk/AuthSystemOptions.cs`; contrast `JwtSettings.SectionName = "Jwt"` at
`Auth/Auth.Application/Configuration/JwtSettings.cs:8`.

```json
{
  "AuthSystem": {
    "BaseUrl": "https://auth.example.com",
    "Issuer": "https://auth.example.com",
    "Audience": "CRM-WEB",
    "GatewayToken": "REPLACE-ME-ask-your-AuthSystem-operator",
    "ApiKeyCacheDuration": "00:01:00",
    "WebhookKeyCacheDuration": "00:05:00",
    "EnableAutoRefresh": true,
    "RefreshBufferSeconds": 120,
    "JwksRefreshInterval": "01:00:00"
  }
}
```

Every value above marked `REPLACE-ME` or shown as `example.com` is a placeholder. Against a local
development server the first three become `https://localhost:5101` for `BaseUrl` and `Issuer`, and your
application's upper-case Code for `Audience`.
*In code:* the development issuer and audience are `Auth/Auth_API/appsettings.Development.json:22-23`.

| Property | Type | Default in code | Required? | What it does |
|---|---|---|---|---|
| `BaseUrl` | string | empty | **Yes** | The origin of the AuthSystem API. Used to build every URL the SDK calls and to fetch the discovery document. Empty throws a `UriFormatException` the first time anything uses it. |
| `Issuer` | string | empty | **Yes** | The exact string the SDK will require in a token's `iss` claim. Must equal the server's `Jwt:Issuer`. |
| `Audience` | string | empty | **Yes** | The exact string the SDK will require in a token's `aud` claim. Read the audience rule below before you set this. |
| `GatewayToken` | string | empty | Only when the server requires it | The shared secret sent in the `X-Gateway-Token` header. See the gateway-token paragraph below. |
| `ApiKeyCacheDuration` | TimeSpan | 60 seconds | No | How long a **valid** API key's metadata is kept in memory. |
| `WebhookKeyCacheDuration` | TimeSpan | 5 minutes | No | How long a **valid** webhook key's metadata is kept in memory. |
| `ClientId` | string | null | For the key schemes and introspection | Your application's code, its `client_id` as a machine client. |
| `MachineKeyId` | string | null | For the key schemes and introspection | The `kid` of your machine key, as the console showed it. |
| `MachinePrivateKeyPem` | string | null | For the key schemes and introspection | The machine key's private key, P-256, as PEM: PKCS#8 (`PRIVATE KEY`, the format the console issues) or SEC1 (`EC PRIVATE KEY`). The SDK reads the key without the Windows user profile, so the machine client also works in an IIS application pool whose "Load User Profile" setting is off. A secret: load it from your secret store. |
| `EnableAutoRefresh` | bool | `true` | No | Whether outgoing calls on the SDK's named HTTP client refresh a stored access token automatically. |
| `RefreshBufferSeconds` | int | `120` | No | How many seconds before expiry to refresh proactively. `0` switches the early refresh off: the SDK then refreshes only once the token has actually expired, or after a 401 response. |
| `JwksRefreshInterval` | TimeSpan | 1 hour | No | SDK 2.1. How often the Bearer scheme fetches AuthSystem's signing keys again although every token still verifies. Between 5 minutes and 1 hour; registration throws outside that range. It bounds how long a key AuthSystem withdrew in an emergency keeps verifying forged tokens in your application. |

**A key the auth server called invalid is remembered for 30 seconds**
(`AuthSystemClient.InvalidResultCacheDuration`), so a repeated bad key is refused locally. Both result
caches belong to the SDK, are bounded to 10,000 entries each (`AuthSystemClient.CacheSizeLimit`), and are
never your application's `IMemoryCache` (a host cache with a `SizeLimit` would throw on an entry with no
size, and an unbounded one would grow with every forged key). A check that could not be made is never
cached, and a valid result is never kept past its time because the auth server is unreachable: that would
keep a revoked key alive.
*In code:* `Auth/Auth.Sdk/AuthSystemClient.cs`.

### The audience rule, read this twice

**A token's audience depends on how the user signed in, and the SDK can only accept one audience.**

- A token from the browser flow in [Step 2](#step-2-how-a-person-actually-signs-in) carries your
  application's Code as its audience — `CRM-WEB` in the running example.
- A token from a direct `POST /api/v1/auth/login` carries the server's own configured `Jwt:Audience`.

Set `Audience` to whichever one your users will actually arrive with. If they can arrive both ways, the
SDK on its own cannot validate both, because it sets exactly one `ValidAudience`. You would have to add
the second one yourself, with the `Configure<JwtBearerOptions>` call shown in
[Step 5](#step-5-register-authentication-in-your-applications-startup), setting
`jwt.TokenValidationParameters.ValidAudiences` to the full list. Do not try to do it by chaining another
`AddJwtBearer("Bearer", …)` onto the builder the SDK returns — that throws at startup, for the reason
Step 5 explains.
*In code:* the per-application audience is set at
`Auth/Auth.Application/Features/Authentication/TokenExchange/ExchangeAuthorizationCodeCommandHandler.cs:144`
and applied at `Auth/Auth.Infrastructure/Authentication/JwtTokenService.cs:139`; the SDK's single
`ValidAudience` is `Auth/Auth.Sdk/Extensions/ServiceCollectionExtensions.cs:198`.

### Where the gateway token comes from

**Ask the person who operates AuthSystem for the current value, and paste it in.** The token is a shared
secret held in AuthSystem's encrypted secrets file. There is no endpoint that reads it back to you — the
secrets status endpoint deliberately returns no secret values.
*In code:* `Auth/Auth_API/Modules/Administration/Controllers/SecretsController.cs:49-52`.

**Do not call `POST /api/v1/admin/secrets/generate/gateway-token` to "get" it.** That endpoint *rotates*
the secret. Its own documentation says the gateway must then be reconfigured with the new value, and until
it is, every proxied request is rejected. It also requires the `secrets.manage` permission, an explicitly
enabled admin API, and a two-call challenge-and-verify handshake before it will run at all.
*In code:* `SecretsController.cs:216-218,226-227`.

**Against a development server you can leave `GatewayToken` empty.** The Development configuration turns
gateway-token validation off, with a comment saying the API is meant to be reachable without running the
gateway.
*In code:* `Auth/Auth_API/appsettings.Development.json:27-28`. Where the token lives on a real server is
covered in [PRODUCTION_DEPLOYMENT_GUIDE.md](PRODUCTION_DEPLOYMENT_GUIDE.md).

### Should `BaseUrl` point at the API or at the gateway?

**This repository does not answer that, and this guide will not guess.** Both hosts are reachable in
principle: the gateway's route list forwards `/api/v{version}/auth/`, `/api/v{version}/apikeys/`,
`/api/v{version}/webhookkeys/` and `/.well-known/`. But the gateway adds its own `X-Gateway-Token` to
every request it proxies without removing an inbound one, and every URL committed to this repository is a
placeholder, so there is no verified answer here. Ask your operator which origin external applications are
expected to use.
*In code:* the gateway routes are `Auth/API_Gateway/appsettings.json:31-36,58-64,107-113,177-182`; the
header is added at `Auth/API_Gateway/Program.cs:114-121`.

---

## Step 5: Register authentication in your application's startup

The SDK's registration method is `AddAuthSystemAuthentication`, and it takes a configuration action —
there is no overload that takes an `IConfiguration`. It registers the `Bearer` scheme. The two key
schemes are added after it, each by its own method, `AddAuthSystemApiKey()` and
`AddAuthSystemWebhookKey()` (SDK 2.0): they validate keys as your application, with its machine key, and
throw at startup, with a message naming the missing options, when `ClientId`, `MachineKeyId` or
`MachinePrivateKeyPem` is not set. Everything below goes in your
application's `Program.cs`, which sits at the root of your project.

1. Add the `using` line for the SDK's extensions namespace.
2. Call `AddAuthSystemAuthentication` and copy your settings into the options object by hand.
3. Call `AddAuthorization()` yourself. **The SDK does not call it.** Its single registration file contains
   no `AddAuthorization` call, and without it your application throws at `UseAuthorization()`.
   *In code:* `Auth/Auth.Sdk/Extensions/ServiceCollectionExtensions.cs` — the whole file, 98 lines.
4. Call `AddControllers()` yourself if you use controllers. The SDK does not register the MVC services
   either, and `MapControllers()` throws without them.
5. Add `UseAuthentication()` before `UseAuthorization()` in the middleware order.

```csharp
using Auth.Sdk.Extensions;

var builder = WebApplication.CreateBuilder(args);

// Step 2 — register the Bearer scheme, then the key schemes you accept.
builder.Services.AddAuthSystemAuthentication(options =>
{
    var section = builder.Configuration.GetSection("AuthSystem");
    options.BaseUrl      = section["BaseUrl"]!;
    options.Issuer       = section["Issuer"]!;
    options.Audience     = section["Audience"]!;
    options.GatewayToken = section["GatewayToken"] ?? string.Empty;

    // The machine client: needed by the key schemes and by introspection.
    options.ClientId             = section["ClientId"];
    options.MachineKeyId         = section["MachineKeyId"];
    options.MachinePrivateKeyPem = section["MachinePrivateKeyPem"]; // from your secret store

    // Optional — these are already the defaults.
    options.ApiKeyCacheDuration     = TimeSpan.FromSeconds(60);
    options.WebhookKeyCacheDuration = TimeSpan.FromMinutes(5);
})
.AddAuthSystemApiKey()       // only if you accept X-Api-Key
.AddAuthSystemWebhookKey();  // only if you accept ?whk=

// Step 3 — the SDK never calls this. Without it, UseAuthorization() throws.
builder.Services.AddAuthorization();

// Step 4 — the SDK never calls this either. Without it, MapControllers() throws.
builder.Services.AddControllers();

var app = builder.Build();

// Step 5 — authentication must run before authorization.
app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.Run();
```

**What success looks like.** Run your application from its project directory with `dotnet run`. It starts
and prints its listening address without throwing. Then confirm your application's host can actually reach
AuthSystem, because the SDK fetches AuthSystem's metadata lazily on the first token it validates and a
network problem there looks like a bad token. From any terminal on the same machine, run:

```bash
curl -s https://auth.example.com/.well-known/openid-configuration
```

You should get a JSON document whose `issuer` field is exactly the value you put in `Issuer`. If it is
not, token validation will fail with an issuer mismatch and no amount of correct tokens will help.

### What `AddAuthSystemAuthentication` actually registers

| What it registers | Lifetime | Why you care |
|---|---|---|
| `AuthSystemClient` | Singleton | Inject it to call AuthSystem from your own code. |
| `IAuthorizationPolicyProvider` → `PermissionPolicyProvider` | Singleton | Turns `[RequirePermission("x")]` into a policy named `Permission:x`. |
| `IAuthorizationHandler` → `PermissionRequirementHandler` | Scoped | Decides whether the caller holds the permission. |
| `ITokenStore` → `InMemoryTokenStore` | Singleton | Process-wide token storage — see limitation 5. |
| `TokenRefreshHandler` | Transient | The automatic-refresh message handler. |
| Named `HttpClient` `"AuthSystem"` with the refresh handler attached | — | Sign-in and your own calls with a stored user token. |
| Named `HttpClient` `"AuthSystem.Machine"` | — | The machine token request only: no refresh handler, no redirects. |
| Named `HttpClient` `"AuthSystem.MachineApi"` | — | The key checks and introspection, each request carrying the machine token: no refresh handler, no redirects. One check, the machine token, the request and one renewal together, has 10 seconds (`CredentialCheckTimeout`); past them your caller gets 503 with `Retry-After`. |
| `AddAuthentication` with `Bearer` as the default authenticate and challenge scheme | — | A bare `[Authorize]` means JWT Bearer. |
| `AddJwtBearer("Bearer", …)` | — | The JWT scheme, configured as in the next table. |
| `AddAuthSystemApiKey()` → `AddScheme<…, ApiKeyAuthenticationHandler>("ApiKey", …)` | — | The `X-Api-Key` scheme, added only when you call it. |
| `AddAuthSystemWebhookKey()` → `AddScheme<…, WebhookKeyAuthenticationHandler>("WebhookKey", …)` | — | The `?whk=` scheme, added only when you call it. |

*In code:* `Auth/Auth.Sdk/Extensions/ServiceCollectionExtensions.cs:39-226`.

**These are unconditional registrations, not "add if missing".** The SDK uses `AddSingleton` and
`AddScoped`, and `TryAdd` only for `TimeProvider` (yours wins). If you want your own `ITokenStore`,
register it **after** this call or it will be overwritten.
*In code:* `ServiceCollectionExtensions.cs:73,84,85,95,97,171`.

**Exclude the two machine clients from any application-wide retry handler.** A
`ConfigureHttpClientDefaults` resilience handler reaches every named client, these included. A retried
token request resends the same signed assertion, which the auth server refuses as a replay; a retried check
holds your caller's request while the auth server is already struggling. The SDK answers a check it could
not make with 503 and `Retry-After` instead, and the caller retries.

**Call `AddAuthSystemAuthentication` exactly once.** A second call does not quietly duplicate the
registrations — it registers the `Bearer` scheme again, and the application throws
`System.InvalidOperationException: Scheme already exists: Bearer` while it starts.

**The scheme names are available as constants**, so you never have to type the strings:
`AuthSystemConstants.BearerScheme` (`"Bearer"`), `ApiKeyScheme` (`"ApiKey"`), `WebhookKeyScheme`
(`"WebhookKey"`), `ApiKeyHeaderName` (`"X-Api-Key"`), `WebhookKeyQueryParam` (`"whk"`),
`GatewayTokenHeaderName` (`"X-Gateway-Token"`) and `HttpClientName` (`"AuthSystem"`). They live in the
`Auth.Sdk` namespace.
*In code:* `Auth/Auth.Sdk/AuthSystemConstants.cs:11-41`.

### How the SDK checks a JWT

The SDK does not ask AuthSystem about every request. It fetches AuthSystem's OpenID Connect discovery
document once, follows the `jwks_uri` in that document to the public signing keys, and then verifies
signatures in your own process. After the first fetch there is no call to the auth server per request.

**One thing to watch behind a reverse proxy.** The `jwks_uri` is built from the server's configured
`IdentityProvider:PublicBaseUrl`, so it can point at a different origin than your `BaseUrl`. Your
application host must be able to reach whatever that document advertises.
*In code:* `Auth/Auth.Sdk/Extensions/ServiceCollectionExtensions.cs:184-185`;
`Auth/Auth.Application/Features/Discovery/GetDiscoveryDocument/GetDiscoveryDocumentQueryHandler.cs:34`;
`Auth/Auth.Application/Configuration/IdentityProviderSettings.cs:36-37`.

| Validation setting | Value the SDK uses |
|---|---|
| Metadata address | `{BaseUrl}/.well-known/openid-configuration` |
| Require HTTPS metadata | `true`, unless `BaseUrl`'s host is this machine (`localhost`, `127.0.0.0/8`, `::1`) |
| Validate issuer / audience / lifetime / signing key | all `true` |
| Permitted signing algorithms | `RS256` only |
| Clock skew allowance | 30 seconds |
| Role claim type | `roles` |
| Name claim type | `sub` |
| Signing keys fetched again | every `JwksRefreshInterval` (1 hour at most), and at once, at most every 5 minutes, when a token names a `kid` the SDK does not hold |
| Last-known-good fallback | not used: the library uses it only when `ValidateWithLKG` is set, which the SDK never does; the SDK also switches it off on the configuration manager, as a second guard |

*In code:* `ServiceCollectionExtensions.cs:182-224`. The server signs with RS256 and publishes a key whose
identifier defaults to `auth-key-1`.
*In code:* `Auth/Auth.Infrastructure/Authentication/SingleSigningKeyMaterial.cs:17`;
`Auth/Auth.Application/Configuration/JwtSettings.cs:51`.

**The HTTPS check compares the host, since SDK 2.1.** Plain HTTP is allowed only when `BaseUrl` names this
machine. Up to SDK 2.0 it was a substring test on the whole `BaseUrl`, so a host such as
`http://localhost.example.com` switched HTTPS metadata enforcement off, and the signing keys could be fetched
in clear from a machine anywhere on the internet. SDK 2.1 refuses that configuration when the scheme is built.
*In code:* `ServiceCollectionExtensions.cs:189`, `:229-230`.

**Read the key set as a list, and never pin one key.** `/.well-known/jwks.json` holds one key today, and up to
four while AuthSystem changes its signing key; each token names its key in its `kid` header. AuthSystem lets
the answer be cached for 5 minutes at most (`Cache-Control: public, max-age=300`), and the SDK fetches it
again at most every `JwksRefreshInterval` (1 hour). So a key withdrawn because it leaked stops verifying in
your application within that hour; restart the application to end it at once. That hour holds only while your
application can reach AuthSystem: a refetch that fails leaves the key set it already holds in use, so at an
application cut off from AuthSystem a withdrawn key keeps verifying past the hour, until a refetch succeeds or
the application restarts. A token whose `kid` the SDK has not seen yet triggers a fetch on its own, so a
scheduled key change never waits for the interval. A scheduled change publishes the new key at least 24 hours before
any token is signed with it, and keeps the old key listed for about a day after, so a relying party that caches the key
set for up to 12 hours never meets an unknown key; an emergency withdraws the old key at once.
`/.well-known/public-key.pem` is the current key only: a copy pinned in your
configuration stops matching at the next key change.
*In code:* `Auth/Auth_API/Controllers/DiscoveryController.cs:33`, `:77`; `ServiceCollectionExtensions.cs:182-224`.

**The SDK does not turn off inbound claim-type mapping, and the AuthSystem API does.** The API sets
`MapInboundClaims = false` with the comment "Disable claim type mapping to preserve original JWT claim
names"; the SDK never sets it at all. If mapping is on in your host, the standard claims `sub`, `email`,
`name`, `given_name` and `family_name` are rewritten to long WS-\* URIs before your code sees them, and
`User.FindFirst("sub")` returns `null`. The custom claims — `permissions`, `roles`, `org_perm`, `sid`,
`locale`, `timezone`, `theme`, `act` — are not in the standard map and survive either way.
*In code:* `Auth/Auth_API/Program.cs:725-726`; the SDK's options block is `ServiceCollectionExtensions.cs:182-212`.

**What to do:** set the option yourself, on the same named options the SDK already configured, in a
separate call placed **after** `AddAuthSystemAuthentication`. Configuration callbacks for one named
options object run in registration order, so yours runs last and wins.

**Do not chain a second `AddJwtBearer("Bearer", …)` onto the builder the SDK returns.** That registers the
`Bearer` scheme a second time, and the application dies while it starts with
`System.InvalidOperationException: Scheme already exists: Bearer` — before it serves a single request.
The form below was run against this SDK and works; the chained form was run and throws.

```csharp
using Auth.Sdk;
using Auth.Sdk.Extensions;
using Microsoft.AspNetCore.Authentication.JwtBearer;

builder.Services.AddAuthSystemAuthentication(options => { /* as above */ });

// Same scheme name, configured again after the SDK — this one wins.
builder.Services.Configure<JwtBearerOptions>(
    AuthSystemConstants.BearerScheme,
    jwt => jwt.MapInboundClaims = false);
```

### Claims reference

These are the claims your application can read off an authenticated caller. They are listed here, next to
the registration that produces them, because every controller sample below consumes them.

**From a JWT (the `Bearer` scheme).** Built by the token service, one claim per value.
*In code:* `Auth/Auth.Infrastructure/Authentication/JwtTokenService.cs:61-141`;
names defined in `Auth/Auth.Domain/Constants/JwtClaimNames.cs`.

| Claim | Present | Value |
|---|---|---|
| `sub` | always | The user's id, a GUID |
| `email` | always | The user's email address |
| `jti` | always | Unique id of this token |
| `iat` | always | Issued-at time, Unix seconds |
| `name` | always | The user's full name |
| `given_name` | always | First name |
| `family_name` | always | Last name |
| `sid` | when the sign-in created a session | Session id, stable across access-token refreshes |
| `locale` | when the user set a preferred language | Language code, e.g. `ar` |
| `timezone` | when the user set one | IANA timezone name |
| `theme` | when the user set one | `light`, `dark` or `system` |
| `roles` | one claim per role | The role's **Code**, e.g. `admin` — not a display name. Codes are stored lowercase, but a database created before commit `8ae40fbe` keeps its older upper-case codes (`EDITOR`) until its operator runs the manual lowercase script on the upgrade path in `Auth/Auth_DB/README.md`. So compare role codes without regard to letter case, and authorize by permission codes |
| `permissions` | one claim per permission | A permission code, e.g. `content:read` |
| `org_perm` | one claim per organization-scoped permission | `{organizationId}:{permissionCode}` |
| `org_id` | on application tokens, when the user holds this application's permissions in exactly one organization | That organization's id, a GUID as a string |
| `org_name` | with `org_id`, never alone | That organization's name: text a user typed, so encode it on output and never treat it as verified |
| `scope` | on application tokens (issued through `/auth/authorize`) | The granted scopes as **one** space-separated string, e.g. `openid profile email` — not one claim per scope, and not a permission |
| `act` | only on a token the [token-exchange grant](#the-token-exchange-grant) issued, never on the person's own | `{"sub": "<code>"}`, one claim whose value is a JSON object: the application whose server acts for the person ([delegated access](#delegated-access-one-application-acting-for-its-users-in-another)). Read it with `User.IsDelegated()` and `User.GetActor()`; refuse an endpoint to it with `[DenyDelegated]` ([6G](#6g-endpoints-an-actor-must-never-reach)) |
| `iss`, `aud`, `exp`, `nbf` | always | Issuer, audience, expiry and not-before |

**`permissions` is application-wide authority. `org_perm` is authority inside one organization.**
The two are separate claims because they answer separate questions, and the SDK now has an attribute
for each:

| Your endpoint acts on… | Use | Reads |
|---|---|---|
| the application as a whole | `[RequirePermission("code")]` | `permissions`, `permission` |
| one organization's data | `[RequireOrganizationPermission("code")]` | `org_perm`, narrowed to the organization in the route |

**A scope is never a permission.** `[RequirePermission]` does not read a token's `scope` claim: every
application token carries one (`openid` at the least), so reading it would let `[RequirePermission("openid")]`
pass for any token of any application. SDK versions before `1.0.1` did read it — upgrade. An API key's
scopes still count, through the `permission` claim the SDK writes for each one.
*In code:* `Auth/Auth.Sdk/Authorization/PermissionRequirementHandler.cs:40`;
`Auth/Auth.Sdk/Handlers/ApiKeyAuthenticationHandler.cs:79-83`.

`[RequireOrganizationPermission]` takes the target organization from the route — name the parameter
`orgId` or `organizationId`, or pass your own name as the second argument. If the route names no
organization, **authorization fails**: an unresolvable scope is not an absent one, and failing closed
surfaces a mis-annotated endpoint on its first call instead of after an incident.

```csharp
[HttpDelete("organizations/{orgId:guid}/invoices/{id:guid}")]
[RequireOrganizationPermission("invoices:delete")]
public Task<IActionResult> Delete(Guid orgId, Guid id) { ... }
```

**Why this matters, concretely.** A user who belongs to two organizations that both enable your
application signs in once and gets one token. Application tokens used to flatten every organization's
delegated permissions into the unscoped `permissions` claim, so that user arrived carrying a bare
`invoices:delete` with nothing recording which organization granted it — and `[RequirePermission]`,
reading exactly that claim, would grant it against either organization's data. Delegated permissions
now ride only in `org_perm`, tagged with the organization that granted them.

**If you are upgrading:** any endpoint that acts on one organization's records and is currently
annotated `[RequirePermission]` must move to `[RequireOrganizationPermission]`. Left alone it will
start denying rather than over-granting — a visible failure, not a silent one, which is the correct
direction for this class of change.

*In code:* `Auth/Auth.Sdk/Authorization/PermissionRequirementHandler.cs` (application-wide) and
`Auth/Auth.Sdk/Authorization/OrganizationPermissionRequirementHandler.cs` (organization-scoped).

**From the `ApiKey` scheme.** Minted locally by the SDK from the validation response.
*In code:* `Auth/Auth.Sdk/Handlers/ApiKeyAuthenticationHandler.cs:70-83`.

| Claim | Value |
|---|---|
| `ClaimTypes.NameIdentifier` | The API key's id |
| `apikey_id` | The API key's id |
| `application_id` | The owning application's id |
| `apikey_name` | The key's name |
| `environment` | `production`, `staging` or `development` |
| `scope` **and** `permission` | One of each, per scope the key holds |

**From the `WebhookKey` scheme.**
*In code:* `Auth/Auth.Sdk/Handlers/WebhookKeyAuthenticationHandler.cs:60-68`.

| Claim | Value |
|---|---|
| `ClaimTypes.NameIdentifier` | The webhook key's id |
| `webhookkey_id` | The webhook key's id |
| `application_id` | The owning application's id |
| `webhookkey_name` | The key's name |
| `target_url` | The registered target URL |
| `environment` | `production`, `staging` or `development` |

Note that `sub` appears only on a JWT, and `ClaimTypes.NameIdentifier` — the long WS-\* URI — appears only
on the two key schemes. They are not the same claim.

---

## Step 6: Protect your endpoints

Everything below is ordinary ASP.NET Core authorization. The only AuthSystem-specific pieces are the
scheme names and the `[RequirePermission]` attribute.

### 6A. Endpoints your users reach with a JWT

A bare `[Authorize]` means the `Bearer` scheme, because the SDK sets it as the default.

```csharp
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/articles")]
[Authorize]
public class ArticlesController : ControllerBase
{
    [HttpGet]
    public IActionResult GetArticles()
    {
        var userId      = User.FindFirst("sub")?.Value;
        var email       = User.FindFirst("email")?.Value;
        var roles       = User.FindAll("roles").Select(c => c.Value).ToList();
        var permissions = User.FindAll("permissions").Select(c => c.Value).ToList();

        return Ok(new { userId, email, roles });
    }
}
```

**If `userId` or `email` come back `null` while `roles` and `permissions` are populated,** inbound claim
mapping is on. Either set `MapInboundClaims = false` as shown in Step 5, or read those two through
`User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)` and `ClaimTypes.Email`.

### 6B. Restricting by role

The `roles` claim carries the role's **Code** from AuthSystem's role catalogue, not a name you invent.
The eight codes a clean database publish creates are `super-admin`, `admin`, `user-manager`, `auditor`,
`user`, `org-owner`, `org-admin` and `org-member`.
*In code:* `Auth/Auth.Application/Features/Authentication/Common/TokenClaimsResolver.cs:41,60`; the seeded
codes are `Auth/Auth_DB/dbo/PostDeployment/Script.PostDeployment.sql:24-61` and
`Auth/Auth_DB/dbo/Scripts/SeedData/07_OrganizationRolesPermissions.sql:16-35`.

```csharp
// Only members of the "admin" role
[Authorize(Roles = "admin")]
[HttpDelete("{id}")]
public IActionResult DeleteArticle(Guid id) { /* ... */ }

// Members of either "admin" or "user-manager"
[Authorize(Roles = "admin,user-manager")]
[HttpPut("{id}")]
public IActionResult UpdateArticle(Guid id, [FromBody] UpdateRequest request) { /* ... */ }

// Two attributes means AND — the caller must hold both roles
[Authorize(Roles = "admin")]
[Authorize(Roles = "super-admin")]
[HttpPost("dangerous-action")]
public IActionResult DangerousAction() { /* ... */ }

// Checking in code
[Authorize]
[HttpGet("dashboard")]
public IActionResult Dashboard()
{
    if (User.IsInRole("admin"))
    {
        // show the admin dashboard
    }
    return Ok();
}
```

### 6C. Restricting by permission

`[RequirePermission("...")]` is the SDK's own attribute. It builds a policy named `Permission:<the
string>` and checks the caller's `permissions` and `permission` claims — never a token's `scope` claim,
which is the OAuth grant (`openid profile …`), not a permission.

```csharp
using Auth.Sdk.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/articles")]
[Authorize]
public class ArticlesController : ControllerBase
{
    [RequirePermission("content:read")]
    [HttpGet]
    public IActionResult GetArticles() { /* ... */ }

    [RequirePermission("content:publish")]
    [HttpPost("{id}/publish")]
    public IActionResult PublishArticle(Guid id) { /* ... */ }

    // Two attributes means AND — the caller must hold both
    [RequirePermission("content:write")]
    [RequirePermission("content:approve")]
    [HttpPost("{id}/approve-and-publish")]
    public IActionResult ApproveAndPublish(Guid id) { /* ... */ }
}
```

**A permission string is not something you invent in your own code.** `content:read` must exist as a
permission row inside AuthSystem, and must be granted to the user — or to the API key as a scope — before
it can ever appear in a token. Your attribute checks a claim; it does not create one. Creating permission
rows requires the `permissions:create` permission, which the seeded `admin` role holds through
`permissions:*`.
*In code:* permissions are resolved into the token at
`Auth/Auth.Application/Features/Authentication/Common/TokenClaimsResolver.cs:47-58`.

**Wildcard matching.** A held permission ending in `:*` grants everything under that prefix.

| Caller holds | Endpoint requires | Result |
|---|---|---|
| `*` | anything | Granted |
| `content:*` | `content:read` | Granted |
| `content:*` | `content:publish` | Granted |
| `content:*` | `content` | Granted |
| `content:read` | `content:publish` | Denied |
| `app:content:*` | `app:content:read` | Granted |

Exact matches ignore letter case. A `:*` grant matches only when the required permission carries on with a
colon after the prefix, or is exactly the prefix on its own — so `content:*` does not grant
`contented:read`.
*In code:* `Auth/Auth.Sdk/Authorization/PermissionRequirementHandler.cs:78-100`.

**Which schemes this works with.** `[RequirePermission]` works for the `Bearer` scheme, through the
`permissions` claim, and for the `ApiKey` scheme, through the `permission` claim the SDK writes for each of
the key's scopes. It **never**
works for the `WebhookKey` scheme, because that identity carries no permission claims at all — see
limitation 4.

**When a check denies, the SDK logs a warning listing every permission the caller actually held.** That
log line is the fastest way to find a typo in a permission code.
*In code:* `PermissionRequirementHandler.cs:70-72`.

### 6D. Endpoints another system reaches with an API key

This needs SDK 2.0 and a [machine key](#machine-credentials): register the scheme with
`AddAuthSystemApiKey()` ([Step 5](#step-5-register-authentication-in-your-applications-startup)).

```csharp
using Auth.Sdk;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/content")]
[Authorize(AuthenticationSchemes = AuthSystemConstants.ApiKeyScheme)]
public class ContentApiController : ControllerBase
{
    [HttpGet("pages")]
    public IActionResult GetPages()
    {
        var apiKeyId      = User.FindFirst("apikey_id")?.Value;
        var applicationId = User.FindFirst("application_id")?.Value;
        var scopes        = User.FindAll("scope").Select(c => c.Value).ToList();
        var environment   = User.FindFirst("environment")?.Value;

        return Ok(new { apiKeyId, applicationId, scopes, environment });
    }

    [HttpPost("publish")]
    public IActionResult PublishContent([FromBody] PublishRequest request)
    {
        if (!User.HasClaim("scope", "content:publish"))
            return Forbid();

        return Ok();
    }
}
```

**What happens on each request:**

1. The caller sends `X-Api-Key: ak_prod_…`. The SDK checks the key's shape first, with no network call:
   `ak_<env>_<selector>_<secret><check>`, where the last six characters are a checksum. A mistyped or
   random value is a 401 here.
2. The SDK looks in its own caches: a valid result for `ApiKeyCacheDuration`, an invalid one for 30
   seconds.
3. On a miss it POSTs the key to `/api/v1/app/machine/apikeys/validate` with your machine token. If the
   auth server refuses the machine token (your machine key was revoked or replaced inside the token's five
   minutes), the SDK drops it and asks once more with a new one.
4. The answer must name your application (`applicationCode` equal to `ClientId`, compared in upper case
   as the auth server compares codes). It becomes the claims above.
5. If the key carries an address list, the request's connection address
   (`HttpContext.Connection.RemoteIpAddress`, with an IPv4-mapped IPv6 address unmapped) must be one of
   its addresses or fall in one of its ranges. Otherwise the request is a 401, with no hint why.

**Three outcomes, three answers.** An invalid key is a 401. A key the SDK could not check (the auth server
answered 429 or 5xx, timed out, could not be reached, or refused your machine key twice) is a **503 with
`Retry-After`**, so an honest caller retries rather than concluding its key was revoked; nothing is
cached for it. Your logs carry the status the SDK met.
*In code:* `Auth/Auth.Sdk/AuthSystemClient.cs`; `Auth/Auth.Sdk/Handlers/ApiKeyAuthenticationHandler.cs`.

**The SDK never reads `X-Forwarded-For`.** Behind a reverse proxy, configure ASP.NET Core's forwarded
headers for **your own trusted proxy only** (`ForwardedHeadersOptions.KnownProxies` or `KnownNetworks`),
so that the connection address is the caller's. Trusting the header from anywhere would let any caller
write the address the list is checked against.

**Rate-limit unauthenticated callers yourself, before authentication.** A well-formed forged key still
costs one validation call before the SDK remembers it as invalid (concurrent requests with the same key
share that one call), and the auth server counts your checks on your application's budget, so a caller
sending many different forged keys can spend it. Put your own limiter in front of the endpoints that
accept `X-Api-Key`.

**A revoked key stops working within `ApiKeyCacheDuration`** (60 seconds by default), the time a valid
result stays in the SDK's cache.

### 6E. Endpoints that receive webhook callbacks

Remember limitation 4: do not put `[RequirePermission]` on these. A bare `[Authorize]` naming the scheme
is the only thing that can succeed.

```csharp
using Auth.Sdk;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/webhooks")]
[Authorize(AuthenticationSchemes = AuthSystemConstants.WebhookKeyScheme)]
public class WebhooksController : ControllerBase
{
    // Called as: POST /api/webhooks/content-updated?whk=wk_prod_xyz789...
    [HttpPost("content-updated")]
    public IActionResult OnContentUpdated([FromBody] WebhookPayload payload)
    {
        var webhookKeyId  = User.FindFirst("webhookkey_id")?.Value;
        var applicationId = User.FindFirst("application_id")?.Value;
        var targetUrl     = User.FindFirst("target_url")?.Value;

        return Ok();
    }
}
```

**A webhook key sent over plain HTTP is logged as a warning and then accepted anyway.** The SDK does not
refuse it. Because the key travels in the query string it also lands in web-server access logs, proxy logs
and any `Referer` header the receiving page emits. Terminate webhook endpoints on HTTPS only, at your
reverse proxy, and do not rely on the SDK to enforce that.
*In code:* `Auth/Auth.Sdk/Handlers/WebhookKeyAuthenticationHandler.cs:41-44`;
`Auth/Auth.Sdk/AuthSystemConstants.cs:31`.

### 6F. Endpoints that accept more than one scheme

Name both schemes, then decide which one authenticated the request by looking for a claim only that scheme
mints. **Do not switch on `User.Identity.AuthenticationType` expecting the string `"Bearer"`** — the SDK
never sets that value for the JWT scheme, so it is whatever the framework defaults to, and a literal
`"Bearer"` comparison silently falls through to your rejection branch. The two key handlers *do* set it
explicitly, but the JWT one does not, which is enough to make the whole comparison unsafe.
*In code:* the SDK sets no `AuthenticationType` for JWT anywhere in `Auth/Auth.Sdk/`; the key handlers set
theirs at `ApiKeyAuthenticationHandler.cs:85` and `WebhookKeyAuthenticationHandler.cs:70`.

**A key that could not be checked is still a 503 here.** With two schemes named, both challenge when
neither authenticates. The SDK turns the 401 into 503 with `Retry-After` as the response starts, so the
Bearer challenge cannot overwrite it; a request the other scheme authenticated keeps its own answer.

```csharp
using Auth.Sdk;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/data")]
[Authorize(AuthenticationSchemes = AuthSystemConstants.BearerScheme + "," + AuthSystemConstants.ApiKeyScheme)]
public class DataController : ControllerBase
{
    [HttpGet]
    public IActionResult GetData()
    {
        // Discriminate on a claim only one scheme produces.
        var apiKeyId = User.FindFirst("apikey_id")?.Value;
        if (apiKeyId is not null)
            return Ok(new { source = "apikey", keyId = apiKeyId });

        var userId = User.FindFirst("sub")?.Value;
        if (userId is not null)
            return Ok(new { source = "user", userId });

        return Unauthorized();
    }
}
```

### 6G. Endpoints an actor must never reach

Once your application is opened to an actor ([delegated access](#delegated-access-one-application-acting-for-its-users-in-another)),
the actor's server calls it with a token the [token-exchange grant](#the-token-exchange-grant) issued for
one of your users: your audience, that person's own roles and permissions here, and an `act` claim naming
the actor. `[RequirePermission]` alone therefore lets the actor do everything the person may do. Mark with
`[DenyDelegated]` (SDK 2.3) every endpoint that must never run through an actor, whatever the person may
do there.

**Mark these first: every endpoint that hands the caller a credential or a session** (an API key, a
personal access token, an app password, a cookie sign-in) **or that changes how the account signs in or
is recovered** (the sign-in email, the password, two-step verification, a recovery contact). Left
unmarked, one of them lets an actor trade its delegated token for a credential of its own that carries no
`act`: from then on none of your marks sees it as an actor, and closing your application to the actor
does not take that credential back.

```csharp
using Auth.Sdk.Authorization;
using Microsoft.AspNetCore.Mvc;

[ApiController]
[Route("api/orders")]
public class OrdersController : ControllerBase
{
    [HttpGet]
    [RequirePermission("crm:orders:read")]
    public IActionResult List() => Ok();            // the person, or an actor for them

    [HttpDelete("{id:guid}")]
    [RequirePermission("crm:orders:delete")]
    [DenyDelegated]
    public IActionResult Delete(Guid id) => NoContent(); // the person only
}

// Every action of a controller.
[ApiController]
[Route("api/billing")]
[DenyDelegated]
public class BillingController : ControllerBase { /* … */ }

// Minimal APIs: one endpoint, or a whole route group.
app.MapPost("/api/export", [DenyDelegated] () => Results.Accepted());
app.MapGroup("/api/admin").RequireAuthorization(new DenyDelegatedAttribute());
```

What it does:

- **A caller with an `act` claim gets `403`**, whatever the claim's value: the same answer as a missing
  permission, with no body and no header added. The person's own token passes, with whatever else the
  endpoint requires. With `[RequirePermission]` on the same endpoint both must pass.
- **No token gets `401`.** `[DenyDelegated]` is an `[Authorize]` too: your default policy applies.
  `[AllowAnonymous]` switches it off, as it switches off every `[Authorize]`.
- **It needs no registration** beyond `AddAuthorization()`: its requirement handles itself. Inbound claim
  mapping on or off makes no difference: `act` keeps its name. **If your host rebuilds the principal**
  (an `IClaimsTransformation`, a `JwtBearerEvents.OnTokenValidated` that replaces it, a claim filter),
  carry `act` over: a principal without it is not delegated, and the attribute lets it through.
- **Where it is enforced.** ASP.NET Core's authorization middleware enforces it, under endpoint routing:
  on controllers and their actions, minimal-API endpoints and route groups. Where ASP.NET Core
  authorizes from `[Authorize]` data alone (a SignalR hub method, a Blazor component, MVC with endpoint
  routing turned off) only its `[Authorize]` half applies, and a delegated caller passes: refuse there in
  code, with `User.IsDelegated()`. On a Razor Page, put it on the `PageModel` class: ASP.NET Core does
  not apply authorization attributes placed on a page handler method (`OnGet`, `OnPost`).
- **A refusal is logged** at Information with the endpoint and the actor's code, never the token. An
  `IAuthorizationMiddlewareResultHandler` of yours can tell it from a missing permission: its failure
  reason's `Handler` is a `DenyDelegatedRequirement`.

To tell the two kinds of call apart in your own code, for example to label an audit record:

```csharp
using Auth.Sdk.Authorization;

if (User.IsDelegated())               // any act claim, whatever its value
{
    var actor = User.GetActor();      // the acting application's code, or null
}
```

`GetActor()` names the actor only when `act` is a JSON object whose `sub` is a string, the shape the
AuthSystem writes; decide whether a call is delegated with `IsDelegated()`, never with `GetActor()`.

**It is opt-in, endpoint by endpoint.** An endpoint you did not mark stays reachable by an actor, within
the person's own permissions; an unmarked credential or sign-in endpoint lets it keep access after it is
closed out (see the start of this section). There is no "refuse every actor unless allowed" mode: an application is
closed to every actor until an administrator opens it on its **Delegated access** tab, and a whole API is
refused by marking its controllers or its route group.

**Upgrade before you open.** An application on SDK 2.2 or earlier, or one that does not use the SDK,
accepts a delegated token as the person's own unless its own code reads `act`. Build against SDK 2.3.0
or later, mark the endpoints, deploy, and only then open the application to an actor. Without the SDK,
read `act` yourself ([Integrating without .NET](#integrating-without-net)).
*In code:* `Auth/Auth.Sdk/Authorization/DenyDelegatedAttribute.cs`,
`Auth/Auth.Sdk/Authorization/DelegationClaims.cs`.

---

## Calling the auth server from your own code

Inject `AuthSystemClient` wherever you need it. It has seven public methods.

| Method | What it does | What it returns on failure |
|---|---|---|
| `GetMachineAccessTokenAsync(CancellationToken)` | Your machine token, cached until a minute before it expires | throws `MachineTokenException` |
| `ValidateApiKeyAsync(string rawApiKey, CancellationToken)` | POSTs to `/api/v1/app/machine/apikeys/validate` with your machine token | a `CredentialCheck`: `Invalid`, or `Unavailable` with `RetryAfter` |
| `ValidateWebhookKeyAsync(string rawWebhookKey, CancellationToken)` | POSTs to `/api/v1/app/machine/webhookkeys/validate` with your machine token | a `CredentialCheck`: `Invalid`, or `Unavailable` with `RetryAfter` |
| `IntrospectTokenAsync(string token, CancellationToken)` | POSTs to `/api/v1/app/machine/tokens/introspect` with your machine token (RFC 7662) | `null` when no answer could be had |
| `LoginAsync(string email, string password, string applicationId, CancellationToken)` | POSTs to `/api/v1/auth/login` and stores the tokens | `false` |
| `SetTokensAsync(string accessToken, string refreshToken, int expiresInSeconds, CancellationToken)` | Puts tokens you obtained elsewhere into the SDK's store | — |
| `LogoutAsync(CancellationToken)` | Clears the store | — |

*In code:* `Auth/Auth.Sdk/AuthSystemClient.cs`.

**The two validate methods tell "invalid" from "could not check".** `CredentialCheck<T>.Status` is
`Valid` (with `Result`), `Invalid`, or `Unavailable` (with `RetryAfter`). `IntrospectTokenAsync`
returns `null` when it had no answer, and `LoginAsync` returns `false` for any failure, after a log entry.

**`IntrospectTokenAsync` is opt-in.** No SDK handler calls it — validating a JWT locally is the normal
path, and introspection exists for the case where you want the server's live opinion about one of your
own tokens. See [introspection](#introspection-is-this-token-still-active).

**Since SDK 2.1 it answers active only for a token issued to your application.** An active answer whose
`aud` (an access token) or `client_id` (a refresh token, which carries no `aud`) is not your `Audience`
comes back inactive. AuthSystem already answers so; the SDK no longer takes the answer's word alone.
*In code:* `AuthSystemClient.cs:198-226`.

**`LoginAsync`'s `applicationId` argument goes nowhere.** The SDK sends it, but the server's login request
contract declares only `Email`, `Password` and `DeviceId`, so the value is discarded. Conversely the SDK
never sends `deviceId`.
*In code:* `AuthSystemClient.cs:216-219`;
`Auth/Auth_API/Modules/Authentication/Contracts/LoginRequest.cs`.

### Automatic token refresh

When the SDK's token store holds tokens, outgoing calls on its named `"AuthSystem"` HTTP client carry them
and refresh them without you asking. Four facts describe the whole behaviour.

- It refreshes **proactively** when the access token is within `RefreshBufferSeconds` of expiry, before
  sending your request.
- It refreshes **reactively**, once, when a response comes back 401, and then replays the request. Since SDK
  2.1 it does so whatever the token's expiry says: a token can be refused before it expires (its signing key
  was withdrawn, its session ended), and 2.0 replayed the refused token itself. Requests refused on the same
  token share one refresh. One refresh per refused token: when that refresh produces nothing (AuthSystem
  failed, was unreachable, or asked to wait), the token is not refreshed again for a refusal, and the refresh
  at its expiry takes over; and a token such a refresh produced is not refreshed again for a refusal until a
  request carrying it has succeeded.
- It calls `POST /api/v1/auth/refresh`, which is an anonymous endpoint — no bearer token needed to refresh.
- A 401 from that refresh call clears the store, so the next request goes out unauthenticated.

*In code:* `Auth/Auth.Sdk/TokenManagement/TokenRefreshHandler.cs:58-181`;
`Auth/Auth_API/Modules/Authentication/Controllers/AuthController.cs:194-195`.

Two implementation details are worth knowing because they will show up in production diagnostics. A failed
refresh sends your request with **no** `Authorization` header, not with the stale one (limitation 7). And
each refresh creates a brand-new `HttpClient` rather than using the injected factory, which is the classic
socket-exhaustion and stale-DNS pattern.
*In code:* `TokenRefreshHandler.cs:76-82,55,218`.

---

## Step 7: Create API keys and webhook keys

The seeded `admin` role holds every permission this step needs, through the `apikeys:*` and
`webhookkeys:*` wildcards. Validating the keys you create here needs SDK 2.0 and a
[machine key](#machine-credentials).

**The easy path is the admin console.** Sign in at the console, open **API Keys** at `/api-keys` or
**Webhook Keys** at `/webhook-keys`, and use the create button. The console shows the new key exactly
once.
*In code:* `Auth_UI/apps/console/src/routes.tsx:224-250`.

**The HTTP path, step by step.** Every command below is written for a terminal; replace anything in angle
brackets.

1. Sign in and capture an access token. Run this from any terminal that can reach the auth server:

   ```bash
   curl -s -X POST https://auth.example.com/api/v1/auth/login \
     -H "Content-Type: application/json" \
     -d '{"email":"<super-admin email>","password":"<password>"}'
   ```

   **What success looks like:** a JSON body containing a `token` object. Your access token is
   `token.accessToken` — note the nesting; the token is not at the top level. If `requiresTwoFactor` is
   `true` and `token` is `null`, this account has two-factor enabled and you must complete the challenge
   before you get a token. If it is `requiresPasswordChange` that is `true`, the account owes a new password:
   sign in once on the accounts pages, choose it there, and run the command again with it.
   *In code:* `Auth/Auth.Application/DTOs/LoginResponse.cs:33-62`;
   `Auth/Auth.Application/DTOs/TokenResponse.cs:8-31`.
2. Find the id of the application the key belongs to. `GET /api/v1/applications` with that token, and read
   the `id` of the row whose `code` matches yours.
3. Create the key.

### Create an API key

```http
POST /api/v1/apikeys HTTP/1.1
Host: auth.example.com
Authorization: Bearer <the accessToken from step 1>
Content-Type: application/json

{
  "applicationId": "<the application id from step 2>",
  "name": "Content Sync",
  "description": "Key for syncing content to your application",
  "environment": "production",
  "permissionIds": ["<guid of content:read>", "<guid of content:publish>"],
  "allowedIps": ["203.0.113.0/24", "2001:db8::10"]
}
```

`environment` defaults to `production` when you omit it, and `allowedIps` to any address.
*In code:* `Auth/Auth_API/Modules/ApiKeyManagement/Controllers/ApiKeysController.cs` (`CreateApiKey`).

**A key carries at least one scope, and every scope is one of your application's own active
permissions.** No scope is `ApiKey.ScopesRequired`; a platform code, another application's permission or
an inactive one is `ApiKey.ScopeNotForApplication`; an id that does not resolve is
`Permission.NotFound`; and a scope you do not hold yourself is `Permission.CannotGrantHigher`. Your
application reads the scopes when it checks the key, as its own permissions. The key and its scopes are
written together, so a refused scope leaves no key behind.
*In code:* `Auth/Auth.Application/Features/ApiKeys/Common/ApiKeyScopePolicy.cs`;
`Auth/Auth.Domain/Entities/ApiKey.cs` (`EnsureCanCarry`).

**`allowedIps` is optional: at most 50 entries,** each an IPv4 or IPv6 address or a CIDR range whose host
bits are zero (`10.0.0.0/8`, not `10.0.0.1/8`); anything else is `ApiKey.AllowedIpInvalid`, and a 51st
entry `ApiKey.AllowedIpsTooMany`. The SDK refuses the key from any other address (see
[6D](#6d-endpoints-another-system-reaches-with-an-api-key)). Empty means any address. The list protects
little when the caller's outbound addresses are shared by everyone on its provider.

**There are no per-key rate limits.** The fields `rateLimitPerMinute` and `rateLimitPerDay` were stored
and enforced by nothing, and are gone from the contract. Throttle callers in your own application.

**Response — HTTP 201, and the key is shown exactly once:**

```json
{
  "id": "generated-guid",
  "apiKey": "ak_prod_7Hq2mXc9LpA4vB1d_aBcDeFgHiJkLmNoPqRsTuVwXyZ012345k3Zt9Q",
  "keyPrefix": "ak_prod_",
  "createdAt": "2026-03-22T10:15:00Z",
  "expiresAt": null
}
```

*In code:* `Auth/Auth.Application/DTOs/ApiKeyDto.cs:36-43`.

### Create a webhook key

```http
POST /api/v1/webhookkeys HTTP/1.1
Host: auth.example.com
Authorization: Bearer <the accessToken from step 1>
Content-Type: application/json

{
  "applicationId": "<the application id from step 2>",
  "name": "Content Update Webhook",
  "targetUrl": "https://app.example.com/api/webhooks/content-updated",
  "environment": "production"
}
```

**Response — HTTP 201, key shown exactly once:**

```json
{
  "id": "generated-guid",
  "webhookKey": "wk_prod_aBcDeFgHiJkLmNoPqRsTuVwXyZ012345",
  "keyPrefix": "wk_prod_",
  "createdAt": "2026-03-22T10:15:00Z",
  "expiresAt": null
}
```

*In code:* `Auth/Auth.Application/DTOs/WebhookKeyDto.cs:34-41`.

### How keys are protected

**A key exists in readable form for exactly one HTTP response.** After that AuthSystem holds only a prefix
and a hash, and nobody — not an administrator, not the database — can recover the original. If you lose
it, rotate it.

**The prefix tells you the environment.**

| Environment you asked for | API key prefix | Webhook key prefix |
|---|---|---|
| `production` | `ak_prod_` | `wk_prod_` |
| `staging` | `ak_stag_` | `wk_stag_` |
| `development` | `ak_dev_` | `wk_dev_` |
| anything else | `ak_othr_` | `wk_` |

**An API key has four parts:** `ak_<env>_<selector>_<secret><check>`. The selector (16 random
characters) is stored in clear and names the key's one row; the secret (32) is only ever in the key; the
check (6) is a CRC32 of everything before it, so the SDK and the auth server refuse a mistyped key without
a lookup, and a secret scanner can tell a real key from look-alike text. The checksum stops no deliberate
forger: the algorithm is public.

*In code:* `Auth/Auth.Infrastructure/Security/ApiKeyGenerator.cs:27-33`;
`Auth/Auth.Infrastructure/Security/WebhookKeyGenerator.cs:27-33`.

**The two key types are hashed differently, and the difference matters.** An API key is hashed with
Argon2id, a deliberately slow password hash — expensive to attack offline even if the database leaks, but
also expensive to check, so AuthSystem finds the one row the key's selector names and runs a single verify;
an unknown selector costs no hash at all. A webhook key is hashed with HMAC-SHA256, which is fast and deterministic, so it can
be looked up directly — but an HMAC hash offers no offline-cracking resistance if the HMAC key leaks
alongside the database. That is the trade-off, stated plainly: API keys are slower and safer at rest;
webhook keys are faster and depend entirely on the secrecy of the HMAC key.
*In code:* `Auth/Auth.Domain/Services/ApiKeyFormat.cs`; `ApiKeyGenerator.cs`; `WebhookKeyGenerator.cs:7,36`;
`Auth/Auth.Application/Features/ApiKeys/ValidateApiKey/ValidateApiKeyQueryHandler.cs`.

**A key created before this format no longer validates.** It has no selector. Rotate it if its scopes are
all permissions of its own application. A key with no scope (`ApiKey.ScopesRequired`), or with a platform
code or another application's permission (`ApiKey.ScopeNotForApplication`), cannot be rotated: create a
new key with scopes, hand it over, then revoke the old one.

**The SDK never caches a raw key.** Its cache key is the base64 of the SHA-256 hash of the raw key, so the
key itself is not sitting in your process's memory cache.
*In code:* `Auth/Auth.Sdk/AuthSystemClient.cs` (`ComputeCacheKey`).

### Key management endpoints

Every one of these requires a signed-in caller holding the listed permission. A clean database publish
seeds every code below, and the seeded `admin` role holds them through the `apikeys:*` and
`webhookkeys:*` wildcards.

| Method and path | Required permission | Success | Notes |
|---|---|---|---|
| `GET /api/v1/apikeys` | `apikeys:read` | 200 | `applicationId` is an **optional** query filter. Omit it and you get every application's keys. |
| `POST /api/v1/apikeys` | `apikeys:create` | 201 | Returns the raw key once. |
| `POST /api/v1/apikeys/{id}/revoke` | `apikeys:revoke` | 204 | Optional `reason` in the body. |
| `POST /api/v1/apikeys/{id}/rotate` | `apikeys:rotate` | 200 | Optional `gracePeriodMinutes`, default 60. The new key carries the old key's scopes and addresses; you must hold every scope; a key with no scope is refused (`ApiKey.ScopesRequired`). Audited as `apikey.rotated`. |
| `GET /api/v1/webhookkeys` | `webhookkeys:read` | 200 | `applicationId` optional, same as above. |
| `POST /api/v1/webhookkeys` | `webhookkeys:create` | 201 | Returns the raw key once. |
| `POST /api/v1/webhookkeys/{id}/revoke` | `webhookkeys:revoke` | 204 | Optional `reason` in the body. |
| `POST /api/v1/webhookkeys/{id}/rotate` | `webhookkeys:rotate` | 200 | Optional `gracePeriodMinutes`, default 60. |

*In code:* `Auth/Auth_API/Modules/ApiKeyManagement/Controllers/ApiKeysController.cs`;
`Auth/Auth_API/Modules/WebhookKeyManagement/Controllers/WebhookKeysController.cs`.

The create and rotate answers carry the raw key, so they are sent with `Cache-Control: no-store`.

The two checks your server makes with its machine token are under
[Machine credentials](#what-a-machine-token-opens). A successful
`POST /api/v1/app/machine/apikeys/validate` returns:

```json
{
  "active": true,
  "apiKeyId": "guid",
  "applicationId": "guid",
  "applicationCode": "CRM-WEB",
  "name": "Content Sync",
  "environment": "production",
  "scopes": ["content:read", "content:publish"],
  "allowedIps": ["203.0.113.0/24", "2001:db8::10"]
}
```

*In code:* `Auth/Auth.Application/Features/ApiKeys/ValidateApiKey/ValidateApiKeyResponse.cs`.

---

## Machine credentials

Your application's **own server** sometimes needs to call the auth server as itself, with no user behind
the call. A machine credential is how it proves who it is: a key pair, whose public half the auth server
keeps, and whose private half signs a short statement (a *client assertion*) that buys a five-minute
*machine token*. This is the OAuth 2.0 client credentials grant (RFC 6749 §4.4) with `private_key_jwt`
client authentication (RFC 7523). It replaces storing a platform user's password on your server.
Design and reasoning: `docs/adr/0002-machine-clients.md`.

**What a machine token opens:** the [machine directory](#reading-organizations-as-your-server-the-machine-directory),
and the three checks in [What a machine token opens](#what-a-machine-token-opens) below.

### Create a machine key

In the console: the application's page, tab **Application identity keys** (Arabic: «مفاتيح هوية التطبيق»), **Generate key**,
**Purpose: Machine**. (A key of purpose **Sign-in** is for a server-side web application's sign-ins;
see [confidential mode](#confidential-mode-bind-the-tokens-to-your-servers-key).) Two choices for the pair:

- **Generate for me.** The auth server creates an ES256 (P-256) pair and shows the private key **once**,
  as a PKCS#8 PEM, with copy and download. It keeps only the public key; closing the window loses the
  private key for good (revoke the key and make another if that happens).
- **Use my public key.** Paste the public half of a pair you made yourself, as a JWK
  (`{"kty":"EC","crv":"P-256","x":"…","y":"…"}`; `kid`, `use` `sig`, `alg` `ES256`, and a WebCrypto export's `ext` and
  `key_ops` `["verify"]` may come too). The private key never leaves your machine. Anything else, a private member such as `d` included, is refused with `MachineKey.InvalidPublicKey`.

Either way the window shows what your server needs: the **client ID** (your application code), the
**key ID** (`kid`), the **issuer** (the one audience your assertion names), and the **token endpoint**.
An application may hold three active keys of each purpose at once, so a key can be replaced by overlap: add
the new one, move the server to it, revoke the old one.

| Method and path | Required permission | Success | Notes |
|---|---|---|---|
| `GET /api/v1/applications/{applicationId}/machine-keys` | `apikeys:read` | 200 | Never returns key material. |
| `POST /api/v1/applications/{applicationId}/machine-keys` | `apikeys:create` | 201 | Body `{ "name"?, "publicKeyJwk"? }`. Without `publicKeyJwk` the answer carries `privateKeyPem`, once. A fourth active key is `MachineKey.LimitReached` (409). |
| `POST /api/v1/applications/{applicationId}/machine-keys/{keyId}/revoke` | `apikeys:revoke` | 204 | `MachineKey.NotFound` (404) for a key of another application, `MachineKey.AlreadyRevoked` (409). |
| `GET /api/v1/applications/{applicationId}/machine-keys/access` | `apikeys:read` | 200 | `{ "organizationsReadAll": true }`: whether the machine keys may be granted `organizations.read.all`. |
| `PUT /api/v1/applications/{applicationId}/machine-keys/access` | `apikeys:create` | 200 | Body `{ "organizationsReadAll": false }`; absent reads as `false`. Answers the stored value. |

*In code:* `Auth/Auth_API/Modules/ApplicationManagement/Controllers/ApplicationMachineKeysController.cs`.

### Configure the SDK

```csharp
builder.Services.AddAuthSystemAuthentication(options =>
{
    // ...BaseUrl, Issuer, Audience, GatewayToken as in Step 4...
    options.ClientId = "your-app-code";
    options.MachineKeyId = "<the kid the console showed>";
    options.MachinePrivateKeyPem = builder.Configuration["AuthSystem:MachinePrivateKeyPem"]; // from your secret store
});
```

Then `await authSystemClient.GetMachineAccessTokenAsync()` returns a token. The SDK signs a new
one-minute assertion for every token request, caches the token until a minute before it expires, and lets
concurrent callers share one request. The request goes out on its own HTTP client, which never carries a
user's bearer token. A refusal throws `MachineTokenException`: `IsTransient` is false for a 400 (a wrong or
revoked key; retrying will not help) and true for no answer, 408, 429 or 5xx.
*In code:* `Auth/Auth.Sdk/TokenManagement/MachineTokenProvider.cs`.

### What a machine token opens

Three checks your server makes about a credential presented to it. Each answers only about your own
application: the caller is your token's `client_id`, never its audience. Every answer, refusals included,
carries `Cache-Control: no-store`.

| Method and path | Machine scope | Body | Answer |
|---|---|---|---|
| `POST /api/v1/app/machine/apikeys/validate` | `apikeys.validate` | JSON `{ "apiKey": "…" }` | 200 with the key's metadata, or 400 `ApiKey.Invalid` for an unknown, revoked, expired or malformed key **and for another application's key** |
| `POST /api/v1/app/machine/webhookkeys/validate` | `webhookkeys.validate` | JSON `{ "webhookKey": "…" }` | 200 with the key's metadata (`applicationCode` included), or 400 `WebhookKey.Invalid` |
| `POST /api/v1/app/machine/tokens/introspect` | `tokens.introspect` | form `token=…` (and `token_type_hint`) | 200, RFC 7662 |

A token without the check's scope is a 403 with `WWW-Authenticate: Bearer error="insufficient_scope",
scope="…"`. An application that is inactive or deleted is answered exactly as a revoked token (401,
`Http.TokenRevoked`). The three scopes are default machine scopes: a token request that names no scope
receives them.
*In code:* `Auth/Auth_API/Modules/MachineCredentialChecks/Controllers/MachineCredentialChecksController.cs`.

**The three share one budget per application and address**, 60 checks per 60 seconds by default (see
[rate limits](#rate-limits-on-the-endpoints-you-will-call)).

### Introspection: is this token still active?

`active: true` only for an access token issued to your application (its single audience is your code)
that no revocation reaches — the token itself, its session, the person's sign-out of everything — or for a
refresh token of your application that is neither revoked nor expired and whose session has not ended. Every
other token, a platform token included, is `{"active": false}`. The answer for an access token carries what the token itself carries
(`sub`, `scope`, `roles`, `permissions`, `exp`, …), nothing read from the user's record; for a token the
[token-exchange grant](#the-token-exchange-grant) issued, that includes `act`, `{"sub": "<the acting
application's code>"}` (SDK 2.3: `TokenIntrospectionResult.Act`, null for the person's own token;
`Act.Sub` names the actor). Use it when
you must know before the token expires that the person signed out. For a refresh token, `active` means
only "not revoked, not expired, its session not ended": the refresh grant checks more (the person's access
to your application, and the browser's single sign-on session where sessions end together), so it can still
refuse a token introspection called active.

**Introspection spends the same budget as your key checks.** The auth server counts your API-key checks,
webhook-key checks and introspections together, per application and address (60 a minute by default). Do
not introspect every request: a caller repeating one token, genuine or forged, would spend the budget
your key checks need. Introspect where a sign-out must be heard before the token expires, and rate-limit
unauthenticated callers first. The SDK sends identical concurrent introspections as one request and holds
an `active: false` answer for 30 seconds (an inactive token never becomes active again); it never holds an
active one.
*In code:* `Auth/Auth.Sdk/AuthSystemClient.cs` (`IntrospectTokenAsync`);
`Auth/Auth_API/Common/Middleware/ApplicationReadClassificationMiddleware.cs` (one tag, `mchk`, for the three checks).
*In code:* `Auth/Auth.Application/Features/Authentication/IntrospectToken/IntrospectTokenQueryHandler.cs`.

### The grant, for clients that are not .NET

`POST /api/v1/auth/token`, form-encoded:

```text
grant_type=client_credentials
&client_assertion_type=urn:ietf:params:oauth:client-assertion-type:jwt-bearer
&client_assertion=<the signed assertion>
&client_id=<your application code>      (optional; must match the assertion when sent)
&scope=apikeys.validate                 (optional; absent means the three default machine scopes)
```

The assertion is a JWS signed with your private key. Every rule below is checked; any failure answers
`Auth.InvalidClient` (400), and only the server's log says which rule failed. A **machine** key authenticates the `client_credentials` grant only. The same assertion, signed with a key of purpose **sign-in**, authenticates a server-side web application's `authorization_code` and `refresh_token` grants ([confidential mode](#confidential-mode-bind-the-tokens-to-your-servers-key)). A key of one purpose is refused on the other's grants, and an assertion's `jti` is accepted once, whatever the grant.

| Member | Value |
|---|---|
| header `alg` | `ES256`, nothing else. |
| header `kid` | The key ID from the console. |
| header `typ` | `client-authentication+jwt` (recommended), `JWT`, or absent. |
| `iss` and `sub` | Your application code, both. |
| `aud` | The **issuer** from the console (the discovery document's `issuer`), as the only value. Not the token endpoint's URL: that is refused. |
| `exp` | At most five minutes ahead. One minute is plenty. |
| `iat`, `nbf` | Optional; not in the future. |
| `jti` | A fresh random value for every assertion, at most 200 characters. An assertion is accepted **once**. |

A refusal uses this API's one error contract (`application/problem+json` with a `code`, see
"Error responses you will see"), not the `error` member of RFC 6749 §5.2. An off-the-shelf OAuth
library will not classify it by itself: treat `Auth.InvalidClient` as `invalid_client` and
`Auth.InvalidScope` as `invalid_scope`.

The answer has no refresh token: ask again, with a new assertion, when the token is about to expire.

```json
{ "access_token": "eyJ…", "token_type": "Bearer", "expires_in": 300, "scope": "apikeys.validate webhookkeys.validate tokens.introspect" }
```

An unknown scope answers `Auth.InvalidScope` (400). The default machine scopes are `apikeys.validate`,
`webhookkeys.validate` and `tokens.introspect`; none is a permission code. One more,
`organizations.read.all`, is **never granted by default**: ask for it explicitly, and only an application
whose administrator consented to it receives it (otherwise `Auth.InvalidScope`, the same answer as an
unknown name). See [the machine directory](#reading-organizations-as-your-server-the-machine-directory).

The token is a JWT with header `typ: at+jwt`, `aud` = `urn:authsystem:machine`, `sub` = `client_id` = your
application code, and no user claim of any kind. It opens neither the platform endpoints nor UserInfo. Your own API must not accept it either: keep the SDK's `Audience` your application code. `urn:authsystem:machine` is every application's machine-token audience, and `AddAuthSystemAuthentication` refuses it there at startup.

**Revoking a machine key** stops new tokens at once. A token it already obtained stays valid until it
expires: five minutes at most. Machine tokens are not revocable one by one. Whoever could sign with the key could also have signed assertions for later (an `exp` five minutes after a moment of their choosing), so revoke the key after any compromise of the signing capability, even one where the private key itself could not be exported.
*In code:* `Auth/Auth.Application/Features/Authentication/ClientCredentials/ClientCredentialsCommandHandler.cs`;
`Auth/Auth.Infrastructure/Authentication/ClientAssertionVerifier.cs`.

### Reading organizations as your server: the machine directory

Your server can read, **with its machine token and no user behind the call**, the directory of every
organization that enabled your application: the organization, its members who hold one of your
application's roles, and the invitations that carry your application's role. It is the
[application directory](#reading-your-users-organizations-the-application-directory) read by your
application itself: the same answers, the same paging, the same statuses. Use it when nobody is signed
in (a background refresh, linking a record to a person), or for your own team, who are not members of
the organizations they look after.

**1. The consent.** The scope is `organizations.read.all`. The `.all` means every organization **that
enabled your application**, and no other: it never reaches an organization that did not.

- A platform administrator decides it per application: the console, the application's page, tab
  **Application identity keys** (Arabic: «مفاتيح هوية التطبيق»), switch **Organization directory for the application's
  server** (Arabic: «دليل المنظمات لخادم التطبيق»). Changing it needs `apikeys:create`, the permission
  that creates machine keys. **It is on by default**, for existing applications too; switch it off for an
  application that should not read organizations. An organization that enabled your application is not
  asked again.
- **Ask for it explicitly** at the token endpoint: `scope=organizations.read.all` (alone or with other
  machine scopes). A request with no `scope` never includes it. The SDK's `GetMachineAccessTokenAsync`
  sends no `scope`, so its tokens do not carry it: obtain this token with your own request
  ([the grant](#the-grant-for-clients-that-are-not-net)).
- **Switching it off takes effect at your next read**, whatever your token still says, and a new token
  request for the scope answers `Auth.InvalidScope`.

**2. The endpoints.** Three reads, `GET` only, the machine token in the `Authorization` header and
nowhere else. Every answer is `application/json` with `Cache-Control: no-store`.

| Path | What it returns |
|---|---|
| `/api/v1/app/machine/organizations/{orgId}` | `{ id, name, logoUrl }` |
| `/api/v1/app/machine/organizations/{orgId}/members` | one page of the organization's active members **whose account is active and who hold at least one active, unexpired role of your application in it**, each with `applicationRoles` (always present) |
| `/api/v1/app/machine/organizations/{orgId}/invitations` | one page of the invitations that carry **your** application's role |

Paging, the `status` filter and every member of the answers are those of the
[application directory](#reading-your-users-organizations-the-application-directory). The members list
leaves out the organization's other people on purpose: no person vouches for a machine read, so it holds
only the people your application already serves. A deactivated, locked or not yet verified account is left out too, even while it still holds a role. `totalCount` counts that same set.

**3. The answers you can get.**

| Status | `code` | Meaning |
|---|---|---|
| 200 | | the read |
| 400 | `Paging.PageNumberOutOfRange`, `Paging.PageSizeOutOfRange`, `Http.BadRequest` | a page value or a `status` value cannot be read |
| 401 | `Http.TokenExpired`, `Http.Unauthenticated` | the token expired, or is not a machine token (a user's token, a platform token, a forged one) |
| 401 | `Http.TokenRevoked` | your application is inactive or deleted; answered exactly as a revoked token |
| 403 | `Http.Forbidden` (with `WWW-Authenticate: Bearer error="insufficient_scope", scope="organizations.read.all"`) | the token was not granted the scope, or the consent was switched off |
| 404 | `Organization.NotFound` | the organization does not exist, is inactive, never enabled your application, or let it lapse: one answer for all four |
| 429 | `Http.RateLimited` (with `Retry-After`) | the budget below is spent |

**4. The budget.** The same `app-read` budget as the application directory, counted apart from it: your
machine reads and your users' reads from one address have a share each, and so do two applications
behind one address. Only a machine token that validates and carries `organizations.read.all` counts on
your application's share; anything else counts on the address's small one. At the gateway every `/app/`
call from one address shares one per-address limit, machine and user reads alike: size it for both.

**5. A leaked key.** Whoever holds your machine key can read these directories until you revoke it.
Revoking stops new tokens at once; a token already issued lasts five minutes at most.

**Who inside your application sees the data.** AuthSystem hands this directory to your **server**.
Which of your own staff see it is your application's decision: gate the page by your application's own
role. To show an organization's directory to **that organization's own people**, use the
[application directory](#reading-your-users-organizations-the-application-directory) with their token
instead: it applies their organization permissions (members need `org:members:read`, invitations
`org:members:invite`). Serving them from the machine read would show a plain member what AuthSystem
itself refuses them.

*In code:* `Auth/Auth_API/Modules/OrganizationManagement/Controllers/ApplicationMachineOrganizationsController.cs`;
`Auth/Auth.Application/Features/Organizations/ApplicationDirectory/ApplicationDirectoryAccess.cs`.

---

## Server-side web applications (Backend-for-Frontend)

A **Backend-for-Frontend (BFF)** is a server that runs the sign-in flow on behalf of a browser
application. It keeps the access and refresh tokens on the server and gives the browser only its own
HttpOnly session cookie, so no token is ever readable by a script in the page. The IETF's "OAuth 2.0
for Browser-Based Applications" (draft-ietf-oauth-browser-based-apps) describes it as the pattern that
keeps every token out of the browser. A BFF can start with no special registration (point 1), as a
public client, and then move to [confidential mode](#confidential-mode-bind-the-tokens-to-your-servers-key), which binds its
tokens to its own key.

**1. It signs in as a public client, from the server.** The BFF runs the flow of
[Step 2](#step-2-how-a-person-actually-signs-in) exactly as a browser application would:
`authorization_code` with PKCE `S256` and your `client_id`, and no client authentication. The
difference is where the work happens: the BFF creates the code verifier, receives the callback,
calls `POST /api/v1/auth/token` and stores the tokens. The browser gets the BFF's own cookie and
nothing else. This is public mode: a refresh token copied out of the BFF's store works for whoever
holds it. [Confidential mode](#confidential-mode-bind-the-tokens-to-your-servers-key) closes that.

**2. There is no id_token.** The discovery document has no `id_token_signing_alg_values_supported`,
and the token response carries no `id_token`. Configure your library as a plain OAuth 2.0 client and
read the person from [UserInfo](#reading-the-users-profile-userinfo) or from the access token's
claims. Many OpenID Connect libraries refuse a code response without an id_token while `openid` is in
the scope: turn that check off, or use the library's OAuth 2.0 mode.
*In code:* `Auth/Auth.Application/Features/Discovery/GetDiscoveryDocument/GetDiscoveryDocumentQueryHandler.cs`.

**3. Refresh one person's tokens one at a time.** A server holding many people's tokens must follow
three rules:
- **One refresh at a time per person's session.** Take a lock around the refresh. If the BFF runs on
  more than one instance, the lock must be shared between them (a distributed lock).
- **Store the rotated refresh token before you answer the browser.** The old one stops working the
  moment the new one is issued.
- **Always send `client_id` with `grant_type=refresh_token`.** It is what earns your application the
  replay grace (`Jwt:ApplicationRefreshReplayGraceSeconds`, 30 seconds by default): a just-rotated
  token presented again by the same application inside that window is answered, not treated as theft. Without
  `client_id`, a refresh token presented again after its rotation (a retry after a lost response, or a
  second instance that still held the old token) reads as a stolen token, and AuthSystem signs the
  person out of **every** application. In confidential mode the client assertion earns the same
  grace, with or without `client_id`.
*In code:* `Auth/Auth.Application/Features/Authentication/RefreshToken/RefreshTokenCommandHandler.cs`.

**4. Sign-out, in this order.** End the BFF's own session; revoke the refresh token with
`POST /api/v1/auth/revoke`; then send the browser to the discovery document's `end_session_endpoint`
with your `client_id` and a registered `post_logout_redirect_uri`. AuthSystem asks the person to
confirm on the next screen (a plain visit to that address signs nobody out); once they confirm, the
AuthSystem session ends too and the browser comes back to you. In
[confidential mode](#confidential-mode-bind-the-tokens-to-your-servers-key) the BFF asks AuthSystem to
end the session from its server first, instead of revoking; the browser then still goes to
`end_session_endpoint`, which in the common case finds nothing left and sends it straight back, with no
confirmation screen: see
[Signing out from your server](#signing-out-from-your-server-server_end_session_endpoint).
A sign-out of AuthSystem in the browser the person signed in from ends the BFF's session at AuthSystem
too ([single logout](#single-logout-a-sign-out-ends-your-session-too)): the BFF learns it when its next
refresh is refused, at most one access token lifetime later.
Revocation spends the same per-address budget as the token endpoint (point 7): on a 429 from
`POST /api/v1/auth/revoke`, retry after the number of seconds in `Retry-After`. Revocation is
idempotent, so sending it again is safe.

**5. Your own cookies.** For every cookie the BFF sets: the `__Host-` prefix, `Secure`, `HttpOnly` and
`Path=/`. The cookie that carries `state` and the code verifier across the trip to AuthSystem must be
`SameSite=Lax`: a `Strict` cookie is not sent on the cross-site return to your callback. Protect the
BFF's own state-changing endpoints against cross-site request forgery (CSRF: another site making the
person's browser send a request to yours).

**6. Origins.** The BFF's calls to the token endpoint are server-to-server and need no CORS entry.
Your origin never belongs in `IdentityProvider:FirstPartySpaOrigins`: that list is the platform's own
console and accounts application, and an origin listed there may sign in with a password, spend the
platform's refresh cookie and confirm the platform's sign-out. Your origin can leave
`Cors:AllowedOrigins` only once your browser code calls no endpoint of this API at all, not just the
token endpoint: any call the page still makes directly (UserInfo, a profile read) needs that entry.

**7. Rate limits.** The token and revocation endpoints have their own per-address budget, apart from
the sign-in limit: 300 requests a minute by default, both at the API (`RateLimiting:TokenPermitLimit`)
and at the gateway (`GatewayRateLimiting:TokenPermitLimit`). One formula sizes every token budget:
limit ≥ (people signed in at once ÷ access-token minutes + sign-ins a minute) × 1.5 + the largest group
that signs in at once. Ask the administrator to raise both limits together: the lower of the two is the
one your server meets. Every request your server sends through the gateway (token,
UserInfo and any other call) also spends the gateway's global per-address limit (1000 a minute by
default), so the administrator checks that one against your server's total traffic too. UserInfo stays on the gateway's general `api` policy (100 a
minute per address by default), so a BFF that reads UserInfo on every request, rather than once per
sign-in, will meet that limit. See [Rate limits](#rate-limits-on-the-endpoints-you-will-call).

In [confidential mode](#confidential-mode-bind-the-tokens-to-your-servers-key) your server is counted
by **application**, not by address: every token request that carries a client assertion that verifies
counts on your application's own budget (`RateLimiting:TokenApplicationPermitLimit`, 3000 a minute by
default), whatever address it comes from. Only an assertion signed with your key can spend it, and each
assertion is counted there once: a copy of one already seen counts on the address it comes from. At the
gateway, token requests that carry an assertion have their own per-address ceiling
(`GatewayRateLimiting:TokenAssertionPermitLimit`, 6000 a minute by default) and are not counted by the
global per-address limit. The same formula sizes the per-application budget; 3000 serves about 20,000
people signed in at once with 15-minute access tokens, with room for a few hundred sign-ins a minute.
On a 429, retry after the `Retry-After` header with a new assertion, as client libraries do for every
request: a resent assertion counts as one that did not verify, on your address. A server in public
mode (no assertion) is still counted by its address.
- **Send the form with a `Content-Length`.** The gateway and the API look for the assertion only in a
  form (`application/x-www-form-urlencoded`) POST with a declared `Content-Length` of at most 16 KB, which
  is what most HTTP clients send for a form. A chunked or larger request is counted per address (300 a
  minute) and, at the gateway, in the global per-address limit.
- **One budget per application.** Your application's machine key and its sign-in key share it: machine
  tokens (`client_credentials`) count in it too, so add them to the sizing.
- **Per API process.** Each instance of the Auth API keeps its own per-application budget and its own
  record of the assertions it has counted. With your requests spread over several instances, each one
  counts only what it receives, and a copy of an assertion may count once on each. The formula's result
  divided by the number of instances is enough for each when the spread is even; the full result is the
  safe setting when it is not.

**8. What the session list shows.** The person's "where you are signed in" list, their sign-in
history, the location, the administrator's "last sign-in address" and the new-device e-mail describe
where the sign-in came from.
- In [confidential mode](#confidential-mode-bind-the-tokens-to-your-servers-key), that is the person's
  browser as AuthSystem saw it at the authorize step: its address and its `User-Agent`, and the device
  of the person's own sign-in. Your server's address and user agent are not used, so it does not need
  to forward the browser's `User-Agent` or address, and anything it forwards is ignored.
- In public mode (no client assertion), it is whoever called the token endpoint: for a BFF, your
  server. One exception: when that request sends no device identifier (`X-Device-Id`) and the
  person's own sign-in sent one, the new-device e-mail and the person's list of known devices name
  the browser that signed in and asked for the code, as in confidential mode: the device of the
  person's own sign-in, with the `User-Agent` the authorize step saw. A web application, a mobile app
  that opens the sign-in page in the phone's browser, and a server without a key are then all
  recognised as the browser the person used, so the token request's own HTTP library never reads as
  a new device. The session's address and description and the sign-in history stay the token
  request's; the session is listed under that browser in the person's devices, and forgetting that
  browser also ends it. After that, the browser asks for a sign-in before it enters any application.

Your server's renewals change only the session's "last active" time. A BFF that refreshes ahead of
time, while the person is idle, moves it too.

Two limits:
- The new-device e-mail is not a defence against a stolen sign-in cookie. On this path the device is
  the person's own sign-in, so anyone holding the person's sign-in cookie who sends a browser header of
  the same family and operating system raises no new-device e-mail. This holds in confidential mode,
  and in public mode when the token request sends no device identifier.
- In confidential mode, the device identifier on a server-side session also counts in the lock's
  familiar-source check (the check that lets a person through a temporary lock from a place they signed
  in from before) while your server keeps renewing. That check reads an identifier the client supplies,
  and is planned for removal.
*In code:* `Auth/Auth.Domain/Entities/AuthorizationCode.cs` (`OriginFor`, and `DeviceFor` for the device
in public mode), called from
`Auth/Auth.Application/Features/Authentication/TokenExchange/ExchangeAuthorizationCodeCommandHandler.cs`.

### Confidential mode: bind the tokens to your server's key

In public mode, a refresh token taken from your BFF's token store (a backup, a log, a database read)
works for whoever holds it, until it expires (`Jwt:RefreshTokenLifetimeDays`). In **confidential
mode** your server proves who it is at every code exchange and every refresh with `private_key_jwt`
(a short statement signed with its private key, RFC 7523), and the refresh tokens it receives are
**bound** to that proof: a stolen one cannot be used to get tokens without your server's private key (RFC
6749 §6; the OAuth 2.0 Security Best Current Practice, RFC 9700, on refresh-token protection). Whoever holds
it can still revoke it at `POST /api/v1/auth/revoke`, which ends that person's session on your server (see
Revocation below). It is the same
application, the same `client_id`, the same roles and the same access-token audience.

1. **Create a sign-in key.** In the console: Applications › your application › Application identity keys ›
   Generate key › Purpose: **Sign-in**. A sign-in key cannot obtain machine tokens, and a machine key
   cannot complete a sign-in: one purpose per key, at most three active keys of each purpose. The key
   is ES256 (P-256), as for [machine credentials](#machine-credentials).
2. **Register your callback as a server-side redirect URI.** Add it to **Server-side redirect URIs**
   (and your sign-out return to **Post-logout redirect URIs**). An address is in one list or the
   other, never both (`Application.RedirectUriInBothLists`). A code issued to a server-side redirect
   URI can be redeemed only with a valid assertion.
3. **Send the assertion on every `authorization_code` and `refresh_token` request**, with the same
   form fields and rules as [machine credentials](#machine-credentials): `iss` and `sub` are your
   `client_id`, `aud` is the discovery document's `issuer`, `exp` at most five minutes ahead, and a
   new `jti` every time (a `jti` is accepted once, across every grant). `client_id` becomes optional;
   when sent, it must name your application. PKCE stays mandatory.

   ```http
   POST /api/v1/auth/token
   Content-Type: application/x-www-form-urlencoded

   grant_type=authorization_code
   &code=<the code>
   &redirect_uri=https://app.example.com/bff/callback
   &code_verifier=<the verifier>
   &client_assertion_type=urn:ietf:params:oauth:client-assertion-type:jwt-bearer
   &client_assertion=<the signed assertion>
   ```
4. **Retire the public path.** Once your browser no longer runs the flow itself, empty the public
   **Redirect URIs** list. While it still holds addresses, codes issued to them are redeemable without
   the key, and their tokens are unbound.

What changes for your server:
- A bound refresh token presented **without** the assertion is refused with `Auth.InvalidClient`
  (400) and nothing changes: it is not rotated, not counted as reuse, and nobody is signed out. The
  same holds at `POST /api/v1/auth/refresh`.
- A public code or an unbound refresh token presented **with** a valid assertion is accepted, and what
  it issues is bound. An existing BFF can switch without signing anyone out, **provided every instance
  of your server sends the assertion from the same moment**: during a rolling switch, an instance that
  still refreshes without the assertion and retries a token another instance just rotated meets the
  reuse rule, and the person is signed out everywhere. Tokens issued before the switch stay unbound
  until an authenticated refresh rotates them (with refresh-token rotation off, never): the full
  protection comes from sign-ins on a server-side redirect URI.
- An assertion that does not authenticate (wrong key, wrong purpose, another application's key, a
  replayed `jti`, `aud` set to the token endpoint instead of the issuer, expired) answers
  `Auth.InvalidClient`, and the code is **not** consumed. This applies to a public code too: a broken
  assertion sent with it is refused, not ignored.
- A code issued to a server-side redirect URI, presented again after your server redeemed it, revokes
  what it issued only when the request is authenticated. Seeing a redeemed code is no way to sign the
  person out of your server's session. (A refresh token is different: see Revocation.)
- The person's session, sign-in history and new-device e-mail describe their browser, not your server
  ([point 8](#server-side-web-applications-backend-for-frontend) above).
- Every successful token response carries `Cache-Control: no-store`.
- Revocation: `POST /api/v1/auth/revoke` ignores a `client_assertion`. Whoever holds a token may
  revoke it, as before, a bound refresh token included: someone who stole one cannot get tokens with
  it, but can end that person's session on your server by revoking it.
- Sign-out: your server can end the person's AuthSystem session in their browser too, at the
  `server_end_session_endpoint`, so that the browser's trip through `end_session_endpoint` usually
  shows no confirmation screen
  ([Signing out from your server](#signing-out-from-your-server-server_end_session_endpoint)).
*In code:* `Auth/Auth.Application/Features/Authentication/Common/ClientAuthenticator.cs`;
`Auth/Auth.Application/Features/Authentication/TokenExchange/ExchangeAuthorizationCodeCommandHandler.cs`;
`Auth/Auth.Application/Features/Authentication/RefreshToken/RefreshTokenCommandHandler.cs`;
the decision record is `docs/adr/0003-confidential-server-side-clients.md`.

---

## What you can discover at runtime

Three addresses on the auth server are anonymous, unversioned, and exempt from gateway-token checking.
They are how any client, in any language, learns what it needs.
*In code:* `Auth/Auth_API/Controllers/DiscoveryController.cs:18-20,35,54,69`;
the exemption is `Auth/Auth_API/appsettings.json:96-102`.

**`GET /.well-known/openid-configuration`** returns the OpenID Connect discovery document. Its fields, as
this server builds them:

| Field | Value |
|---|---|
| `issuer` | The server's configured `Jwt:Issuer` |
| `jwks_uri` | `{public base URL}/.well-known/jwks.json` |
| `authorization_endpoint` | `{public base URL}/api/v1/auth/authorize` |
| `token_endpoint` | `{public base URL}/api/v1/auth/token` |
| `userinfo_endpoint` | `{public base URL}/api/v1/auth/userinfo` — takes your application's access token ([UserInfo](#reading-the-users-profile-userinfo)) |
| `end_session_endpoint` | `{public base URL}/api/v1/auth/end-session` |
| `revocation_endpoint` | `{public base URL}/api/v1/auth/revoke` |
| `server_end_session_endpoint` | `{public base URL}/api/v1/auth/end-session/server` — not a registered metadata name: this server's own, for a server-side application in confidential mode ([Signing out from your server](#signing-out-from-your-server-server_end_session_endpoint)) |
| `response_types_supported` | `["code"]` |
| `subject_types_supported` | `["public"]` |
| `token_endpoint_auth_methods_supported` | `["none", "private_key_jwt"]` — a browser or mobile application signs users in as a public client, with no client secret (`none`); `private_key_jwt` authenticates [machine credentials](#machine-credentials) on `client_credentials`, and a server-side web application's `authorization_code` and `refresh_token` in [confidential mode](#confidential-mode-bind-the-tokens-to-your-servers-key); `token_endpoint_auth_signing_alg_values_supported` is `["ES256"]` |
| `scopes_supported` | `["openid", "profile", "email", "phone", "organizations.read"]` — what `/auth/authorize` grants; each application only those an administrator allowed it, plus `openid` |
| `grant_types_supported` | `["authorization_code", "refresh_token", "client_credentials"]` — the last for [machine credentials](#machine-credentials) |
| `code_challenge_methods_supported` | `["S256"]` |
| `prompt_values_supported` | `["login", "none", "create"]` — `create` opens registration instead of sign-in whenever the person has to authenticate |
| `ui_locales_supported` | `["en", "ar", "tr", "fr", "zh", "ur", "fa"]` — the `ui_locales` values that change the sign-in and sign-out pages ([step 2](#step-2-how-a-person-actually-signs-in)) |
| `claims_supported` | `["sub","email","name","roles","permissions","iat","exp","aud","iss","given_name","family_name","locale","zoneinfo","picture","email_verified","phone_number","phone_number_verified"]` — the access token's claims, then what UserInfo adds for the granted scopes |

*In code:* `Auth/Auth.Application/Features/Discovery/GetDiscoveryDocument/GetDiscoveryDocumentQueryHandler.cs:34-81`.
The `v1` in those paths is a hard-coded literal, not derived from your request. There is no
`id_token_signing_alg_values_supported`: this server does not issue OIDC id_tokens, and the document
deliberately omits what it does not implement. There is no `introspection_endpoint` either:
introspection answers your own server about your own tokens, with its machine token
([Machine credentials](#introspection-is-this-token-still-active)), not the client libraries that read
this document.

**Revoking tokens (`revocation_endpoint`).** When a user signs out of your application, or you no longer
need a token, post it to `/api/v1/auth/revoke` as `application/x-www-form-urlencoded`:
`token=<the token>` and `token_type_hint=access_token` or `refresh_token` (a wrong hint is
harmless: the server then looks under the other type). No client authentication is needed: whoever
holds a token may revoke it, and a `client_assertion` sent here is ignored (RFC 7009 §2.1 lets a
server demand it from confidential clients; this one accepts the holder's revocation, deliberately). The answer is 200 with an empty body for any token, valid or not; 400 only when `token` is
missing. Revoking your **access token** stops that one token at once: UserInfo then answers 401
`Http.TokenRevoked`. Revoking your **refresh token** ends the whole session it belongs to: the refresh
token and every access token of that session (401 `Http.SessionRevoked`), and nothing else the user holds.
So at sign-out, revoke the refresh token. This does not end the user's session on the sign-in page itself,
which can sign them straight back in; that is the `end_session_endpoint` flow. The server also does this on
its own: when an administrator switches your application off, deletes it, restricts it to invited users,
or removes a user's access to it, the tokens your application holds for those sessions get 401 from the
next call.

Revocation holds on this server's own endpoints (UserInfo and the rest of its API). If your own backend
validates the access token itself, for example with `Auth.Sdk`, it does not see the revocation and accepts
the token until its `exp`.

Never send the same refresh token twice, except to recover a refresh whose response never arrived: then
retry once, at once, with your `client_id`, inside the short window described in step 9, which the
server answers once. Any other second presentation of a refresh token is treated as stolen: every session of the
user ends, in every application and on the sign-in page. On any doubt, sign the user in again instead.
*In code:* `Auth/Auth_API/Modules/Authentication/Controllers/AuthController.cs:1057-1078`.

**Signing the user out of AuthSystem too (`end_session_endpoint`, RP-Initiated Logout).** Revoking your
tokens ends your session; the person's single sign-on (SSO) session on AuthSystem, the one that signs them
into applications without a password, stays. To end it as well, first end your own session (revoke your
refresh token), then send the browser, as a navigation, to:

```
GET {public base URL}/api/v1/auth/end-session
    ?client_id=<your application code>
    &state=<an opaque random value, at most 512 characters>
    &post_logout_redirect_uri=<an address registered for your application>
    &ui_locales=<your current language, optional>
    &ui_theme=<light, dark or system, optional>
```

`ui_locales` (RP-Initiated Logout) and `ui_theme` shape the sign-out pages exactly as they shape the
sign-in pages ([step 2](#step-2-how-a-person-actually-signs-in)).

* **There is no `id_token_hint`.** This server issues no id tokens, so it cannot tell your request from
  any page that loads this address. When an SSO session is live, it therefore shows its sign-out page and
  the person decides. «End sign-in on this browser» ends the SSO session, and only after the server confirms that does the
  browser come back to your `post_logout_redirect_uri`, with your `state`. «Keep me signed in on this browser» (the Cancel of
  that page) goes to the person's AuthSystem profile, never back to you.
* **With no SSO session left** (already signed out, expired, another tab finished it), there is nothing to
  confirm: the browser comes straight back to your address with `state`.
* **So arriving at your return address means the SSO session has ended.** Your `state` comes back as a
  query parameter, appended with `?` or `&` to the address exactly as you registered it. Check it as you do
  after sign-in.
* **Register the address first.** In the console, open the application and add it under **Post-logout
  redirect URIs** (Arabic: «عناوين العودة بعد تسجيل الخروج»), one per line, beside the redirect URIs you use for
  sign-in; the two lists are separate permissions. The same rules as for redirect URIs apply: at most 20,
  each absolute, without a fragment, at most 500 characters, `https` (`http` only for `localhost`). And one
  more: printable ASCII only, with no space or control character; percent-encode anything else
  (`/caf%C3%A9`, not `/café`). The API field is `postLogoutRedirectUris` on the application, with its own
  codes `Application.PostLogoutRedirectUriInvalid` and `Application.PostLogoutRedirectUrisTooMany`.
* **The match is exact.** Scheme, host, port, path, letter case, a trailing slash and the query all count:
  `https://app.example.com/signed-out/` is not `https://app.example.com/signed-out`. When you send it,
  percent-encode the whole address as a query value (`encodeURIComponent`, `Uri.EscapeDataString`): an
  unencoded `+` or `&` inside it arrives changed, and no longer matches.
* **A return that cannot be honoured is ignored, not refused.** An address that is not registered for the
  `client_id` you send, a missing `client_id`, or a `state` longer than 512 characters: the person still gets
  the sign-out page, or the AuthSystem «signed out» page when there was no session, and is not sent back to
  you. Nothing tells your application, so register exactly the address you send. A `client_id` that names
  no active application keeps its answer to your request: 400 `Auth.InvalidClient`. Only when your
  application is switched off or deleted while the person is on the sign-out page does the return end
  differently: no error, the AuthSystem «signed out» page.
* **Keep `state` opaque.** It is carried on AuthSystem's own pages; a value that holds a whole address
  (`https://…`) may be refused by a web application firewall. The sign-out page names your return address
  by a hash in the internal parameter `plr`, never by the address itself; do not send `plr` yourself.

*In code:* `Auth/Auth.Application/Features/Authentication/EndSession/EndSessionCommandHandler.cs`
(the decision) and `Auth_UI/apps/accounts/src/pages/logout.tsx` (the confirmation page).

#### Signing out from your server (`server_end_session_endpoint`)

A server-side application in [confidential mode](#confidential-mode-bind-the-tokens-to-your-servers-key)
can end the person's single sign-on session itself, from its server, so that the confirmation screen is
not needed. The confirmation exists because a browser address cannot tell your request from any page that
loads it; this request proves who asks with two things only your server holds together: an assertion signed with your
**sign-in key**, and the refresh token of the person's session, **bound** to that key. It reads no cookie,
so no page in a browser can make it act. It is not part of a published standard: the discovery document
names it `server_end_session_endpoint`, and a server that does not list it does not have it.

```http
POST /api/v1/auth/end-session/server
Content-Type: application/x-www-form-urlencoded

refresh_token=<the session's refresh token>
&client_id=<your application code, optional>
&client_assertion_type=urn:ietf:params:oauth:client-assertion-type:jwt-bearer
&client_assertion=<a new assertion signed with your sign-in key>
```

The assertion follows the same rules as on the token endpoint (`aud` is the `issuer`, a new `jti` every
time). What it ends: your application's session at AuthSystem (the refresh token and every access token
of that session, as revocation does), and the AuthSystem session of the browser the person signed in from,
the one this refresh token was issued from. With it, every other session that began from that AuthSystem
session ends too, other applications' and AuthSystem's own console and accounts pages
([single logout](#single-logout-a-sign-out-ends-your-session-too)). The person's other browsers and
devices stay signed in. The next sign-in in that browser, to any application, asks for the password.

The answers:
- **200** `{"sso_session_ended": true}`, with `Cache-Control: no-store`: this call ended the AuthSystem
  session your refresh token was issued from. It says what this call did, never what the browser holds:
  a browser that lost its AuthSystem cookie (a browser session closed and reopened) and signed in again
  holds another session, which no token of yours names. When the person signed in again in the same
  browser after their AuthSystem session went idle, your refresh token moves to the new session, so
  this call ends that new one and answers `true` (with single logout off, it moved nothing and answered
  `false` while the browser stayed signed in).
- **200** `{"sso_session_ended": false}`: this call ended no browser session. If your token was live,
  your session at AuthSystem has ended (the token carried no link to a browser session, issued before
  AuthSystem recorded it, or the linked session was already over); if it was stale or expired, nothing
  ended here.
- **400** `Auth.InvalidClient`: the assertion did not authenticate a sign-in key of a live application
  (machine-purpose key, wrong signature, replayed `jti`, wrong `aud`, application switched off).
  Nothing ended.
- **400** `Auth.InvalidToken`: the refresh token is unknown, belongs to another application, or is not
  bound to your key (issued in public mode). Nothing ended. The answer is the same for all three.
- **400** `Auth.RefreshTokenRequired`: no `refresh_token`.
- **429**: the token budget of your address (it spends the same budget as revocation). Retry after
  `Retry-After` with a new assertion, or fall back.

Rules for your server, one for every answer:
- **Call it before you revoke or discard the refresh token.** The token is the proof.
- **After any 200, do not revoke, and send the browser to `end_session_endpoint`** with your
  `client_id`, a registered `post_logout_redirect_uri` and a `state`, whatever `sso_session_ended`
  says. Only the browser's own cookie tells what is left there. When this call ended the browser's
  session (the common case), end-session finds nothing live and sends the browser straight back to your
  address, with no screen; the confirmation appears only when the browser holds a session this call did
  not end, and then it is the truth. (A revocation after a 200 would add nothing: a live token's session
  is over, and revoking a stale one is a no-op.)
- **On anything else, revoke and send the browser there too.** No `server_end_session_endpoint` in the
  discovery document (a server older than this endpoint), an error, a timeout or a 429: revoke the
  refresh token and send the browser to `end_session_endpoint`, as in
  [point 4](#server-side-web-applications-backend-for-frontend). The person always ends signed out of
  your application; at worst they see the confirmation screen.
- **A token rotated a moment ago still works here**, within the application replay grace
  (`Jwt:ApplicationRefreshReplayGraceSeconds`): the call then acts on the session's current token. A token
  rotated longer ago ends nothing and answers `false`, and it is never treated as a stolen token here,
  since this endpoint issues nothing.
- **Repeating it is harmless**: a second call, with a new assertion, changes nothing and answers `false`
  (it ended nothing); the end-session page then finds no session in the browser and sends it straight
  back.
- **Only bound tokens qualify.** A token issued in public mode becomes bound at its first refresh with an
  assertion, when refresh-token rotation is on (`Jwt:RotateRefreshTokens`, the default); until then this
  endpoint refuses it and your server falls back.
- **It is audited** when it ends something: a call that ended a session writes one row, a sign-out of
  one device, with your application and the session. A repeat or a stale token writes none.

*In code:* `Auth/Auth.Application/Features/Authentication/ServerSignOut/ServerSignOutCommandHandler.cs`;
the decision record is `docs/adr/0004-server-side-sign-out.md`.

**`GET /.well-known/jwks.json`** returns the public signing keys, the current one first, each entry shaped
`{"kty":"RSA","use":"sig","alg":"RS256","kid":"<key id>","n":"…","e":"…"}`. It holds one key today, and up to
four while the signing key changes: pick the key by the token's `kid`. The answer may be cached for 5 minutes
(`Cache-Control: public, max-age=300`).
*In code:* `Auth/Auth.Infrastructure/Authentication/JwtTokenService.cs:307-337`;
`Auth/Auth_API/Controllers/DiscoveryController.cs:77`.

**`GET /.well-known/public-key.pem`** returns the current signing key as `text/plain`, in a
`-----BEGIN RSA PUBLIC KEY-----` block, for tooling that wants PEM rather than JWKS. It changes when the
signing key changes, and a copy pinned in configuration then stops matching: prefer the JWKS.
*In code:* `JwtTokenService.cs:341-356`.

---

## Error responses you will see

One shape comes back from AuthSystem, from the API and from the gateway alike: every error is
`application/problem+json` (RFC 9457), and its `code` member is always present. **Branch on `code` and on
nothing else.** Every code you can receive is published in
[`docs/api/error-codes.json`](../docs/api/error-codes.json), with its status, and a published code is
never renamed, removed or reused. The decision is recorded in
[ADR 0001](../docs/adr/0001-error-contract.md).

| Member | What it holds |
|---|---|
| `code` | Always present, always a published code |
| `type`, `title` | The framework's defaults for the status: an RFC 9110 link and the standard reason phrase. A 429 has no `type`. Never the code |
| `status` | The same number as the status line |
| `detail` | The published sentence for `code`, in the request's language, with a `Content-Language` header. Never exception text |
| `instance` | The request path |
| `traceId` | Identifies the request; quote it when you report a fault |
| `errors` | Only on a validation failure with two or more rules broken: `[{ "code", "pointer" }]`, where `pointer` is the RFC 6901 pointer of the request-body member, such as `#/newPassword`, and is left out when the failure is not about one |

**A validation code names the rule, not the field:** `Password.TooLong`, `Email.Required`,
`Paging.PageSizeOutOfRange`. A missing body member reaches the validators and gets its rule's code, such
as `Email.Required`; a body that does not parse or bind, such as text where a number belongs, is
`Http.BadRequest` with no `errors`.

**A business-rule failure carries the handler's own code.** Revoking an API key that is already revoked:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.10",
  "title": "Conflict",
  "status": 409,
  "detail": "The API key has already been revoked.",
  "instance": "/api/v1/apikeys/4b8d0f3e-2a61-4c7e-9f15-6d3a2e1b7c90/revoke",
  "code": "ApiKey.AlreadyRevoked",
  "traceId": "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-00"
}
```

**A gateway-token rejection is HTTP 403 with the code `Auth.InvalidGatewayToken`**, whether the header is
missing or does not match — which is exactly what limitation 1 produces:

```json
{
  "type": "https://tools.ietf.org/html/rfc9110#section-15.5.4",
  "title": "Forbidden",
  "status": 403,
  "detail": "Invalid or missing gateway token. Direct API access is not allowed.",
  "instance": "/api/v1/app/machine/apikeys/validate",
  "code": "Auth.InvalidGatewayToken",
  "traceId": "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-00"
}
```

*In code:* `Auth/Auth_API/Common/Middleware/GatewayTokenValidationMiddleware.cs:54,75`.

**Errors the framework produces carry a transport code.** `Http.BadRequest` (400, including a body that
is not valid JSON), `Http.Unauthenticated` (401), `Http.Forbidden` (403), `Http.NotFound` (404),
`Http.MethodNotAllowed` (405), `Http.ContentTooLarge` (413), `Http.UnsupportedMediaType` (415),
`Http.RateLimited` (429), `Http.Unavailable` (502, 503, 504) and `Http.Unexpected` (500). A 401 for an
expired access token has the code `Http.TokenExpired` and still carries the `Token-Expired: true` header;
a revoked token or session is `Http.TokenRevoked` or `Http.SessionRevoked`.

**A rate-limit rejection is HTTP 429 with the same shape from the API and from the gateway.** The wait is
the `Retry-After` header, in whole seconds, rounded up; there is no `retryAfter` member in the body:

```http
HTTP/1.1 429 Too Many Requests
Content-Type: application/problem+json
Retry-After: 43
```

```json
{
  "title": "Too Many Requests",
  "status": 429,
  "detail": "Too many requests. Please try again later.",
  "instance": "/api/v1/auth/token",
  "code": "Http.RateLimited",
  "traceId": "00-0af7651916cd43dd8448eb211c80319c-b7ad6b7169203331-00"
}
```

*In code:* the 429 is set in `Auth/Auth_API/Program.cs:1018-1052` and `Auth/API_Gateway/Program.cs:334-374`.
A 503 `Http.Unavailable` — the database or another dependency is unreachable — carries `Retry-After` too.

---

## Rate limits on the endpoints you will call

**Sign-in endpoints are throttled at 20 requests per 60 seconds, per client IP address.** That applies to
`POST /api/v1/auth/login`. The window is fixed and the queue length is zero, so request 21 inside the
window is rejected immediately rather than waiting.
*In code:* the `login` policy in `Auth/Auth_API/Program.cs`; the numbers are `LoginPermitLimit` and
`LoginWindowSeconds` in the `RateLimiting` section of `Auth/Auth_API/appsettings.json`.

**The token endpoint has its own budget: 300 requests per 60 seconds, per client IP address.** That
applies to `POST /api/v1/auth/token` (code exchange, refresh and the machine grant), to
`POST /api/v1/auth/revoke` and to `POST /api/v1/auth/end-session/server`, at the API and at the gateway
alike. It is separate from the sign-in limit because a server renews all of its users' tokens from one
address, while nothing at these endpoints can be guessed. A server-side application sizes it as described under
[Server-side web applications](#server-side-web-applications-backend-for-frontend), point 7.
*In code:* the `token` policy in `Auth/Auth_API/Program.cs` and in `Auth/API_Gateway/Program.cs`;
`token-route`, `revoke-route` and `end-session-server-route` in `Auth/API_Gateway/appsettings.json`.

**There is deliberately no general rate limit on the API.** Only the endpoints that opt into a named
policy are throttled there, and no global limiter is configured. If you go through the gateway, its
global limit and its route policies apply as well.
*In code:* the `AddRateLimiter` block in `Auth/Auth_API/Program.cs`.

**The machine credential checks count per application and per address: 60 per 60 seconds by default.**
That applies to the three paths under `/api/v1/app/machine/` that check an API key, a webhook key or a
token, together: each application's server has its own budget at each address, decided by its validated
machine token's `client_id`. A request whose token does not validate, or lacks the check's scope, counts
on a separate budget of the same size for its address. The numbers are `ApiKeyValidatePermitLimit` and
`ApiKeyValidateWindowSeconds`. At the gateway these paths ride `app-route` and its per-address
`app-read` policy (600 a minute): keep that at or above this limit times the applications behind one
address.
*In code:* the `apikey-validate` policy in `Auth/Auth_API/Program.cs`;
`Auth/Auth_API/Common/Middleware/ApplicationReadClassificationMiddleware.cs`.

**UserInfo has its own gateway route on the `api` policy**, so profile reads never spend the sign-in
budget of 20 a minute that sign-in shares with the rest of `/api/v1/auth/` at the gateway. The `api` limit is per
client address, and your server calls from one address for all your users: call UserInfo once per
sign-in.
*In code:* `userinfo-route` in `Auth/API_Gateway/appsettings.json`.

---

## Asking for a language

AuthSystem returns error text, validation messages and success messages in seven languages: English
(`en`), Arabic (`ar`), Turkish (`tr`), French (`fr`), Chinese (`zh`), Urdu (`ur`) and Persian (`fa`).
*In code:* `Auth/Auth_Localization/Extensions/LocalizationServiceExtensions.cs:19`.

**Send a standard `Accept-Language` header.** That is the normal way and it works:

```http
GET /api/v1/apikeys HTTP/1.1
Host: auth.example.com
Authorization: Bearer <token>
Accept-Language: ar
```

**Four sources are checked, in this fixed order, and the first one that yields a supported language
wins:**

1. A `culture` query-string parameter, for example `?culture=ar`.
2. A culture cookie.
3. The `Accept-Language` header.
4. A custom `X-Language` header.

*In code:* `LocalizationServiceExtensions.cs:56-69`.

**The trap in that ordering:** `Accept-Language` is checked *before* `X-Language`. A client that sends
`X-Language: ar` and `Accept-Language: en` gets **English**, because the third provider already answered.
If you use `X-Language`, do not also send a conflicting `Accept-Language`.

**An unsupported or malformed value never produces an error.** The `X-Language` provider checks the value
against the supported list and returns nothing when it does not match, so the next provider — or the
default — takes over. An `Accept-Language` naming a language that is not supported falls through the same
way. Either path ends at English.
*In code:* `LocalizationServiceExtensions.cs:48,90-95`.

**Your own application's language is your own business.** The SDK sends no language header on the calls it
makes, so anything AuthSystem logs or returns to the SDK comes back in English.

**The pages your user sees are a different matter.** The sign-in and sign-out pages take your language and
colour mode from `ui_locales` and `ui_theme` on the authorize and end-session addresses, not from these
headers; [step 2](#step-2-how-a-person-actually-signs-in) describes both. A link of yours straight to an
AuthSystem page (the profile, for instance) may carry the same two parameters.

---

## Integrating without .NET

There is no SDK for any other language in this repository, and you do not need one. Everything the SDK
does over the wire is standard.

1. **Sign users in** with the authorization-code + PKCE flow in
   [Step 2](#step-2-how-a-person-actually-signs-in). Any OAuth 2.0 or OpenID Connect client library
   supports it. Point the library at `https://<your auth host>/.well-known/openid-configuration` and it
   will discover the rest.
2. **Validate the access tokens** yourself. They are RS256-signed JWTs. Fetch
   `/.well-known/jwks.json`, cache the keys for an hour at most (fetch again at once when a token names a
   `kid` you do not hold, and keep no fallback to an older set), and verify the signature, the `iss` claim,
   the `aud` claim and the expiry. Read authorization out of the `permissions` and `roles` claims as described in the
   [claims reference](#claims-reference). A token that carries an `act` claim, whatever its value, was
   issued to another application acting for the person ([delegated access](#delegated-access-one-application-acting-for-its-users-in-another)):
   refuse it at every endpoint that must never run for an actor, and tell the calls you accept apart
   from the person's own wherever you record who did what (what `[DenyDelegated]` and `IsDelegated()` do
   for .NET, [6G](#6g-endpoints-an-actor-must-never-reach)).
3. **Read the user's profile** from `GET /api/v1/auth/userinfo` with the user's access token in the
   `Authorization` header: see [UserInfo](#reading-the-users-profile-userinfo).
4. **Validate API keys and webhook keys, and introspect your own tokens, as your server:** get a machine
   token with [the grant](#the-grant-for-clients-that-are-not-net), then call the three checks in
   [What a machine token opens](#what-a-machine-token-opens). Check a key's shape first (the last six
   characters are a CRC32 checksum, in base62, of everything before them), cache an invalid answer
   briefly, and answer your caller 503 with `Retry-After` when the check could not be made.

---

## Check it works

Do these three in order. Each one isolates a different failure.

1. **Confirm your application starts.** From your project's directory, run `dotnet run`. It should print
   its listening addresses and stay running. A crash at `UseAuthorization()` means you skipped
   `AddAuthorization()`; a crash at `MapControllers()` means you skipped `AddControllers()`.
2. **Confirm your host can reach AuthSystem's metadata.** From a terminal on the same machine, run
   `curl -s https://auth.example.com/.well-known/openid-configuration`. You should get JSON whose
   `issuer` exactly equals your `Issuer` setting. A connection error here will later look like a bad
   token, not a network problem.
3. **Call one protected endpoint of your own with a real token.** Get a token by completing the browser
   flow in Step 2, then call your endpoint with `Authorization: Bearer <token>`. A 200 means the whole
   chain works.

**The three failures you will actually hit, and how to tell them apart.**

- **401 from your own application** — the token was missing, expired, signed by a different key, or its
  `iss`/`aud` did not match your settings. Check `Issuer` and `Audience` first; the audience rule catches
  most people.
- **403 whose `code` is `Auth.InvalidGatewayToken`** — this is limitation 1. Your call never reached the
  endpoint.
- **403 from your own application after a successful authentication** — a permission check denied it. Look
  in your application's log for the SDK's warning line, which prints every permission the caller actually
  held next to the one you required.
  *In code:* `Auth/Auth.Sdk/Authorization/PermissionRequirementHandler.cs:70-72`.

---

## Where to read next

- [DEVELOPER_GUIDE.md](DEVELOPER_GUIDE.md) — running AuthSystem locally, and creating the applications,
  roles and permissions this guide assumes exist.
- [PRODUCTION_DEPLOYMENT_GUIDE.md](PRODUCTION_DEPLOYMENT_GUIDE.md) — where the gateway token lives, and
  how the API, the gateway and the two web applications are deployed.
- [02_AUTH_SYSTEM_DOCUMENTATION_EN.md](02_AUTH_SYSTEM_DOCUMENTATION_EN.md) — what the platform does, for a
  reader deciding whether to adopt it.
- [SDK_PUBLISHING_GUIDE.md](SDK_PUBLISHING_GUIDE.md) — packaging the SDK, if you decide to.

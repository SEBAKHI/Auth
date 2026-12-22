using Auth.Application.Configuration;
using Auth.Domain.Constants;

namespace Auth.Application.SystemSettings;

/// <summary>
/// The single source of truth for which appsettings sections and fields the
/// console can see and edit. The write path accepts ONLY paths defined here
/// as editable (whitelist), and the database configuration provider loads
/// ONLY keys defined here — anything else in storage is ignored.
/// <para>
/// RestartRequired mirrors how Program.cs actually consumes each value: a
/// field is hot only when every consumer re-reads it per request/operation
/// (IOptionsSnapshot / IOptionsMonitor / live IConfiguration reads).
/// </para>
/// </summary>
public static class SystemSettingsRegistry
{
    // Declared before Sections: static initializers run in declaration
    // order, so referencing this from the Sections initializer would
    // otherwise read null.
    private static readonly string[] LogLevels =
        ["Verbose", "Debug", "Information", "Warning", "Error", "Fatal"];

    /// <summary>
    /// All sections, in the order the console presents them.
    /// </summary>
    public static IReadOnlyList<SettingSectionDefinition> Sections { get; } =
    [
        new SettingSectionDefinition(
            Key: "Jwt",
            ConfigRoot: "Jwt",
            Group: SettingGroups.Security,
            Editable: true,
            Fields:
            [
                // Issuer/Audience/ClockSkew are baked into the JWT bearer
                // TokenValidationParameters at startup. KeyId is not a setting since
                // the signing keyring (S12): every key is named by its thumbprint, and
                // Jwt:KeyId stays only as the name of the key a deployment never rotated,
                // read from the settings file or the environment until the first keyring
                // change saves it.
                new SettingFieldDefinition("Issuer", SettingKind.String, RestartRequired: true),
                new SettingFieldDefinition("Audience", SettingKind.String, RestartRequired: true),
                // Both bounds are the ones JwtSettings clamps to where it is read, and the
                // revocation horizon is built on the two maxima (X04): never a literal here.
                new SettingFieldDefinition(
                    "AccessTokenLifetimeMinutes",
                    SettingKind.Int,
                    Min: Configuration.JwtSettings.MinAccessTokenLifetimeMinutes,
                    Max: Configuration.JwtSettings.MaxAccessTokenLifetimeMinutes,
                    DefaultValue: 15),
                new SettingFieldDefinition("RefreshTokenLifetimeDays", SettingKind.Int, Min: 1, Max: 365, DefaultValue: 7),
                new SettingFieldDefinition("RotateRefreshTokens", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition(
                    "ClockSkewSeconds",
                    SettingKind.Int,
                    RestartRequired: true,
                    Min: Configuration.JwtSettings.MinClockSkewSeconds,
                    Max: Configuration.JwtSettings.MaxClockSkewSeconds,
                    DefaultValue: 60),
                // Read per request through IOptionsSnapshot. Only ever applies to a
                // refresh presented from the first-party cookie, never to a body.
                new SettingFieldDefinition("RefreshReplayGraceSeconds", SettingKind.Int, Min: 15, Max: 120, DefaultValue: 30),
                // Read per request through IOptionsSnapshot. Only ever applies to an
                // application's refresh at the token endpoint that names that same
                // application with client_id. 0 turns it off.
                new SettingFieldDefinition(
                    "ApplicationRefreshReplayGraceSeconds",
                    SettingKind.Int,
                    Min: 0,
                    Max: Configuration.JwtSettings.MaxApplicationRefreshReplayGraceSeconds,
                    DefaultValue: 30),
                new SettingFieldDefinition("PrivateKeyPath", SettingKind.String, Sensitive: true),
                new SettingFieldDefinition("PrivateKeyPem", SettingKind.String, Sensitive: true),
                new SettingFieldDefinition("PrivateKeyEncrypted", SettingKind.String, Sensitive: true)
            ]),

        new SettingSectionDefinition(
            Key: "Password",
            ConfigRoot: "Password",
            Group: SettingGroups.Security,
            Editable: true,
            Fields:
            [
                // Min is the ABSOLUTE FLOOR the whole password stack accepts,
                // not the recommendation: nothing between the sign-up form and
                // PasswordValidator carries a length rule of its own, so an
                // operator who sets 6 really gets 6. DefaultValue is the
                // recommended policy (OWASP/NIST 8) and mirrors both the
                // settings-class default and the shipped appsettings value, so
                // the console's "default" and a reset both land on the same
                // number. Before this, Min 8 forbade the default of 6 the
                // console displayed — a range that excluded its own default.
                // Max is pinned to the input ceiling every password field enforces,
                // so an operator can never require a minimum no password may reach.
                new SettingFieldDefinition("MinimumLength", SettingKind.Int, Min: 6, Max: PasswordLimits.MaxLength, DefaultValue: 8),
                new SettingFieldDefinition("RequireUppercase", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("RequireLowercase", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("RequireDigit", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("RequireSpecialCharacter", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("HistoryCount", SettingKind.Int, Min: 0, Max: 24, DefaultValue: 3),
                // ExpirationDays is deliberately absent: no login path evaluates
                // password age and nothing ever writes Users.PasswordExpiresUtc, so
                // offering it here promised a rotation policy that never ran.
                new SettingFieldDefinition("MaxFailedAttempts", SettingKind.Int, Min: 1, Max: 100, DefaultValue: 5),
                new SettingFieldDefinition("LockoutDurationMinutes", SettingKind.Int, Min: 1, Max: 1440, DefaultValue: 15),
                // The consecutive-failure limit (X12): Max 100 is NIST SP 800-63B-4
                // §3.2.2's ceiling and Min 10 the floor PasswordSettingsNormalizer
                // clamps to; there is no "off". Legacy is the hot rollback for the
                // first sixteen days after the deploy and leaves with SUNSET(X12).
                new SettingFieldDefinition("ConsecutiveFailureLimit", SettingKind.Int, Min: 10, Max: 100, DefaultValue: 100),
                new SettingFieldDefinition("ConsecutiveFailureMode", SettingKind.Enum, AllowedValues: ["Enforce", "Legacy"], DefaultValue: "Enforce"),
                // Argon2 parameters feed the singleton hasher built at
                // startup. Minimums are the OWASP Argon2id floor (m=19 MiB,
                // t=2, p=1); old hashes still verify after a change because
                // parameters are encoded in each stored hash.
                new SettingFieldDefinition("Argon2MemorySize", SettingKind.Int, RestartRequired: true, Min: 19456, Max: 1048576, DefaultValue: 19456),
                new SettingFieldDefinition("Argon2Iterations", SettingKind.Int, RestartRequired: true, Min: 2, Max: 10, DefaultValue: 2),
                new SettingFieldDefinition("Argon2Parallelism", SettingKind.Int, RestartRequired: true, Min: 1, Max: 16, DefaultValue: 1),
                new SettingFieldDefinition("SaltSize", SettingKind.Int, ReadOnly: true, DefaultValue: 16),
                new SettingFieldDefinition("HashSize", SettingKind.Int, ReadOnly: true, DefaultValue: 32),
                // Startup provisioning decides whether pepper key material
                // must exist, so the toggle is restart-bound.
                new SettingFieldDefinition("Pepper:Enabled", SettingKind.Bool, RestartRequired: true, DefaultValue: false),
                // Every breach field is hot: the HIBP client is always
                // registered, the evaluator reads Enabled, Mode, FailOpen and
                // RejectThreshold per request, and the checker reads TimeoutMs
                // per call under a deadline of its own.
                new SettingFieldDefinition("BreachedPasswordCheck:Enabled", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("BreachedPasswordCheck:Mode", SettingKind.Enum, AllowedValues: ["Enforce", "Warn"], DefaultValue: "Enforce"),
                new SettingFieldDefinition("BreachedPasswordCheck:FailOpen", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("BreachedPasswordCheck:RejectThreshold", SettingKind.Int, Min: Configuration.BreachedPasswordCheckSettings.MinRejectThreshold, Max: Configuration.BreachedPasswordCheckSettings.MaxRejectThreshold, DefaultValue: 1),
                new SettingFieldDefinition("BreachedPasswordCheck:TimeoutMs", SettingKind.Int, Min: Configuration.BreachedPasswordCheckSettings.MinTimeoutMs, Max: Configuration.BreachedPasswordCheckSettings.MaxTimeoutMs, DefaultValue: 2000)
            ]),

        new SettingSectionDefinition(
            Key: "Session",
            ConfigRoot: "Session",
            Group: SettingGroups.Security,
            Editable: true,
            // Only the four fields the code actually consumes. LifetimeHours,
            // ExtendOnActivity, ExtensionHours and IdleTimeoutMinutes are still
            // absent for the usual reason: nothing reads them, and a session's
            // real lifetime comes from Jwt:RefreshTokenLifetimeDays.
            //
            // MaxConcurrentSessions counts a user's live sessions across every
            // application, and defaults to 0 (unlimited) because that is what
            // the major providers ship — a cap is a control an operator turns
            // on, not a baseline. TerminateOldestOnMax picks what reaching it
            // does: end the least recently used sessions, or refuse the new
            // sign-in. Both are read per sign-in through IOptionsSnapshot, so
            // neither needs a restart. Max 100 is a sanity ceiling, not a
            // policy: past that a limit is not limiting anything.
            Fields:
            [
                new SettingFieldDefinition("MaxConcurrentSessions", SettingKind.Int, Min: 0, Max: 100, DefaultValue: 0),
                new SettingFieldDefinition("TerminateOldestOnMax", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("TerminateSessionsOnPasswordChange", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("TerminateSessionsOnPasswordReset", SettingKind.Bool, DefaultValue: true)
            ]),

        new SettingSectionDefinition(
            Key: "TwoFactor",
            ConfigRoot: "TwoFactor",
            Group: SettingGroups.Security,
            Editable: true,
            // An authenticator-app code is accepted once and an account binding its
            // first factor proves its mailbox while Email:Enabled is on; neither has
            // a setting here, so no saved value can turn either off. A stored
            // override that still names one of their old keys is never loaded.
            // ReauthenticationMaxAgeMinutes is how recent a sign-in must be before
            // a session may set up, switch on or switch off two-factor, and before an
            // administrator may delete an account, give authority over the platform or
            // save this section and the e-mail one. Read per
            // request through IOptionsMonitor by ReauthenticationGuard; there is no
            // value that turns the check off.
            // EnforceForPlatformAdmins withholds platform permissions and roles from a
            // platform administrator's token until the session proves a second
            // factor. Read at every sign-in and refresh through IOptionsMonitor by
            // PlatformMfaPolicy; off by default, switched on once every administrator
            // has a factor; a later commit removes it and keeps enforcement on.
            // EmailCodeLifetimeMinutes is how long a code emailed as the second factor
            // is accepted after each send (S24). Read per send through
            // IOptionsSnapshot by EmailCodeSender; 5–10, so a code never outlives the
            // keyring's bound for its purpose.
            Fields:
            [
                new SettingFieldDefinition(
                    "ReauthenticationMaxAgeMinutes",
                    SettingKind.Int,
                    Min: Configuration.TwoFactorSettings.MinReauthenticationMaxAgeMinutes,
                    Max: Configuration.TwoFactorSettings.MaxReauthenticationMaxAgeMinutes,
                    DefaultValue: 15),
                new SettingFieldDefinition("EnforceForPlatformAdmins", SettingKind.Bool, DefaultValue: false),
                new SettingFieldDefinition(
                    "EmailCodeLifetimeMinutes",
                    SettingKind.Int,
                    Min: Configuration.TwoFactorSettings.MinEmailCodeLifetimeMinutes,
                    Max: Configuration.TwoFactorSettings.MaxEmailCodeLifetimeMinutes,
                    DefaultValue: 10)
            ]),

        new SettingSectionDefinition(
            // Literals, as in every section: the console's seam test (sections.test.ts)
            // reads this file for the keys it must label.
            Key: "Passkeys",
            ConfigRoot: "Passkeys",
            Group: SettingGroups.Security,
            Editable: true,
            // Passkeys (S20, PK2, PK19), off by default and with no RP ID by default: a
            // deployment that sets neither behaves as before passkeys. Enabled is read per
            // request through IOptionsMonitor (PasskeyFeature): off, every passkey route
            // answers 404 and no rule leans on a passkey. RpId is read once, at start-up
            // (PasskeyRpIdAtStartup, after this database layer joins), so it needs a restart.
            // Both are guarded where they are saved (SystemSettingsValueValidator, PK2; and
            // PasskeyRpIdChange, PK3): an RP ID must be a host name that covers every
            // first-party origin, and none may replace the one live passkeys are bound to.
            // CodeSignInProofMinutes (OI-280 PR B, D-S20-21) is how long a sign-in by code
            // counts as the mailbox proof when the session adds a passkey; read per request
            // through IOptionsMonitor by PasskeyRegistrationGate and brought inside 1–15.
            Fields:
            [
                new SettingFieldDefinition("Enabled", SettingKind.Bool, DefaultValue: false),
                new SettingFieldDefinition("RpId", SettingKind.String, RestartRequired: true, DefaultValue: ""),
                new SettingFieldDefinition(
                    "CodeSignInProofMinutes",
                    SettingKind.Int,
                    Min: Configuration.PasskeySettings.MinCodeSignInProofMinutes,
                    Max: Configuration.PasskeySettings.MaxCodeSignInProofMinutes,
                    DefaultValue: 5)
            ]),

        new SettingSectionDefinition(
            Key: "Gateway",
            ConfigRoot: "Gateway",
            Group: SettingGroups.Security,
            Editable: true,
            Fields:
            [
                new SettingFieldDefinition("ValidationEnabled", SettingKind.Bool, DefaultValue: true),
                // The list the options fall back to when configuration gives none (OI-332 PR 2), held in one place.
                new SettingFieldDefinition(
                    "ExemptPaths",
                    SettingKind.StringArray,
                    DefaultValue: GatewaySettings.DefaultExemptPaths.ToArray()),
                // The gateway process hardcodes the header name on its side;
                // changing it here alone would lock the API away.
                new SettingFieldDefinition("TokenHeaderName", SettingKind.String, ReadOnly: true, DefaultValue: "X-Gateway-Token"),
                new SettingFieldDefinition("ExpectedToken", SettingKind.String, Sensitive: true),
                // OI-332: shown, never saved or loaded from the database, and read once at startup.
                // Legacy believes a forgeable address; SUNSET(S15) removes it.
                new SettingFieldDefinition(
                    "ForwardedForTrust",
                    SettingKind.Enum,
                    RestartRequired: true,
                    ReadOnly: true,
                    AllowedValues: Enum.GetNames<ForwardedForTrust>(),
                    DefaultValue: nameof(ForwardedForTrust.GatewayProof))
            ]),

        new SettingSectionDefinition(
            Key: "Cors",
            ConfigRoot: "Cors",
            Group: SettingGroups.Access,
            Editable: true,
            Fields:
            [
                // Hot through DynamicCorsPolicyProvider (the policy is
                // rebuilt when the settings version changes).
                new SettingFieldDefinition("AllowedOrigins", SettingKind.StringArray),
                new SettingFieldDefinition("AllowCredentials", SettingKind.Bool)
            ]),

        new SettingSectionDefinition(
            Key: "RateLimiting",
            ConfigRoot: "RateLimiting",
            Group: SettingGroups.Access,
            Editable: true,
            // Hot via version-stamped partitions: existing per-IP windows
            // keep their old limits until they idle out; new partitions pick
            // up the saved values immediately. Defaults mirror the fallbacks
            // Program.cs passes to GetValue (no options class exists).
            // Only the limits an endpoint group is actually attached to appear
            // here. PermitLimit/WindowSeconds/QueueLimit are deliberately absent:
            // they fed a "fixed" policy no endpoint ever used, so the console was
            // offering three throttles that throttled nothing.
            Fields:
            [
                new SettingFieldDefinition("LoginPermitLimit", SettingKind.Int, Min: 1, Max: 10000, DefaultValue: 20),
                new SettingFieldDefinition("LoginWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // The OAuth token and revocation endpoints, on a budget of their
                // own (OI-171). A server-side application renews every one of
                // its users' tokens from one address, and nothing at these
                // endpoints can be guessed, so they do not belong in the sign-in
                // bucket above. 300 serves about 4,500 people signed in through
                // one server with 15-minute access tokens (people / access-token
                // minutes, plus sign-ins); the console hint carries the formula.
                new SettingFieldDefinition("TokenPermitLimit", SettingKind.Int, Min: 1, Max: 100000, DefaultValue: 300),
                new SettingFieldDefinition("TokenWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // Per application, once its client assertion verifies (OI-178):
                // the budget of one server-side application or machine client,
                // whatever its address. Only the key holder spends it, so a high
                // number costs no protection. 3000 serves about 20,000 people
                // signed in through one server with 15-minute access tokens
                // (people / access-token minutes x 1.5, plus sign-ins); the
                // console hint carries the formula. The token pair above still
                // counts everything else, and bounds the assertions from one
                // address that do not verify.
                new SettingFieldDefinition("TokenApplicationPermitLimit", SettingKind.Int, Min: 1, Max: 100000, DefaultValue: 3000),
                new SettingFieldDefinition("TokenApplicationWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // Registration has its own budget because it is the one endpoint
                // in the login family whose demand is an event rather than a
                // habit: a launch or a campaign asks for thousands of accounts in
                // an hour, and without a separate limit the only way to serve
                // that is to widen the bucket that also holds sign-in, token
                // exchange and account recovery. The default matches the others
                // in shape (a permit count over a window in seconds) and nothing
                // else — 200 is a working default for a five-egress deployment,
                // not a universal one; the console hint carries the arithmetic.
                new SettingFieldDefinition("RegisterPermitLimit", SettingKind.Int, Min: 1, Max: 10000, DefaultValue: 200),
                new SettingFieldDefinition("RegisterWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // What a sign-in or sign-up page spends by rendering: the provider
                // list and the Google nonce. Two per page open, so sixty permits
                // is thirty openings a minute from one address. Sized against page
                // views rather than sign-in attempts, which is the whole reason it
                // is not the login pair above.
                new SettingFieldDefinition("SignInPagePermitLimit", SettingKind.Int, Min: 1, Max: 10000, DefaultValue: 60),
                new SettingFieldDefinition("SignInPageWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                new SettingFieldDefinition("PasswordResetPermitLimit", SettingKind.Int, Min: 1, Max: 10000, DefaultValue: 10),
                new SettingFieldDefinition("PasswordResetWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                new SettingFieldDefinition("ApiKeyValidatePermitLimit", SettingKind.Int, Min: 1, Max: 10000, DefaultValue: 60),
                new SettingFieldDefinition("ApiKeyValidateWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // Not a window: a ceiling on how many uploads may be DECODING at
                // once, process-wide. The upload path allocates width*height*4
                // bytes on the request thread for every in-flight decode, and a
                // per-IP request counter cannot see simultaneity — a hundred
                // uploads inside one minute are legal under the edge "api" policy
                // and nothing stopped all of them from decoding at the same
                // instant. Size it with ImageStorage:MaxMegapixels: permits x
                // megapixels x 4 MB is the memory the upload path may hold.
                new SettingFieldDefinition("ImageUploadConcurrencyLimit", SettingKind.Int, Min: 1, Max: 64, DefaultValue: 2),
                // The second and third requests of a verify-first sign-up — the
                // code check and the completion — on a budget of their own.
                // Only the start step produces a message, so widening the
                // register pair to cover all three would triple the mail one
                // address can cause, and leaving it alone would refuse a
                // sign-up at its second step. Default = twice the register
                // default: one check and one completion per start. Appended
                // last, not beside the register pair: other work edits this
                // section in parallel and the end is the one place that merges.
                new SettingFieldDefinition("RegistrationFollowupPermitLimit", SettingKind.Int, Min: 1, Max: 20000, DefaultValue: 400),
                new SettingFieldDefinition("RegistrationFollowupWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // Sending the code an account enters before it binds its first
                // second factor. Hygiene per signed-in person (OI-326: every endpoint
                // of the policy requires one), sized like the login pair: what
                // guards a mailbox from a flood is the per-account cap
                // (Email:MaxOtpRequestsPerWindow per Email:RateLimitWindowSeconds),
                // which no number of addresses gets around.
                new SettingFieldDefinition("TwoFactorEmailCodePermitLimit", SettingKind.Int, Min: 1, Max: 10000, DefaultValue: 20),
                new SettingFieldDefinition("TwoFactorEmailCodeWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // The application directory (OI-194), per application AND per address once its
                // access token validates and carries organizations.read (owner decision D-194-1):
                // an application's server reads its users' organizations from one address for all
                // of them. One board view is about three calls (organization, members,
                // invitations), so 300 is a hundred views a minute per application and address.
                // Keyed on the address too, a holder of such a token spends only their own
                // address's share, never another's. Appended last, as the pairs above were.
                new SettingFieldDefinition("AppReadApplicationPermitLimit", SettingKind.Int, Min: 1, Max: 100000, DefaultValue: 300),
                new SettingFieldDefinition("AppReadApplicationWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // The same endpoints, for a request whose token does not validate or lacks
                // organizations.read: per address, small, and never an application's budget.
                new SettingFieldDefinition("AppReadAddressPermitLimit", SettingKind.Int, Min: 1, Max: 10000, DefaultValue: 60),
                new SettingFieldDefinition("AppReadAddressWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // The sign-in page's question after the address (OI-280, D-S20-10): does this
                // address have a live passkey here? Per client address, on a budget of its own:
                // on the login pair every check would spend a sign-in attempt, and on the page
                // pair an answer about an account would be priced as page rendering. Twenty a
                // minute equals the login default, and it is what bounds how fast a stranger can
                // learn who holds a passkey. Appended last, as the pairs above were.
                new SettingFieldDefinition("PasskeyLookupPermitLimit", SettingKind.Int, Min: 1, Max: 10000, DefaultValue: 20),
                new SettingFieldDefinition("PasskeyLookupWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // The Google sign-in's code exchange (S02 PR D): how often one address can make
                // this process call Google's token endpoint. Its own pair, so a Google sign-in
                // spends one login permit (at external-login) and one of these, never two of the
                // login twenty. Appended last, as the pairs above were.
                new SettingFieldDefinition("ExternalCodePermitLimit", SettingKind.Int, Min: 1, Max: 10000, DefaultValue: 20),
                new SettingFieldDefinition("ExternalCodeWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // The bot check's per-address allowance (S13, BD6, "bot-fallback"): how many sign-ins,
                // code starts and reset requests one address may send while the check cannot run
                // (Cloudflare unreachable, keys not in place). A policy with no endpoint. At most half
                // the login default, so an outage never hands a robot more than the login policy.
                // Appended last, as the pairs above were.
                new SettingFieldDefinition("BotFallbackPermitLimit", SettingKind.Int, Min: 1, Max: 10, DefaultValue: 5),
                new SettingFieldDefinition("BotFallbackWindowSeconds", SettingKind.Int, Min: 60, Max: 3600, DefaultValue: 300)
            ]),

        new SettingSectionDefinition(
            Key: "GatewayRateLimiting",
            ConfigRoot: "GatewayRateLimiting",
            Group: SettingGroups.Access,
            Editable: true,
            // The API Gateway's OWN limiter, which runs at the edge before a
            // request ever reaches this process. A separate section from
            // RateLimiting above, not extra fields on it: these two throttles
            // live in two processes, and one storage row per section is what
            // makes "who owns this key" answerable.
            //
            // The gateway cannot read the database, so these values reach it
            // over the existing settings pull (GatewayRuntimeSettingsController
            // → GatewayRuntimeSettingsPoller). That makes them hot but not
            // instant: a save lands within one poll interval, and the gateway
            // stamps its partition keys with the settings version so a new
            // limit applies to fresh partitions rather than waiting for every
            // open window to idle out. The console copy says so; promising
            // "immediately" here would be the kind of half-truth this registry
            // exists to prevent.
            //
            // Defaults mirror the fallbacks API_Gateway/Program.cs passes to
            // GetValue and the values in its appsettings.json (no options class
            // exists on either side); GatewayRateLimitingParityTests guards the
            // three from drifting apart.
            Fields:
            [
                new SettingFieldDefinition("GlobalPermitLimit", SettingKind.Int, Min: 10, Max: 1000000, DefaultValue: 1000),
                new SettingFieldDefinition("GlobalWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // 0 is a real choice here, not an unset sentinel: it means
                // reject on arrival instead of holding the request in a queue.
                new SettingFieldDefinition("GlobalQueueLimit", SettingKind.Int, Min: 0, Max: 10000, DefaultValue: 100),
                new SettingFieldDefinition("AuthPermitLimit", SettingKind.Int, Min: 1, Max: 10000, DefaultValue: 20),
                new SettingFieldDefinition("AuthWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // The edge half of the token budget (OI-171): token-route and
                // revoke-route, carved out of the auth catch-all. It runs first,
                // so it decides the outcome: move it together with the API's
                // TokenPermitLimit and keep it at or above that one.
                new SettingFieldDefinition("TokenPermitLimit", SettingKind.Int, Min: 1, Max: 100000, DefaultValue: 300),
                new SettingFieldDefinition("TokenWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // The token requests that carry a client assertion, per address
                // (OI-178). The gateway cannot verify a signature, so it gives
                // these a ceiling of their own, outside the global limiter, high
                // enough for a server renewing every one of its people's tokens
                // from one address; the API then counts each verified one on its
                // application's budget and refuses the rest. Keep it at or above
                // the API's TokenApplicationPermitLimit times the server-side
                // applications behind one address.
                new SettingFieldDefinition("TokenAssertionPermitLimit", SettingKind.Int, Min: 1, Max: 100000, DefaultValue: 6000),
                new SettingFieldDefinition("TokenAssertionWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // The edge half of the registration split. Both halves have to
                // move together: the gateway policy runs first, so raising the
                // API's RegisterPermitLimit while this one stays at the auth
                // value changes nothing a client can observe — the request is
                // already refused a process earlier. Kept beside the auth pair
                // rather than appended, because the order here is the order the
                // console renders and the two belong side by side.
                new SettingFieldDefinition("RegisterPermitLimit", SettingKind.Int, Min: 1, Max: 10000, DefaultValue: 200),
                new SettingFieldDefinition("RegisterWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                new SettingFieldDefinition("ApiPermitLimit", SettingKind.Int, Min: 1, Max: 100000, DefaultValue: 100),
                new SettingFieldDefinition("ApiWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // 120, not the 10 this shipped with. Ten requests a minute was
                // stricter than the general api policy (100) for a route group
                // used by a handful of authenticated, permission-checked,
                // fully-audited accounts — and one console screen can spend
                // several requests, so an administrator hit the wall doing
                // ordinary work. Authorization and the audit log are what
                // defend /admin/**; a throttle sized for anonymous traffic
                // only defends it from its own operators.
                new SettingFieldDefinition("AdminPermitLimit", SettingKind.Int, Min: 1, Max: 100000, DefaultValue: 120),
                new SettingFieldDefinition("AdminWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // The edge half of the sign-up follow-up budget (the code check
                // and the completion), on its own gateway route. As with the
                // register pair, this one runs first and decides the outcome:
                // keep it at or above the API's, and at least twice the
                // register pair above. Appended last for the same reason as its
                // twin in the RateLimiting section.
                new SettingFieldDefinition("RegistrationFollowupPermitLimit", SettingKind.Int, Min: 1, Max: 20000, DefaultValue: 400),
                new SettingFieldDefinition("RegistrationFollowupWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // The edge half of the application directory's budget (OI-194), on app-route.
                // Per address: the gateway cannot validate a token, so one server's applications
                // share it. Keep it at or above the API's AppReadApplicationPermitLimit times
                // the applications behind one address (600 = two at the default of 300), and
                // under the global ceiling above, which still counts these requests.
                new SettingFieldDefinition("AppReadPermitLimit", SettingKind.Int, Min: 1, Max: 100000, DefaultValue: 600),
                new SettingFieldDefinition("AppReadWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60),
                // The edge half of the passkey lookup's budget (OI-280), on its own gateway
                // route. It runs first and decides the outcome: keep it at or above the API's
                // PasskeyLookupPermitLimit and move the two together. Appended last.
                new SettingFieldDefinition("PasskeyLookupPermitLimit", SettingKind.Int, Min: 1, Max: 10000, DefaultValue: 20),
                new SettingFieldDefinition("PasskeyLookupWindowSeconds", SettingKind.Int, Min: 1, Max: 3600, DefaultValue: 60)
            ]),

        new SettingSectionDefinition(
            Key: "ExternalAuth",
            ConfigRoot: "ExternalAuth",
            Group: SettingGroups.Access,
            Editable: true,
            Fields:
            [
                new SettingFieldDefinition("Google:Enabled", SettingKind.Bool, DefaultValue: false),
                new SettingFieldDefinition("Google:ClientId", SettingKind.String, DefaultValue: ""),
                // Secret-owned (SecretOwnedKeys): set on the console's Secrets page, shown
                // here as a link to it, like Apple's key below.
                new SettingFieldDefinition("Google:ClientSecret", SettingKind.String, Sensitive: true),
                new SettingFieldDefinition("Apple:Enabled", SettingKind.Bool, DefaultValue: false),
                new SettingFieldDefinition("Apple:ServicesId", SettingKind.String, DefaultValue: ""),
                new SettingFieldDefinition("Apple:TeamId", SettingKind.String, DefaultValue: ""),
                new SettingFieldDefinition("Apple:KeyId", SettingKind.String, DefaultValue: ""),
                new SettingFieldDefinition("Apple:PrivateKeyPem", SettingKind.String, Sensitive: true),
                // Read per sign-in through IOptionsMonitor, so none of the three
                // needs a restart.
                new SettingFieldDefinition("AvatarImport:Enabled", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("AvatarImport:TimeoutMs", SettingKind.Int, Min: 500, Max: 30000, DefaultValue: 3000),
                new SettingFieldDefinition("AvatarImport:MaxBytes", SettingKind.Int, Min: 65536, Max: 4194304, DefaultValue: 2097152)
                // No nonce field: the browser-bound nonce is always required (S10), and an
                // override a database still holds for the removed RequireNonce is ignored.
            ]),

        new SettingSectionDefinition(
            // S13: Cloudflare Turnstile on the anonymous sign-in surfaces. Every field is read
            // per request (IOptionsMonitor), so none needs a restart. No array.
            Key: "BotDefense",
            ConfigRoot: "BotDefense",
            Group: SettingGroups.Access,
            Editable: true,
            Fields:
            [
                new SettingFieldDefinition("Mode", SettingKind.Enum, AllowedValues: ["Off", "Monitor", "Enforce"], DefaultValue: "Off"),
                new SettingFieldDefinition("FailMode", SettingKind.Enum, AllowedValues: ["PerSurface", "Closed"], DefaultValue: "PerSurface"),
                // The widget's public key. In Production a testing sitekey is refused, and so is
                // an empty one while the secret is set (SystemSettingsValueValidator).
                new SettingFieldDefinition("SiteKey", SettingKind.String, DefaultValue: ""),
                new SettingFieldDefinition(
                    "SiteverifyTimeoutMs",
                    SettingKind.Int,
                    Min: Configuration.BotDefenseSettings.MinSiteverifyTimeoutMs,
                    Max: Configuration.BotDefenseSettings.MaxSiteverifyTimeoutMs,
                    DefaultValue: 2000),
                // Secret-owned (SecretOwnedKeys, by its exact name): set on the console's Secrets
                // page, shown here as a link to it, like Google's client secret.
                new SettingFieldDefinition("TurnstileSecret", SettingKind.String, Sensitive: true)
            ]),

        new SettingSectionDefinition(
            // Sits beside the DataRetention section below, which keeps the
            // audit and login-attempt records. That one answers how long a
            // RECORD is owed to the user; this one answers how long a dead
            // CREDENTIAL row is still worth keeping as evidence. Different
            // question, different config root, so a separate section.
            Key: "ExpiredDataCleanup",
            ConfigRoot: "DataRetention",
            Group: SettingGroups.Operations,
            Editable: true,
            // How long a row that already fell out of use is kept. Not a
            // validity question - every row these govern is dead already. The
            // question is how long it stays USEFUL, and the use is detection:
            // a revoked refresh token is the only artifact that turns a stolen
            // token into a caught theft, and a consumed authorization code is
            // the only proof a code was replayed. Sweep either too early and
            // the attack still happens, silently, with nothing left to see it
            // by. Minimums are ALSO enforced in DataRetentionSettings, because
            // the console is not the only way a value gets set and a zero here
            // would put the cutoff at now.
            //
            // RefreshTokenDays floors at 90 in code whatever is entered: the
            // dashboard reports revocations over a trailing window the console
            // allows up to 90 days, so anything shorter makes those figures
            // quietly wrong instead of visibly absent.
            Fields:
            [
                new SettingFieldDefinition("Enabled", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("WorkerPollMinutes", SettingKind.Int, Min: Configuration.DataRetentionSettings.MinWorkerPollMinutes, Max: Configuration.DataRetentionSettings.MaxWorkerPollMinutes, DefaultValue: 15),
                new SettingFieldDefinition("BatchSize", SettingKind.Int, Min: 100, Max: 4000, DefaultValue: 4000),
                new SettingFieldDefinition("MaxRowsPerTablePerRun", SettingKind.Int, Min: 1000, Max: 5000000, DefaultValue: 200000),
                new SettingFieldDefinition("AuthorizationCodeDays", SettingKind.Int, Min: 1, Max: 365, DefaultValue: 7),
                new SettingFieldDefinition("TwoFactorChallengeDays", SettingKind.Int, Min: 1, Max: 365, DefaultValue: 7),
                new SettingFieldDefinition("PasswordResetTokenDays", SettingKind.Int, Min: 1, Max: 365, DefaultValue: 7),
                new SettingFieldDefinition("EmailVerificationTokenDays", SettingKind.Int, Min: 1, Max: 365, DefaultValue: 7),
                new SettingFieldDefinition("IdpSessionDays", SettingKind.Int, Min: 1, Max: 365, DefaultValue: 30),
                new SettingFieldDefinition("RefreshTokenDays", SettingKind.Int, Min: 90, Max: 730, DefaultValue: 90),
                // Appended last on purpose: other work edits this section in
                // parallel, and a field at the end merges where one in the
                // middle conflicts.
                new SettingFieldDefinition("PendingRegistrationDays", SettingKind.Int, Min: 1, Max: 365, DefaultValue: 7)
            ]),
        new SettingSectionDefinition(
            Key: "Registration",
            ConfigRoot: "Registration",
            Group: SettingGroups.Access,
            Editable: true,
            Fields:
            [
                // Both handlers read these through IOptionsSnapshot, so a save
                // takes effect on the next request — the point of a kill switch.
                // Both default to true: that is what every deployment did before
                // the switches existed, and an upgrade must not silently shut a
                // door the operator still wants open.
                new SettingFieldDefinition("AllowSelfRegistration", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("AllowExternalProvisioning", SettingKind.Bool, DefaultValue: true),
                // The third door, and the one the console did not mention while
                // reporting the other two closed. Kept a separate switch because
                // an operator who shuts public sign-up has usually decided that
                // accounts arrive by invitation instead — folding the two
                // together would break the workflow the first choice implies.
                new SettingFieldDefinition("AllowInvitationRegistration", SettingKind.Bool, DefaultValue: true),
                // What a sign-up asks for (OI-215). Appended last, like every field
                // added after the section existed. Both default to true: a
                // deployment that changes nothing keeps today's sign-up. The
                // password switch is honoured only while Email:Enabled is on, and a
                // save that would leave it off with email off is refused from
                // either section (SystemSettingsValueValidator).
                new SettingFieldDefinition("PasswordAtSignUp", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("NameAtSignUp", SettingKind.Bool, DefaultValue: true)
            ]),

        // Beside Registration rather than inside it. That section answers who may
        // create an ACCOUNT; this one answers who may create AUTHORITY — an
        // organization's creator becomes its owner, and the seeded owner role
        // carries the org:* family, invitation included. One screen answering both
        // questions is how an operator ends up believing a door is shut.
        new SettingSectionDefinition(
            Key: "Organizations",
            ConfigRoot: "Organizations",
            Group: SettingGroups.Access,
            Editable: true,
            Fields:
            [
                // Read through IOptionsSnapshot, so a save applies on the next
                // request. Defaults closed: open, every signed-in user can make
                // themselves an owner and reach the invitation surface, so an
                // operator opens it deliberately. An application's own creation
                // step is not governed by it (D-46-1 (b)).
                new SettingFieldDefinition("AllowSelfServiceCreation", SettingKind.Bool, DefaultValue: false),
                // Also read through IOptionsSnapshot, by the console's create
                // path and by an application's organization-creation step, so a
                // save applies on the next request. One by default (owner
                // decision D-63-3); personal organizations never count.
                new SettingFieldDefinition("MaxSelfServiceOrganizationsPerUser", SettingKind.Int, Min: 0, Max: 100, DefaultValue: 1)
            ]),

        new SettingSectionDefinition(
            Key: "IdentityProvider",
            ConfigRoot: "IdentityProvider",
            Group: SettingGroups.Access,
            Editable: true,
            Fields:
            [
                new SettingFieldDefinition("AccountsBaseUrl", SettingKind.String, DefaultValue: ""),
                new SettingFieldDefinition("PublicBaseUrl", SettingKind.String, DefaultValue: ""),
                new SettingFieldDefinition("AuthorizationCodeLifetimeSeconds", SettingKind.Int, Min: 10, Max: 300, DefaultValue: 60),
                // Hot-capable technically, but renaming orphans every
                // existing IdP session cookie — surfaced as restart-level.
                new SettingFieldDefinition("IdpSessionCookieName", SettingKind.String, RestartRequired: true, DefaultValue: "auth_idp"),
                new SettingFieldDefinition("IdpSessionLifetimeDays", SettingKind.Int, Min: 1, Max: 90, DefaultValue: 7),
                // OI-154, hot through IOptionsSnapshot: a sign-in without "Stay
                // signed in" is a browser session. Its maximum is fixed when it is
                // created; its idle limit is read on every use, so a change
                // applies to existing sessions. 0 turns the idle limit off.
                new SettingFieldDefinition("IdpBrowserSessionLifetimeHours", SettingKind.Int, Min: 1, Max: 24, DefaultValue: 10),
                new SettingFieldDefinition("IdpBrowserSessionIdleMinutes", SettingKind.Int, Min: 0, Max: 1440, DefaultValue: 30),
                // OI-165, hot through IOptionsSnapshot: who decides whether a
                // sign-in outlives the browser. Read only when a session is
                // minted, so a change applies to new sign-ins only (D-165-1 (b)).
                new SettingFieldDefinition("StaySignedInMode", SettingKind.Enum, AllowedValues: ["PersonChooses", "AlwaysBrowserSession", "AlwaysStaySignedIn"], DefaultValue: "PersonChooses"),
                // Hot through IOptionsSnapshot. Empty by default, and the default
                // must stay empty: an origin listed here may spend the refresh
                // cookie and, once the list is filled, is the only kind of
                // browser origin allowed to sign in with a password.
                new SettingFieldDefinition("FirstPartySpaOrigins", SettingKind.StringArray, DefaultValue: Array.Empty<string>()),
                // On by default and inert while the list above is empty: no
                // origin matches, so the cookie applies the moment the operator
                // lists the apps, with no second switch to forget.
                new SettingFieldDefinition("SpaRefreshCookieEnabled", SettingKind.Bool, DefaultValue: true),
                // OI-145, hot through IOptionsSnapshot. On by default (D-145-1
                // (b)): the accounts pages carry a handle, not the authorize URL.
                // It only gates creating handles; issued ones always resume.
                new SettingFieldDefinition("AuthorizationRequestHandlesEnabled", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("AuthorizationRequestLifetimeMinutes", SettingKind.Int, Min: 5, Max: 1440, DefaultValue: 60),
                // OI-155, hot through IOptionsSnapshot. On by default (D-155-3
                // (a)): a sign-out in a browser ends every sign-in born there.
                // Turning it off is the rollback.
                new SettingFieldDefinition("SingleLogoutEnabled", SettingKind.Bool, DefaultValue: true),
                // OI-155 PR C (D-155-9), hot through IOptionsSnapshot. On by
                // default: an application's refresh is refused once the SSO
                // session it was born from is no longer live. Read on every
                // refresh; turning it off is the rollback.
                new SettingFieldDefinition("ApplicationSessionsEndWithSsoSession", SettingKind.Bool, DefaultValue: true),
                // OI-155 PR B2, hot through IOptionsMonitor: read at every send. On by
                // default: nothing is sent until an application registers its
                // back-channel logout address. Turning it off is the rollback.
                new SettingFieldDefinition("BackchannelLogoutEnabled", SettingKind.Bool, DefaultValue: true),
                // S23, hot through IOptionsSnapshot: what an application's two-step
                // requirement does. Monitor only logs who would be stopped. Enforce sends
                // the person back to sign in with their second step, or to set up an
                // authenticator first (the sign-in journey of S23 PR B), and applies only
                // to applications whose administrator ticked the requirement. Monitor
                // stays the default and the rollback.
                new SettingFieldDefinition("ApplicationMfaEnforcement", SettingKind.Enum, AllowedValues: ["Monitor", "Enforce"], DefaultValue: "Monitor")
            ]),

        new SettingSectionDefinition(
            Key: "Email",
            ConfigRoot: "Email",
            Group: SettingGroups.Communication,
            Editable: true,
            Fields:
            [
                // On by default (D-78-1): a deployment without SMTP fails
                // visibly instead of silently skipping the email code before a
                // first second factor and the security notifications.
                new SettingFieldDefinition("Enabled", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("SmtpHost", SettingKind.String, DefaultValue: "localhost"),
                new SettingFieldDefinition("SmtpPort", SettingKind.Int, Min: 1, Max: 65535, DefaultValue: 587),
                new SettingFieldDefinition("UseSsl", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("Username", SettingKind.String),
                new SettingFieldDefinition("Password", SettingKind.String, Sensitive: true),
                new SettingFieldDefinition("SenderEmail", SettingKind.String, DefaultValue: "noreply@example.com"),
                new SettingFieldDefinition("SenderName", SettingKind.String, DefaultValue: "Auth System"),
                new SettingFieldDefinition("FrontendBaseUrl", SettingKind.String, DefaultValue: ""),
                new SettingFieldDefinition("OtpExpirationMinutes", SettingKind.Int, Min: 1, Max: 60, DefaultValue: 15),
                new SettingFieldDefinition("ResetTokenExpirationMinutes", SettingKind.Int, Min: 5, Max: 1440, DefaultValue: 30),
                new SettingFieldDefinition("RateLimitWindowSeconds", SettingKind.Int, Min: 10, Max: 3600, DefaultValue: 60),
                new SettingFieldDefinition("MaxOtpRequestsPerWindow", SettingKind.Int, Min: 1, Max: 20, DefaultValue: 3),
                // D-110-2, appended last: the wrong codes an address may present in
                // 24 hours, whichever code and step they come through.
                new SettingFieldDefinition("MaxWrongCodesPerDay", SettingKind.Int, Min: 5, Max: 100, DefaultValue: 20)
            ]),

        new SettingSectionDefinition(
            Key: "Notifications",
            ConfigRoot: "Notifications",
            Group: SettingGroups.Communication,
            Editable: true,
            Fields:
            [
                new SettingFieldDefinition("UseOutbox", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("PollIntervalSeconds", SettingKind.Int, Min: 5, Max: 3600, DefaultValue: 30),
                new SettingFieldDefinition("BatchSize", SettingKind.Int, Min: 1, Max: 500, DefaultValue: 20),
                new SettingFieldDefinition("MaxAttempts", SettingKind.Int, Min: 1, Max: 20, DefaultValue: 5),
                new SettingFieldDefinition("StaleClaimMinutes", SettingKind.Int, Min: 1, Max: 120, DefaultValue: 5),
                new SettingFieldDefinition("NewDeviceAlertEnabled", SettingKind.Bool, DefaultValue: true),
                new SettingFieldDefinition("NewDeviceAlertMinIntervalMinutes", SettingKind.Int, Min: 0, Max: 10080, DefaultValue: 60)
            ]),

        new SettingSectionDefinition(
            Key: "GeoIp",
            ConfigRoot: "GeoIp",
            Group: SettingGroups.Security,
            Editable: true,
            Fields:
            [
                new SettingFieldDefinition("Enabled", SettingKind.Bool, RestartRequired: true, DefaultValue: false),
                // Both need a restart: the reader memory-maps the file once at
                // startup, so changing either at runtime would leave the loaded
                // database and the configured one describing different things.
                new SettingFieldDefinition("DatabasePath", SettingKind.String, RestartRequired: true, DefaultValue: "")
            ]),

        // S25: the comparison of each platform sign-in with the account's history. All
        // four are hot: read per sign-in and per refresh. The folder is read-only here,
        // as the image folder is: it describes the server's disk, and a path anyone with
        // this permission could change would make the server download and write files
        // wherever its process can. It is set in the settings file.
        new SettingSectionDefinition(
            Key: "Risk",
            ConfigRoot: "Risk",
            Group: SettingGroups.Security,
            Editable: true,
            Fields:
            [
                // What an unusual sign-in does. Monitor writes the log line only and leaves
                // every email as it was; Notify also emails the owner in place of the
                // new-device email, at most once an hour. Monitor stays the default and the
                // rollback; Notify only after the measurement's gate (ADR 0008).
                new SettingFieldDefinition("Mode", SettingKind.Enum, AllowedValues: ["Monitor", "Notify"], DefaultValue: "Monitor"),
                new SettingFieldDefinition("DataDirectory", SettingKind.String, ReadOnly: true, DefaultValue: ""),
                // Never above the sign-in history's retention: the save is refused, and the
                // value read is the smaller of the two in any case.
                new SettingFieldDefinition("BaselineDays", SettingKind.Int,
                    Min: RiskSettings.MinDays, Max: RiskSettings.MaxDays, DefaultValue: 90),
                new SettingFieldDefinition("DormancyDays", SettingKind.Int,
                    Min: RiskSettings.MinDays, Max: RiskSettings.MaxDays, DefaultValue: 90)
            ]),

        new SettingSectionDefinition(
            Key: "ImageStorage",
            ConfigRoot: "ImageStorage",
            Group: SettingGroups.Storage,
            Editable: true,
            Fields:
            [
                // Provider/PhysicalPath describe the server's disk layout;
                // RequestPath is baked into the static-files middleware.
                new SettingFieldDefinition("Provider", SettingKind.String, ReadOnly: true, DefaultValue: "filesystem"),
                new SettingFieldDefinition("PhysicalPath", SettingKind.String, ReadOnly: true, DefaultValue: "uploads/images"),
                new SettingFieldDefinition("PublicBaseUrl", SettingKind.String, DefaultValue: "/uploads/images"),
                // Stays editable — the PublicBaseUrl/RequestPath pairing rule
                // exists precisely so an operator can move the serving path —
                // but note the coupling: production reaches images through the
                // gateway, whose route table forwards /uploads/{**catch-all}
                // and whose ExemptPaths exempts /uploads/. Moving OUTSIDE that
                // prefix therefore needs a matching gateway route in the same
                // deployment; GatewayRouteCoverageTests fails when the two drift.
                new SettingFieldDefinition("RequestPath", SettingKind.String, RestartRequired: true, DefaultValue: "/uploads/images"),
                new SettingFieldDefinition("MaxSizeBytes", SettingKind.Int, Min: 1024, Max: 104857600, DefaultValue: 4194304),
                new SettingFieldDefinition("MaxMegapixels", SettingKind.Int, Min: 1, Max: 500, DefaultValue: 24),
                new SettingFieldDefinition("MaxEdgePx", SettingKind.Int, Min: 64, Max: 8192, DefaultValue: 1024),
                new SettingFieldDefinition("PanelMaxEdgePx", SettingKind.Int, Min: 64, Max: 8192, DefaultValue: 2048),
                new SettingFieldDefinition("WebpQuality", SettingKind.Int, Min: 1, Max: 100, DefaultValue: 90),
                new SettingFieldDefinition(
                    "AllowedContentTypes",
                    SettingKind.StringArray,
                    DefaultValue: new[] { "image/png", "image/jpeg", "image/webp", "image/gif" })
            ]),

        // The three sections below share the AccountDeletion config root but
        // are separate ADMIN concerns: the deletion pipeline, the retention /
        // privacy commitments, and a one-shot maintenance switch. Section.Key
        // is the console + storage identity; ConfigRoot is where the values
        // actually live, so grouping by meaning costs nothing at the binder.
        new SettingSectionDefinition(
            Key: "AccountDeletion",
            ConfigRoot: "AccountDeletion",
            Group: SettingGroups.Operations,
            Editable: true,
            Fields:
            [
                new SettingFieldDefinition("GraceDays", SettingKind.Int, Min: Configuration.AccountDeletionSettings.MinGraceDays, Max: Configuration.AccountDeletionSettings.MaxGraceDays, DefaultValue: 30),
                new SettingFieldDefinition("OtpExpirationMinutes", SettingKind.Int, Min: Configuration.AccountDeletionSettings.MinOtpExpirationMinutes, Max: Configuration.AccountDeletionSettings.MaxOtpExpirationMinutes, DefaultValue: 15),
                new SettingFieldDefinition("WorkerPollMinutes", SettingKind.Int, Min: Configuration.AccountDeletionSettings.MinWorkerPollMinutes, Max: Configuration.AccountDeletionSettings.MaxWorkerPollMinutes, DefaultValue: 15),
                new SettingFieldDefinition("WorkerBatchSize", SettingKind.Int, Min: Configuration.AccountDeletionSettings.MinWorkerBatchSize, Max: Configuration.AccountDeletionSettings.MaxWorkerBatchSize, DefaultValue: 25),
                // Floor of 2, not 1: at 1 the first transient failure — a brief
                // network blip while revoking an external token — permanently
                // dead-letters the deletion request into a state nothing retries
                // and no user can recover from. "Attempts" must mean at least
                // one retry, which is also what the field's own hint promises.
                new SettingFieldDefinition("MaxExecutionAttempts", SettingKind.Int, Min: Configuration.AccountDeletionSettings.MinMaxExecutionAttempts, Max: Configuration.AccountDeletionSettings.MaxMaxExecutionAttempts, DefaultValue: 5),
                new SettingFieldDefinition("IdentifierHmacKeyPlain", SettingKind.String, Sensitive: true)
            ]),

        new SettingSectionDefinition(
            Key: "DataRetention",
            ConfigRoot: "AccountDeletion",
            Group: SettingGroups.Operations,
            Editable: true,
            Fields:
            [
                new SettingFieldDefinition("PolicyVersion", SettingKind.String, DefaultValue: "2026.07"),
                // The bounds are the sweep's own (AccountDeletionSettings.Effective*):
                // a value written to a settings file never passes through here, so
                // the console bounds alone protected nothing outside the console.
                new SettingFieldDefinition("LoginAttemptRetentionDays", SettingKind.Int, Min: Configuration.AccountDeletionSettings.MinLoginAttemptRetentionDays, Max: Configuration.AccountDeletionSettings.MaxRetentionDays, DefaultValue: 365),
                new SettingFieldDefinition("OutboxRetentionDays", SettingKind.Int, Min: Configuration.AccountDeletionSettings.MinOutboxRetentionDays, Max: Configuration.AccountDeletionSettings.MaxRetentionDays, DefaultValue: 180),
                // Floor of 1095, not 30: the published privacy policy commits to
                // keeping the security record for at least three years, so the
                // console must not be able to shorten it below what users were
                // told. The Max is the ceiling the same policy owes them.
                new SettingFieldDefinition("AuditLogRetentionDays", SettingKind.Int, Min: Configuration.AccountDeletionSettings.MinAuditLogRetentionDays, Max: Configuration.AccountDeletionSettings.MaxRetentionDays, DefaultValue: 1095),
                // How long a destroyed e-mail stays blocked from re-registration.
                // The sweep raises whatever is set here to at least
                // AuditLogRetentionDays, so a shorter value cannot release an
                // address while records still keyed to it survive.
                new SettingFieldDefinition("IdentifierReservationDays", SettingKind.Int, Min: Configuration.AccountDeletionSettings.MinIdentifierReservationDays, Max: Configuration.AccountDeletionSettings.MaxRetentionDays, DefaultValue: 1095)
            ]),

        // The legal identity published in the privacy policy. A settings section
        // rather than a code constant because the values differ per deployment
        // and are quoted verbatim in a document that must name the controller.
        // ConfigRoot is its own, not AccountDeletion: every full key must belong
        // to exactly one section (SystemSettingsRegistryTests enforces it).
        new SettingSectionDefinition(
            Key: "DataController",
            ConfigRoot: "DataController",
            Group: SettingGroups.Operations,
            Editable: true,
            Fields:
            [
                new SettingFieldDefinition("LegalName", SettingKind.String, DefaultValue: ""),
                new SettingFieldDefinition("Address", SettingKind.String, DefaultValue: ""),
                new SettingFieldDefinition("PrivacyEmail", SettingKind.String, DefaultValue: ""),
                new SettingFieldDefinition("EmailProvider", SettingKind.String, DefaultValue: ""),
                new SettingFieldDefinition("HostingProvider", SettingKind.String, DefaultValue: ""),
                // Bare country name: the Turkish and French policy sentences
                // supply their own preposition and case suffix around it.
                new SettingFieldDefinition("HostingCountry", SettingKind.String, DefaultValue: ""),
                new SettingFieldDefinition("DpoContact", SettingKind.String, DefaultValue: ""),
                new SettingFieldDefinition("VerbisNo", SettingKind.String, DefaultValue: ""),
                new SettingFieldDefinition("KepAddress", SettingKind.String, DefaultValue: "")
            ]),

        new SettingSectionDefinition(
            Key: "Maintenance",
            ConfigRoot: "AccountDeletion",
            Group: SettingGroups.Operations,
            Editable: true,
            Fields:
            [
                // One-shot backfill evaluated by a hosted service at startup.
                new SettingFieldDefinition("RunEncryptionMigration", SettingKind.Bool, RestartRequired: true, DefaultValue: false)
            ]),

        new SettingSectionDefinition(
            Key: "HealthChecks",
            ConfigRoot: "HealthChecks",
            Group: SettingGroups.Operations,
            Editable: true,
            Fields:
            [
                new SettingFieldDefinition("ExposeErrorDetails", SettingKind.Bool, DefaultValue: false)
            ]),

        new SettingSectionDefinition(
            Key: "Serilog",
            ConfigRoot: "Serilog",
            Group: SettingGroups.Operations,
            Editable: true,
            // Levels are hot through LoggingLevelSwitchRegistry; sinks and
            // enrichers stay file-owned (they are built once at startup).
            Fields:
            [
                // Every switch — the default and all three overrides — is seeded
                // at Information (LoggingLevelSwitchRegistry), so an unset key
                // filters at Information rather than at "nothing". Stating that
                // keeps the console from showing a blank where a real level runs.
                new SettingFieldDefinition("MinimumLevel:Default", SettingKind.Enum, AllowedValues: LogLevels, DefaultValue: "Information"),
                new SettingFieldDefinition("MinimumLevel:Override:Microsoft", SettingKind.Enum, AllowedValues: LogLevels, DefaultValue: "Information"),
                new SettingFieldDefinition("MinimumLevel:Override:Microsoft.Hosting.Lifetime", SettingKind.Enum, AllowedValues: LogLevels, DefaultValue: "Information"),
                new SettingFieldDefinition("MinimumLevel:Override:System", SettingKind.Enum, AllowedValues: LogLevels, DefaultValue: "Information")
            ]),

        // Bootstrap sections: consumed before the database layer exists, so
        // they are read-only information cards in the console.
        new SettingSectionDefinition(
            Key: "DataProtection",
            ConfigRoot: "DataProtection",
            Group: SettingGroups.Infrastructure,
            Editable: false,
            Fields:
            [
                new SettingFieldDefinition("KeyPath", SettingKind.String, ReadOnly: true),
                new SettingFieldDefinition("Certificate:PfxPath", SettingKind.String, ReadOnly: true),
                new SettingFieldDefinition("Certificate:Thumbprint", SettingKind.String, ReadOnly: true),
                new SettingFieldDefinition("Certificate:PasswordEnvironmentVariable", SettingKind.String, ReadOnly: true)
            ]),

        new SettingSectionDefinition(
            Key: "SecretManagement",
            ConfigRoot: "SecretManagement",
            Group: SettingGroups.Infrastructure,
            Editable: false,
            Fields:
            [
                new SettingFieldDefinition("StorageMode", SettingKind.String, ReadOnly: true, DefaultValue: "PlainText"),
                new SettingFieldDefinition("SecretFilePath", SettingKind.String, ReadOnly: true),
                new SettingFieldDefinition("AutoGenerateKeys", SettingKind.Bool, ReadOnly: true, DefaultValue: true),
                new SettingFieldDefinition("EnableAdminApi", SettingKind.Bool, ReadOnly: true, DefaultValue: false)
                // RequiredPermission is deliberately absent: every SecretsController
                // endpoint carries [RequirePermission("secrets.manage")] as an
                // attribute, so the configuration key has no reader. Showing it as
                // "the permission that guards this API" was simply untrue — and
                // resolving authorization from a mutable string is not a fix worth
                // building.
            ]),

        new SettingSectionDefinition(
            Key: "ConnectionStrings",
            ConfigRoot: "ConnectionStrings",
            Group: SettingGroups.Infrastructure,
            Editable: false,
            // Credentials — never readable here; managed via files/secrets.
            Fields:
            [
                new SettingFieldDefinition("AuthDb", SettingKind.String, Sensitive: true)
            ])
    ];

    private static readonly Dictionary<string, SettingSectionDefinition> ByKey =
        Sections.ToDictionary(s => s.Key, StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Looks a section up by its key (case-insensitive).
    /// </summary>
    public static SettingSectionDefinition? TryGet(string sectionKey)
        => ByKey.GetValueOrDefault(sectionKey);

    /// <summary>
    /// The sections an administrator saves, or resets, only after a recent proof of who they are.
    /// Whoever holds a session left open could otherwise send every emailed code and link through a
    /// server of their own, or switch off the second factor, and widen this very window, which
    /// lives in the second of them.
    /// </summary>
    private static readonly HashSet<string> RecentSignInSections = new(StringComparer.OrdinalIgnoreCase)
    {
        "Email",
        "TwoFactor",
    };

    /// <summary>Whether changing the section asks for a recent proof (<see cref="RecentSignInSections"/>).</summary>
    public static bool NeedsRecentSignIn(string sectionKey) => RecentSignInSections.Contains(sectionKey);

    /// <summary>
    /// Finds the field a flattened override path addresses. Array fields
    /// match their exact path only — index expansion happens later, in the
    /// configuration provider.
    /// </summary>
    public static SettingFieldDefinition? TryGetField(SettingSectionDefinition section, string fieldPath)
        => section.Fields.FirstOrDefault(f => string.Equals(f.Path, fieldPath, StringComparison.OrdinalIgnoreCase));
}

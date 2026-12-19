using System.Threading.RateLimiting;
using API_Gateway;
using API_Gateway.Configuration;
using API_Gateway.Forwarding;
using API_Gateway.RateLimiting;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Auth_Localization.Extensions;
using Auth.Shared.Configuration;
using Auth.Shared.Diagnostics;
using Auth.Shared.Http;
using Auth.Shared.Http.ErrorContract;
using Auth.Shared.RateLimiting;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Serilog;
using Yarp.ReverseProxy.Model;

var builder = WebApplication.CreateBuilder(args);

// Machine-local overrides (including the PlainText-mode gateway token) live in
// appsettings.{Environment}.local.json, which is git-ignored; the committed environment file
// beside it carries only non-secret defaults. Must match the Auth API's layering.
builder.Configuration.AddEnvironmentLocalJsonFile(builder.Environment.EnvironmentName);

// Configure Serilog
Log.Logger = new LoggerConfiguration()
    .ReadFrom.Configuration(builder.Configuration)
    .Enrich.FromLogContext()
    .Enrich.WithProperty("Application", "API_Gateway")
    .CreateLogger();

builder.Host.UseSerilog();

// Every step from here to the host's build runs in StartupStep (OI-332 PR 2): a refusal is one Fatal
// line in this process's log, naming the step, never a bare 500.30 with an empty log.

// Configure Data Protection (used to decrypt the shared secrets file in Certificate/Dpapi modes).
// The storage mode must match the Auth API so both apps read the same gateway token.
// Defaults to %ProgramData%\AuthSystem\Keys (machine-wide so it matches the Auth API's ring);
// see AuthDataProtectionExtensions.ResolveKeyRingPath for why %LOCALAPPDATA% is unsafe under a
// service / IIS app-pool identity.
var dataProtectionPath = string.Empty;
var dpCertificateSettings = new DataProtectionCertificateSettings();
StartupStep.Run(
    "data protection settings",
    () =>
    {
        dataProtectionPath = AuthDataProtectionExtensions.ResolveKeyRingPath(
            builder.Configuration["DataProtection:KeyPath"]);
        dpCertificateSettings = builder.Configuration
            .GetSection(DataProtectionCertificateSettings.SectionName)
            .Get<DataProtectionCertificateSettings>() ?? new DataProtectionCertificateSettings();
    });

// Certificate is the shipped default so a real deployment matches the Auth API's default. The
// Development fallback to PlainText is the SAME rule the Auth API applies, which is what keeps
// the two in agreement in both cases: with a certificate both run Certificate, without one both
// run PlainText. Outside Development a missing certificate still fails fast in both apps.
var configuredStorageMode = default(SecretStorageMode);
var storageMode = default(SecretStorageMode);
StartupStep.Run(
    "storage mode resolution",
    () =>
    {
        configuredStorageMode = AuthDataProtectionExtensions.ParseStorageMode(
            builder.Configuration["SecretManagement:StorageMode"]);
        storageMode = AuthDataProtectionExtensions.ResolveStorageMode(
            builder.Configuration["SecretManagement:StorageMode"],
            builder.Environment.IsDevelopment(),
            dpCertificateSettings);
    });

if (storageMode != configuredStorageMode)
{
    Log.Warning(
        "SecretManagement:StorageMode is '{Configured}' but no DataProtection:Certificate is configured. " +
        "Falling back to {Effective} because this is the Development environment: the gateway token is read " +
        "from this app's own Gateway:Token setting instead of the shared encrypted secrets file. The Auth API " +
        "applies the same fallback, so the two still match. Non-Development environments fail to start instead.",
        configuredStorageMode, storageMode);
}

StartupStep.Run(
    "data protection key ring setup",
    () => builder.Services.AddDataProtection()
        .SetApplicationName("AuthSystem")
        .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionPath))
        .ConfigureKeyProtection(storageMode, dpCertificateSettings));

// The gateway token and the forwarding key are never plaintext in Production (OI-334): checked before
// the secrets file is layered below, since the file supplies the same keys decrypted.
StartupStep.Run(
    "production plaintext-secret check",
    () => GatewaySecretGuard.EnsureNoneInPlaintext(builder.Configuration, builder.Environment.IsProduction()));

// The framework's own forwarded-headers switch would make the address any caller writes this
// connection's address, which this process counts, forwards and proves to the Auth API (OI-332).
// See ForwardedHeadersGuard.
StartupStep.Run(
    "forwarded-headers switch check",
    () => ForwardedHeadersGuard.EnsureFrameworkForwardingIsOff(builder.Configuration));

// In PlainText mode the gateway token and the forwarding key come from this app's own appsettings
// (Gateway:Token, Gateway:ForwardingKey). In Certificate/Dpapi mode they are read from the shared
// encrypted secrets file.
if (storageMode != SecretStorageMode.PlainText)
{
    StartupStep.Run(
        "secrets file load",
        () =>
        {
            var tempServices = new ServiceCollection();
            tempServices.AddDataProtection()
                .SetApplicationName("AuthSystem")
                .PersistKeysToFileSystem(new DirectoryInfo(dataProtectionPath))
                .ConfigureKeyProtection(storageMode, dpCertificateSettings);

            using var tempProvider = tempServices.BuildServiceProvider();
            var dataProtectionProvider = tempProvider.GetRequiredService<IDataProtectionProvider>();

            // Add encrypted secrets to configuration (overrides appsettings.json values).
            // Name the same secrets file the Auth API uses. Empty or blank is the default location
            // (OI-334), which is per process identity: %LOCALAPPDATA% of THIS application pool, not
            // the API's, so two hosts meet on one file only through an explicit path to the API's.
            // The gateway keeps only its own token and forwarding key: the file also carries the API's
            // signing key and HMAC keyring, which this process never uses and must not hold.
            builder.Configuration.AddDpapiSecrets(
                dataProtectionProvider,
                builder.Configuration["SecretManagement:SecretFilePath"],
                DpapiSecretFilters.Gateway);
        });
}

// Gateway Configuration
var gatewayToken = builder.Configuration["Gateway:Token"];

// The proof of the client address this process forwards (OI-332); null without a key, and then
// no proof is sent. A key too short to keep a proof unguessable refuses the start, as in the Auth API.
ForwardedForProof? forwardedForProof = null;
StartupStep.Run(
    "forwarding-key check",
    () => forwardedForProof = ForwardedForProof.FromKey(builder.Configuration[ForwardedForProof.KeyConfigurationKey]));

// In production, the gateway token and the forwarding key must be configured (via the secrets file).
// Driven by the shared RequiredSecretsRegistry so this process and the Auth API
// declare their secrets in one place: the token the gateway stamps and the one
// the API expects are the same secret, and drift between them rejects every
// proxied request while both processes look healthy.
StartupStep.Run(
    "required-secrets check",
    () =>
    {
        var missingGatewaySecrets = RequiredSecretsRegistry.FindMissing(
            key => builder.Configuration[key], RequiredSecretsRegistry.Gateway);

        if (missingGatewaySecrets.Count > 0 && !builder.Environment.IsDevelopment())
        {
            throw new InvalidOperationException(
                $"Refusing to start: missing required secret(s) [{string.Join(", ", missingGatewaySecrets.Select(s => s.ConfigurationKey))}]. " +
                "Ensure this process reads the Auth API's encrypted secrets file, which holds them (the Auth API writes a " +
                "missing forwarding key at its next start: start it first). File read: " +
                SecretConfigurationExtensions.ResolveSecretFilePath(builder.Configuration["SecretManagement:SecretFilePath"]));
        }
    });

// The proxy or CDN this gateway believes about the client, if any (OI-332 PR 2, IP6): its own settings
// file alone, read once; without the section, none. See EdgeTrustSettings.
var edgeTrust = EdgeTrustSettings.Default;
StartupStep.Run(
    "edge trust",
    () => edgeTrust = EdgeTrustSettings.Read(builder.Configuration));
builder.Services.AddSingleton(edgeTrust);
if (edgeTrust.Mode == EdgeTrustMode.None)
{
    builder.Services.AddSingleton<ForwardedHeadersSeen>();
    builder.Services.AddHostedService<ForwardedHeadersSeenReporter>();
}
else
{
    // The belief, the count of the requests whose client it did not believe, and its five-minute line (R2-23).
    builder.Services.AddSingleton<EdgeClientResolver>();
    builder.Services.AddSingleton<EdgeProxyClientUnread>();
    builder.Services.AddHostedService<EdgeProxyClientUnreadReporter>();

    // The networks as parsed, so a mistake in one is seen at the start (review of #234).
    Log.Information(
        "Edge trust: the client is read from {ClientIpHeader} on a connection from {KnownNetworks} that carries {EdgeProofHeader} with the edge secret",
        edgeTrust.ClientIpHeaderName,
        string.Join(", ", edgeTrust.KnownNetworks),
        EdgeProof.HeaderName);
}

// YARP Reverse Proxy
builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"))
    // Every route's request transforms, in the order they run: the gateway token, the forwarded headers
    // set to what this process observed, the proof of the client address over that value (OI-332), and
    // the correlation id. In one method so the tests run them through YARP's own builder.
    .AddTransforms(builderContext => GatewayRequestTransforms.Add(builderContext, gatewayToken, forwardedForProof));

// The /48 buckets of every limiter below (OI-326, Q5); each names its own. Disposed when the
// host stops.
var rateLimitWideLayer = new RateLimitWideLayer();

// Rate Limiting
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Limits are read per request from GatewayRuntimeSettingsProvider, not once
    // from this process's configuration file: they are console-owned settings
    // that arrive over the settings pull, and a value frozen here would ignore
    // every save until the next deployment.
    //
    // Partition keys carry the settings version for the same reason the Auth
    // API's do — a partition caches its limiter on first hit, so without the
    // stamp a saved change would sit unapplied until every open window idled
    // out, and an administrator would reasonably conclude the setting is fake.
    static GatewayRateLimits Limits(HttpContext context) =>
        context.RequestServices.GetRequiredService<GatewayRuntimeSettingsProvider>().Current.RateLimits;

    static int SettingsVersion(HttpContext context) =>
        context.RequestServices.GetRequiredService<GatewayRuntimeSettingsProvider>().Current.Version;

    // RemoteIpAddress, deliberately — and NOT X-Forwarded-For, which is the
    // opposite of what Auth_API does a few files away.
    //
    // The asymmetry is the point. The API sits BEHIND this process, so its TCP
    // peer is always the gateway and it must read the forwarded header instead,
    // which it believes only with this process's proof (OI-332). This process is the EDGE in the hosting this
    // repository documents: IIS + ANCM in-process hosting (web.config
    // hostingModel="inprocess", which hands Kestrel the real client address with
    // no localhost hop), with no reverse proxy or CDN in front. Check yours: the
    // site is served by IIS directly (no nginx or ARR layer on the same machine);
    // one origin address, and no via/x-cache/cf-ray header on any response; and
    // the addresses the gateway logs are public client addresses, not 127.0.0.1
    // or ::1 or one internal address.
    //
    // So do NOT "fix" this by adding UseForwardedHeaders here. X-Forwarded-For
    // is client-supplied at the edge: trusting it would let any caller pick a
    // fresh rate-limit partition on every request and walk straight through
    // every limit below. That is strictly worse than the hazard it looks like
    // it is solving.
    //
    // If a CDN or another reverse proxy is put in front of this process, every
    // client collapses into one bucket: edge.forwarded-headers-seen says so
    // (OI-332 PR 2, E17). Handle it with EdgeTrust, TrustedProxies with that
    // hop's networks, which puts the client it names into RemoteIpAddress
    // before this runs; never with UseForwardedHeaders, which trusts any caller.
    //
    // Counted on the client's network, never the address as written (OI-326,
    // OI-149): an IPv4 client as it is, also when the socket states it in IPv6
    // form; an IPv6 client as its /64, because one machine holds a whole /64 and
    // could send each request from another of its addresses. Every bucket below
    // also counts the /48 of an IPv6 client (RateLimitWideLayer). A signed-in person counts on
    // their own buckets instead, where the API counts them (GatewayCaller, OI-326 PR C).
    static RateLimitAddress ClientId(HttpContext context) =>
        RateLimitAddress.From(context.Connection.RemoteIpAddress);

    // Asked only from the rejection handler, and only to name which allowance
    // refused. Guarded because it re-runs the partitioner — which resolves the
    // settings provider and reads the current limits — and a throw there would
    // turn a 429 into a 500. A request that was already refused must still be
    // told so; losing the label is the acceptable half of that trade.
    static bool GlobalBucketIsEmpty(PartitionedRateLimiter<HttpContext> limiter, HttpContext context)
    {
        try
        {
            return limiter.GetStatistics(context)?.CurrentAvailablePermits == 0;
        }
        catch
        {
            return false;
        }
    }

    var wide = rateLimitWideLayer;

    // Global rate limit.
    //
    // Held in a local as well as assigned, so the rejection handler below can ask
    // it whether it still has permits. That question is the only way this process
    // can name which allowance refused a request: two limiters can refuse — this
    // one and the route's own policy — and OnRejected is told neither.
    var globalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
        GatewayPartitions.Global(context, Limits(context), SettingsVersion(context), ClientId(context), wide));

    options.GlobalLimiter = globalLimiter;

    // Per-endpoint rate limits
    //
    // The buckets that may count a person (auth, token, api and admin, with the global one above) are
    // built in GatewayPartitions, whose builders the tests run as they are (review of #231, R2-7).
    options.AddPolicy("auth", context =>
        GatewayPartitions.Auth(context, Limits(context), SettingsVersion(context), ClientId(context), wide));

    // The token budget's six endpoints, each on a route of its own (GatewayPartitions.Token): the outer
    // half of the token budget; the Auth API holds the inner half under the same name, so the two limits
    // move together. A request carrying a client assertion counts in a per-address bucket of its own (OI-178).
    options.AddPolicy("token", context =>
        GatewayPartitions.Token(context, Limits(context), SettingsVersion(context), ClientId(context), wide));

    // POST /auth/registration/start only, via registration-start-route: the one
    // request of a sign-up that sends mail. The outer half of the registration
    // split; the Auth API holds the inner half under the same name.
    // Every request passes this limiter before the API's, so whichever of the two
    // is lower is the one a client actually meets — which is why the API's limit
    // cannot be raised alone and why the parity between the two files matters.
    options.AddPolicy("register", context =>
    {
        var limits = Limits(context);

        return RateLimitSubject.Address(ClientId(context)).FixedWindow(
            BrowserRequestBarrier.PartitionPrefix($"v{SettingsVersion(context)}:", context),
            wide,
            "register",
            () => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limits.RegisterPermitLimit,
                Window = TimeSpan.FromSeconds(limits.RegisterWindowSeconds),
                QueueLimit = 0
            });
    });

    // The code-check and completion steps of a verify-first sign-up, via
    // registration-route. The outer half of the follow-up split; the Auth API
    // holds the inner half under the same name. Separate from "register"
    // because only the start step sends a message: this bucket is quota hygiene
    // for two cheap requests per sign-up, not the mail budget, and it must sit
    // at or above twice the register limit or sign-ups fail at their second
    // step while the register counter still has room.
    options.AddPolicy("registration-followup", context =>
    {
        var limits = Limits(context);

        return RateLimitSubject.Address(ClientId(context)).FixedWindow(
            BrowserRequestBarrier.PartitionPrefix($"v{SettingsVersion(context)}:", context),
            wide,
            "registration-followup",
            () => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limits.RegistrationFollowupPermitLimit,
                Window = TimeSpan.FromSeconds(limits.RegistrationFollowupWindowSeconds),
                QueueLimit = 0
            });
    });

    // api (OI-326 PR C): a verified person on their own partition; anything else left to the global
    // bucket (Q4), as with auth (GatewayPartitions.Api).
    options.AddPolicy("api", context =>
        GatewayPartitions.Api(context, Limits(context), SettingsVersion(context), ClientId(context), wide));

    // The application directory (OI-194), via app-route: an application's server reading its
    // users' organizations with their own access tokens, from one address for all of them.
    // The outer half; the Auth API holds the inner half under the same name, counted per
    // application and per address once the token validates and carries organizations.read.
    // This process cannot validate a token, so this bucket is per address, shared by every
    // application behind it: keep it at or above the API's per-application limit times those
    // applications. Still under the global ceiling.
    options.AddPolicy("app-read", context =>
    {
        var limits = Limits(context);

        return RateLimitSubject.Address(ClientId(context)).FixedWindow(
            BrowserRequestBarrier.PartitionPrefix($"v{SettingsVersion(context)}:", context),
            wide,
            "app-read",
            () => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limits.AppReadPermitLimit,
                Window = TimeSpan.FromSeconds(limits.AppReadWindowSeconds),
                QueueLimit = 0
            });
    });

    // POST /auth/passkeys/lookup only, via passkey-lookup-route (OI-280): the sign-in
    // page's question after the address, whether it has a live passkey here. The outer
    // half; the Auth API holds the inner half under the same name. Not the auth policy,
    // where every check would spend one of the twenty sign-in attempts, and not api,
    // where an answer about an account would be priced as page rendering: this number
    // bounds how fast anyone can learn whether an address holds a passkey. Whichever of
    // the two limits is lower is the one a client meets, so they move together.
    options.AddPolicy("passkey-lookup", context =>
    {
        var limits = Limits(context);

        return RateLimitSubject.Address(ClientId(context)).FixedWindow(
            BrowserRequestBarrier.PartitionPrefix($"v{SettingsVersion(context)}:", context),
            wide,
            "passkey-lookup",
            () => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limits.PasskeyLookupPermitLimit,
                Window = TimeSpan.FromSeconds(limits.PasskeyLookupWindowSeconds),
                QueueLimit = 0
            });
    });

    // admin (OI-326 PR C): a verified person on their own partition; anything else on the network, as
    // before (GatewayPartitions.Admin).
    options.AddPolicy("admin", context =>
        GatewayPartitions.Admin(context, Limits(context), SettingsVersion(context), ClientId(context), wide));

    options.OnRejected = (context, _) =>
    {
        var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry)
            ? (int)Math.Ceiling(retry.TotalSeconds)
            : 60;

        // Name the allowance that ran out.
        //
        // Two limiters can refuse here and the handler is told neither: the
        // global bucket runs first, and the route's own policy runs after it.
        // The discriminator is the global bucket's remaining allowance, and it
        // works because of the order — a route-policy refusal can only happen
        // AFTER the global lease was granted, so an empty global bucket at this
        // point means the global bucket is what refused. Both empty at once
        // reports "global", which is true as well as first.
        //
        // A route that names no policy has only the global bucket to be refused
        // by, so a missing policy name is not a gap here the way it would be in
        // the API.
        RateLimitRejectionLog.Write(
            context.HttpContext.RequestServices
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger("API_Gateway.RateLimiting"),
            context.HttpContext,
            (GlobalBucketIsEmpty(globalLimiter, context.HttpContext)
                ? "global"
                : RateLimitRejectionLog.PolicyOf(context.HttpContext)
                    ?? context.HttpContext.GetEndpoint()?.Metadata
                        .GetMetadata<RouteModel>()?.Config.RateLimiterPolicy
                    ?? "global")
                // A partition the barrier counts apart says so (OI-326 B3): its refusal is not the network's.
                + (BrowserRequestBarrier.CountedApart(context.HttpContext) is { } apart ? ":" + apart : "")
                // A refusal by a /48 bucket says so: a neighbour's traffic may have spent it (OI-326).
                + (RateLimitWideLayer.Refused(context.Lease) ? "/48" : ""),
            // The network, as the API logs it: one string finds a client in both hosts' lines.
            ClientId(context.HttpContext).Network,
            retryAfter);

        // No body of its own (ADR 0001): the status-code pages write the problem with
        // Http.RateLimited, the same body the API writes when it refuses the same request.
        // The wait travels only in Retry-After, rounded up so a client never retries early.
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.HttpContext.Response.Headers.RetryAfter =
            retryAfter.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return ValueTask.CompletedTask;
    };
});

// Localization
builder.Services.AddAuthLocalization();

// Every error the edge itself produces is one problem+json shape (ADR 0001): the rate
// limiter's 429, YARP's empty 502/504, exceptions, and unmatched routes.
builder.Services.AddErrorContract();

// Health Checks
//   /health -> liveness  (tag "live") : is the gateway process up? No upstream call.
//   /ready  -> readiness (tag "ready"): can the gateway reach a READY Auth API (DB + signing key)?
// The readiness probe targets the Auth API's /ready endpoint. Resolve it DEFENSIVELY so a missing or
// invalid value (e.g. an unreplaced "{{AUTH_API_INTERNAL_URL}}" placeholder) can never crash startup
// with a UriFormatException (which surfaces as an opaque IIS HTTP 500.30):
//   1) an explicit, well-formed Services:AuthApi:ReadyUrl, else
//   2) derive it from a well-formed Services:AuthApi:BaseUrl, else
//   3) fall back to localhost (the readiness check then fails at runtime instead of stopping the app).
static bool TryAbsoluteHttpUri(string? value) =>
    Uri.TryCreate(value, UriKind.Absolute, out var uri)
    && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

var configuredReadyUrl = builder.Configuration["Services:AuthApi:ReadyUrl"];
var configuredBaseUrl = builder.Configuration["Services:AuthApi:BaseUrl"];

string authApiReadyUrl;
if (TryAbsoluteHttpUri(configuredReadyUrl))
{
    authApiReadyUrl = configuredReadyUrl!;
}
else if (TryAbsoluteHttpUri(configuredBaseUrl))
{
    authApiReadyUrl = configuredBaseUrl!.TrimEnd('/') + "/ready";
}
else
{
    authApiReadyUrl = "http://localhost:5100/ready";
    Log.Warning(
        "Services:AuthApi:ReadyUrl/BaseUrl are missing or not valid absolute http(s) URLs " +
        "(ReadyUrl='{ReadyUrl}', BaseUrl='{BaseUrl}'). Using {Fallback} for the readiness probe; " +
        "set Services:AuthApi:BaseUrl in appsettings.Production.json.",
        configuredReadyUrl, configuredBaseUrl, authApiReadyUrl);
}

builder.Services.AddHealthChecks()
    .AddCheck("self", () => HealthCheckResult.Healthy("API Gateway process is running."), tags: ["live"])
    // Bounded like the origin's own database probe: without a timeout this
    // check rode the HttpClient default of 100 seconds, so a slow origin parked
    // every gateway /ready caller for that long. Five seconds matches the
    // origin's probe timeout, and the origin now caches its answer anyway.
    .AddUrlGroup(new Uri(authApiReadyUrl), name: "auth-api", tags: ["ready"], timeout: TimeSpan.FromSeconds(5));

// System settings shared with the Auth API (CORS origins, health-error detail).
// This process has no database layer by design, so it pulls them from the API
// instead: see GatewayRuntimeSettingsPoller for why pull beats shared storage
// and push here. Until the first successful poll — and through any API outage —
// the values below are this process's own configuration file. The poller reads
// the clock to age the API's platform keys (OI-326 row 482).
builder.Services.AddHttpClient();
builder.Services.TryAddSingleton(TimeProvider.System);
builder.Services.AddSingleton<GatewayRuntimeSettingsProvider>();
builder.Services.AddHostedService<GatewayRuntimeSettingsPoller>();

// CORS: the policy is rebuilt from those live values rather than frozen here,
// so origins saved in the console apply to the gateway without a restart.
builder.Services.AddCors();
builder.Services.AddSingleton<ICorsPolicyProvider, DynamicCorsPolicyProvider>();

var app = builder.Build();
app.Lifetime.ApplicationStopped.Register(rateLimitWideLayer.Dispose);

// First, before anything reads the connection's address (OI-332 PR 2): under TrustedProxies the client
// a known proxy names replaces it; otherwise every request is counted for edge.forwarded-headers-seen.
if (edgeTrust.Mode == EdgeTrustMode.TrustedProxies)
{
    app.UseMiddleware<EdgeClientMiddleware>();
}
else
{
    app.UseMiddleware<ForwardedHeadersSeenMiddleware>();
}

// Request logging
app.UseSerilogRequestLogging(options =>
{
    options.EnrichDiagnosticContext = (diagnosticContext, httpContext) =>
    {
        diagnosticContext.Set("ClientIP", httpContext.Connection.RemoteIpAddress?.ToString());
        // The proxy a believed client came through (review of #234).
        if (httpContext.Features.Get<EdgePeer>() is { } edgePeer)
        {
            diagnosticContext.Set("EdgePeer", edgePeer.Address.ToString());
        }

        diagnosticContext.Set("UserAgent", httpContext.Request.Headers.UserAgent.ToString());

        if (httpContext.Request.Headers.TryGetValue("X-Correlation-ID", out var correlationId))
        {
            diagnosticContext.Set("CorrelationId", correlationId.ToString());
        }
    };
});

// Localization middleware
app.UseAuthLocalization();

// The error contract (ADR 0001): the exception handler, then the status-code pages that write
// a problem for every empty 4xx/5xx, ahead of the rate limiter and the proxy. A response the
// proxy relays from upstream has a body already and is left alone.
app.UseErrorContract();

// Security headers
app.UseMiddleware<SecurityHeadersMiddleware>();

app.UseHttpsRedirection();
app.UseCors();

// OI-326 B3: the API's barrier, by the same rule, at the edge. After CORS, so the refusal carries
// its headers and no preflight reaches it; before the limiter, so a refused request is counted in
// no bucket. Uploaded images and fonts, a navigation from another site, and a silent sign-in or a
// sign-out another site frames pass and are counted apart, in every bucket above.
app.UseBrowserRequestBarrier(new BrowserRequestBarrierOptions
{
    // The uploads route's path (appsettings.json: /uploads/{**catch-all}), whatever the route is named.
    IsStatic = context => context.Request.Path.StartsWithSegments("/uploads"),
    // The endpoints people are sent to from other sites, as paths: the API marks the same set
    // (NavigableFromOtherSitesAttribute), and a guard keeps the two equal.
    IsNavigableFromOtherSites = context => CrossSiteNavigationTargets.Contains(context.Request),
    // The client as the limiter's ClientId reads it: the socket's address, never a forwarded header.
    ClientNetwork = context => RateLimitAddress.From(context.Connection.RemoteIpAddress).Network,
    Refuse = BrowserRequestBarrier.RecordRefusal,
});

// OI-326 PR C: what the buckets count a request on, decided before the limiter because its
// partitioners are synchronous and verifying a token is not. A platform token verified as the API's
// Bearer scheme verifies it, on an endpoint the API counts per person, counts its holder; on the five
// endpoints of the rate-limit identity, a verified identity cookie counts its holder, and a visitor's
// account bar counts apart (OI-326 PR D); anything else counts the network. It reads the request and
// changes nothing. After the barrier, so a refused request costs no verification.
app.UseMiddleware<GatewayCallerMiddleware>();

// Immediately before the limiter (OI-178): marks a token request that carries a client
// assertion, on token-route only, so the limiter can count it apart. Reads a small form,
// buffered and rewound, so the request is forwarded as it arrived.
app.UseMiddleware<ClientAssertionPresenceMiddleware>(
    (Func<HttpContext, bool>)(context =>
        context.GetEndpoint()?.Metadata.GetMetadata<RouteModel>()?.Config.RouteId == "token-route"));
app.UseRateLimiter();

// Health endpoints (detailed JSON breakdown per check).
// Exception messages are included only in Development, or when HealthChecks:ExposeErrorDetails is
// explicitly enabled, because these endpoints are publicly reachable and could leak internal info.
// Reading the runtime settings and loading the proxy's routes can fail on a malformed value: each is a named
// step, so the failure is one Fatal line (review of #234), not an empty log.
GatewayRuntimeSettingsProvider gatewayRuntimeSettings = null!;
StartupStep.Run(
    "runtime settings",
    () => gatewayRuntimeSettings = app.Services.GetRequiredService<GatewayRuntimeSettingsProvider>());
var isDevelopment = app.Environment.IsDevelopment();

Task WriteHealthResponse(HttpContext httpContext, HealthReport report)
{
    // Read per request, not captured once: the console toggle must apply to the
    // gateway's own /health and /ready the same way it applies to the API's.
    var exposeHealthErrors = isDevelopment
        || gatewayRuntimeSettings.Current.HealthChecksExposeErrorDetails;

    httpContext.Response.ContentType = "application/json; charset=utf-8";
    return httpContext.Response.WriteAsync(HealthCheckJsonFormatter.Serialize(report, exposeHealthErrors));
}

app.MapHealthChecks("/health", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("live"),
    ResponseWriter = WriteHealthResponse
});
app.MapHealthChecks("/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResponseWriter = WriteHealthResponse
});

// Gateway info endpoint
app.MapGet("/", () => new
{
    name = "Auth System API Gateway",
    version = "1.0.0",
    status = "running"
}).ExcludeFromDescription();

// YARP reverse proxy
StartupStep.Run("reverse proxy routes", () =>
{
    app.MapReverseProxy();
});

try
{
    Log.Information("Starting API Gateway...");
    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "API Gateway terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}

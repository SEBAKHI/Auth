using Auth.Sdk.Authorization;
using Auth.Sdk.Handlers;
using Auth.Sdk.TokenManagement;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Auth.Sdk.Extensions;

/// <summary>
/// Extension methods for registering AuthSystem authentication in a consuming application.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>The machine token request's whole budget: one attempt, no retry.</summary>
    public static readonly TimeSpan MachineTokenRequestTimeout = TimeSpan.FromSeconds(15);

    /// <summary>
    /// A credential check's whole budget (SDK 2.0): the machine token, the request and the one
    /// renewal together, under one deadline. Past it the scheme answers 503 with
    /// <c>Retry-After</c> rather than hold the caller's request. Also each request's timeout on
    /// the check client.
    /// </summary>
    public static readonly TimeSpan CredentialCheckTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Adds AuthSystem authentication with the Bearer (JWT) scheme. Add the key schemes with
    /// <see cref="AddAuthSystemApiKey"/> and <see cref="AddAuthSystemWebhookKey"/> (SDK 2.0): they
    /// validate keys with this application's machine key, and refuse to register without it.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <param name="configure">Configuration action for AuthSystem options.</param>
    /// <returns>The authentication builder for further customization.</returns>
    public static AuthenticationBuilder AddAuthSystemAuthentication(
        this IServiceCollection services,
        Action<AuthSystemOptions> configure)
    {
        var options = new AuthSystemOptions();
        configure(options);

        // Every application's machine tokens share one audience (OI-128). An application that took
        // it as its own would accept them all as callers; refused here, before anything is served.
        if (string.Equals(
                options.Audience?.Trim().TrimEnd('/'),
                AuthSystemConstants.MachineTokenAudience,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"AuthSystemOptions.Audience is the machine token audience '{AuthSystemConstants.MachineTokenAudience}'. "
                + "Set it to this application's own client id.");
        }

        // A longer interval would let a key the AuthSystem withdrew in an emergency verify forged
        // tokens here for longer; a shorter one is no fresher than the AuthSystem's own cache.
        if (options.JwksRefreshInterval < AuthSystemOptions.MinJwksRefreshInterval
            || options.JwksRefreshInterval > AuthSystemOptions.MaxJwksRefreshInterval)
        {
            throw new InvalidOperationException(
                $"AuthSystemOptions.JwksRefreshInterval is {options.JwksRefreshInterval}. "
                + $"Set it between {AuthSystemOptions.MinJwksRefreshInterval} and {AuthSystemOptions.MaxJwksRefreshInterval}.");
        }

        services.Configure(configure);
        services.AddSingleton(new AuthSystemRegistration(options));

        // Register the AuthSystemClient. It owns its result caches (SDK 2.0): the host's
        // IMemoryCache is neither used nor registered here.
        services.AddSingleton<AuthSystemClient>();

        // Register permission-based authorization.
        //
        // Two handlers, because there are two genuinely different questions.
        // [RequirePermission] asks about application-wide authority and reads the
        // flat "permissions" claim. [RequireOrganizationPermission] asks whether
        // the caller holds it IN THE ORGANIZATION THIS REQUEST NAMES, and reads
        // the organization-tagged "org_perm" claims. Using the first where the
        // second belongs is how a permission granted inside one organization gets
        // spent on another's data.
        services.AddSingleton<IAuthorizationPolicyProvider, PermissionPolicyProvider>();
        services.AddScoped<IAuthorizationHandler, PermissionRequirementHandler>();
        services.AddScoped<IAuthorizationHandler, OrganizationPermissionRequirementHandler>();

        // The organization handler resolves the target organization from the
        // route, so it needs the request.
        services.AddHttpContextAccessor();

        // Register token management (auto-refresh interceptor). The forced-refresh guard lives as
        // long as the token store it guards: a handler instance is recycled with its HTTP client,
        // the stored token is not.
        services.AddSingleton<ITokenStore, InMemoryTokenStore>();
        services.AddSingleton<ForcedRefreshGuard>();
        services.AddTransient(sp => new TokenRefreshHandler(
            sp.GetRequiredService<ITokenStore>(),
            sp.GetRequiredService<IOptions<AuthSystemOptions>>(),
            sp.GetRequiredService<ILogger<TokenRefreshHandler>>(),
            sp.GetRequiredService<ForcedRefreshGuard>()));

        // Register named HTTP client for AuthSystem API calls.
        //
        // The SOLE place the gateway token is attached. AuthSystemClient used to
        // add it a second time when resolving the client, and because the
        // factory re-runs this delegate on every CreateClient the two adds
        // produced a two-value header the API could never match.
        //
        // Resolved from IOptions rather than the captured local so a consumer
        // that reconfigures AuthSystemOptions after registration is honoured,
        // and skipped entirely when no token is configured — an empty header is
        // not the same as no header to a validating gateway.
        services.AddHttpClient(AuthSystemConstants.HttpClientName, (sp, client) =>
        {
            var current = sp.GetRequiredService<IOptions<AuthSystemOptions>>().Value;

            client.BaseAddress = new Uri(current.BaseUrl);
            if (!string.IsNullOrWhiteSpace(current.GatewayToken))
            {
                client.DefaultRequestHeaders.Add(
                    AuthSystemConstants.GatewayTokenHeaderName,
                    current.GatewayToken);
            }
        })
        .AddHttpMessageHandler<TokenRefreshHandler>();

        // The machine client's own named client (OI-128): the same base address and gateway
        // token, and NO TokenRefreshHandler. That handler attaches the stored user token to every
        // request; the machine token request authenticates with its signed assertion alone, and a
        // user's bearer token must never ride along on it. The password sign-in goes out on it for
        // the same reason: a stored token whose session has ended would have it refused.
        services.AddHttpClient(AuthSystemConstants.MachineHttpClientName, (sp, client) =>
        {
            var current = sp.GetRequiredService<IOptions<AuthSystemOptions>>().Value;

            client.BaseAddress = new Uri(current.BaseUrl);
            client.Timeout = MachineTokenRequestTimeout;
            if (!string.IsNullOrWhiteSpace(current.GatewayToken))
            {
                client.DefaultRequestHeaders.Add(
                    AuthSystemConstants.GatewayTokenHeaderName,
                    current.GatewayToken);
            }
        })
        // A 307 or 308 would re-post the assertion, or the password, and the gateway token to wherever
        // it points; and a sign-in's cookies would ride along on every later request of this client.
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false });

        // The credential checks' own named client (SDK 2.0): the same base address and gateway
        // token, NO TokenRefreshHandler (a user's token must never reach these endpoints; each
        // request carries the machine token instead), no redirects, and a bounded wait. Exclude
        // it, like the machine client above, from any application-wide retry handler.
        services.AddHttpClient(AuthSystemConstants.MachineApiHttpClientName, (sp, client) =>
        {
            var current = sp.GetRequiredService<IOptions<AuthSystemOptions>>().Value;

            client.BaseAddress = new Uri(current.BaseUrl);
            client.Timeout = CredentialCheckTimeout;
            if (!string.IsNullOrWhiteSpace(current.GatewayToken))
            {
                client.DefaultRequestHeaders.Add(
                    AuthSystemConstants.GatewayTokenHeaderName,
                    current.GatewayToken);
            }
        })
        // A 307 or 308 would re-post the machine token and the presented key to wherever it points.
        .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false });

        // One provider per process, so its cached token and its single-flight gate are shared.
        // Registered whether or not the machine options are set: it reports a missing option
        // when it is first asked for a token, not at startup.
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<IMachineTokenProvider, MachineTokenProvider>();

        // Configure authentication; the key schemes are added by their own methods below.
        var authBuilder = services.AddAuthentication(authOptions =>
        {
            authOptions.DefaultAuthenticateScheme = AuthSystemConstants.BearerScheme;
            authOptions.DefaultChallengeScheme = AuthSystemConstants.BearerScheme;
        });

        // Scheme 1: JWT Bearer via JWKS from AuthSystem
        authBuilder.AddJwtBearer(AuthSystemConstants.BearerScheme, jwtOptions =>
        {
            jwtOptions.Authority = options.BaseUrl;
            jwtOptions.MetadataAddress = $"{options.BaseUrl.TrimEnd('/')}/.well-known/openid-configuration";
            // Plain HTTP only to this machine. A host that merely contains "localhost" in its name
            // (localhost.attacker.example) is anywhere on the internet, and a JWKS fetched from it in
            // clear could be swapped in transit for one that trusts the attacker's key.
            jwtOptions.RequireHttpsMetadata = !IsLoopback(options.BaseUrl);
            // How long a withdrawn key can keep verifying here (SDK 2.1): at most an hour.
            jwtOptions.AutomaticRefreshInterval = options.JwksRefreshInterval;

            jwtOptions.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidIssuer = options.Issuer,
                ValidateAudience = true,
                ValidAudience = options.Audience,
                ValidateLifetime = true,
                ValidateIssuerSigningKey = true,
                // Pin the signing algorithm to RS256 so a token cannot be
                // accepted under any other alg (defense-in-depth against
                // algorithm-substitution; the JWKS only ever carries RSA keys).
                ValidAlgorithms = ["RS256"],
                // An access token's type only (SDK 2.2): a logout token (typ logout+jwt) carries
                // this application's audience and the same signature, and is never a credential.
                ValidTypes = AuthSystemConstants.AccessTokenTypes,
                ClockSkew = TimeSpan.FromSeconds(30),
                RoleClaimType = "roles",
                NameClaimType = "sub"
            };
        });

        // After JwtBearer's own post-configuration, which builds the configuration manager. Defence
        // in depth: the library tries the last-known-good key set only when
        // TokenValidationParameters.ValidateWithLKG is true, which this SDK never sets. Should that
        // ever change, a token the fresh key set refuses must not be tried against the previous set,
        // the one that still holds a key withdrawn because it leaked. The bound itself is
        // AutomaticRefreshInterval, set above.
        services.PostConfigure<JwtBearerOptions>(AuthSystemConstants.BearerScheme, jwtOptions =>
        {
            if (jwtOptions.ConfigurationManager is BaseConfigurationManager manager)
            {
                manager.UseLastKnownGoodConfiguration = false;
            }
        });

        return authBuilder;
    }

    /// <summary>True when <paramref name="baseUrl"/> is an absolute address on this machine (localhost, 127.0.0.0/8, ::1).</summary>
    private static bool IsLoopback(string? baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri) && uri.IsLoopback;

    /// <summary>
    /// Adds the ApiKey scheme (the <c>X-Api-Key</c> header). The key is validated by the
    /// AuthSystem as this application, with its machine key, so the machine client must be
    /// configured: without it this throws now, at startup, not at the first request.
    /// </summary>
    /// <exception cref="InvalidOperationException">AddAuthSystemAuthentication was not called, or the machine client is not configured.</exception>
    public static AuthenticationBuilder AddAuthSystemApiKey(this AuthenticationBuilder builder)
    {
        EnsureMachineClient(builder.Services, AuthSystemConstants.ApiKeyScheme);
        return builder.AddScheme<ApiKeyAuthenticationOptions, ApiKeyAuthenticationHandler>(
            AuthSystemConstants.ApiKeyScheme, _ => { });
    }

    /// <summary>
    /// Adds the WebhookKey scheme (the <c>?whk=</c> query parameter). Like
    /// <see cref="AddAuthSystemApiKey"/>, it needs the machine client configured, and throws at
    /// startup without it.
    /// </summary>
    /// <exception cref="InvalidOperationException">AddAuthSystemAuthentication was not called, or the machine client is not configured.</exception>
    public static AuthenticationBuilder AddAuthSystemWebhookKey(this AuthenticationBuilder builder)
    {
        EnsureMachineClient(builder.Services, AuthSystemConstants.WebhookKeyScheme);
        return builder.AddScheme<WebhookKeyAuthenticationOptions, WebhookKeyAuthenticationHandler>(
            AuthSystemConstants.WebhookKeyScheme, _ => { });
    }

    private static void EnsureMachineClient(IServiceCollection services, string scheme)
    {
        var registration = services
            .LastOrDefault(descriptor => descriptor.ServiceType == typeof(AuthSystemRegistration))
            ?.ImplementationInstance as AuthSystemRegistration
            ?? throw new InvalidOperationException(
                $"Call AddAuthSystemAuthentication before adding the {scheme} scheme.");

        if (!registration.Options.IsMachineClientConfigured)
        {
            throw new InvalidOperationException(
                $"The {scheme} scheme validates keys as this application, with its machine key. Set "
                + "AuthSystemOptions.ClientId, MachineKeyId and MachinePrivateKeyPem (and BaseUrl and Issuer); "
                + "create the machine key on the application's page in the AuthSystem console.");
        }
    }

    /// <summary>The options AddAuthSystemAuthentication was called with, for the key schemes' startup check.</summary>
    private sealed class AuthSystemRegistration(AuthSystemOptions options)
    {
        public AuthSystemOptions Options { get; } = options;
    }
}

using Auth.Application.Configuration;
using Auth.Application.Interfaces;
using Auth.Infrastructure.Authentication;
using Auth_API.Common.Errors;
using Auth_API.Common.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Tokens;

namespace Auth_API.Common.Authentication;

/// <summary>
/// Registers the API's three bearer schemes from <see cref="AccessTokenValidation"/>, the
/// revocation endpoint's <see cref="IIssuedAccessTokenValidator"/> from the platform and userinfo
/// profiles, the readiness probe from the platform profile, and the rate-limit identity's verifier
/// (OI-326 PR D).
/// </summary>
/// <remarks>
/// The platform scheme is the default, so it is the only one <c>UseAuthentication</c> runs and
/// the only one a bare <c>[Authorize]</c> or <c>[RequirePermission]</c> uses. The userinfo and
/// machine schemes run only where an action names them. An application's token, or a machine
/// token, fails the default scheme on its audience, leaves the request anonymous, and so gets 401
/// everywhere except where its own scheme is named.
/// <para>
/// Machine tokens stay out of <see cref="IIssuedAccessTokenValidator"/>: they are not revocable one
/// by one. They live five minutes, and revoking the machine key stops new ones (OI-128).
/// </para>
/// </remarks>
public static class BearerSchemeRegistration
{
    public static AuthenticationBuilder AddAuthSystemBearerSchemes(
        this IServiceCollection services,
        JwtSettings settings,
        ISigningKeyMaterial signingKeys)
    {
        // The revocation endpoint's test of "a token this server signed": the same two profiles,
        // from the same arguments as the schemes below, so the two cannot drift apart.
        services.AddSingleton<IIssuedAccessTokenValidator>(new IssuedAccessTokenValidator(
            AccessTokenValidation.Platform(settings, signingKeys),
            AccessTokenValidation.UserInfo(settings, signingKeys)));

        // Introspection's test of "an access token issued to one application" (OI-128 PR B): the
        // userinfo scheme's profile, from the same arguments.
        services.AddSingleton<IApplicationAccessTokenValidator>(new ApplicationAccessTokenValidator(
            AccessTokenValidation.UserInfo(settings, signingKeys)));

        // The readiness probe (X03): a token signed with the current key must pass the platform
        // scheme's own parameters, from the same arguments.
        services.AddSingleton<ISigningKeyProbe>(new SigningKeyProbe(settings, signingKeys));

        // The rate-limit identity cookie (OI-326 PR D): the platform profile's issuer, keys, algorithm
        // and lifetime rules, from the same arguments, under its own audience and type.
        services.AddSingleton(new RateLimitIdentityVerifier(AccessTokenValidation.IdentityCookie(settings, signingKeys)));

        return services
            .AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options => Configure(options, AccessTokenValidation.Platform(settings, signingKeys)))
            .AddJwtBearer(
                AccessTokenValidation.UserInfoScheme,
                options => Configure(options, AccessTokenValidation.UserInfo(settings, signingKeys)))
            .AddJwtBearer(
                AccessTokenValidation.MachineScheme,
                options => Configure(options, AccessTokenValidation.Machine(settings, signingKeys)));
    }

    private static void Configure(JwtBearerOptions options, TokenValidationParameters parameters)
    {
        // Disable claim type mapping to preserve original JWT claim names
        options.MapInboundClaims = false;
        options.TokenValidationParameters = parameters;

        options.Events = new JwtBearerEvents
        {
            // No OnMessageReceived hook on purpose. Reading the token from a query string would
            // route it around JwtBlacklistValidationMiddleware, which keys on the Authorization
            // header and lets a request through untouched when that header is absent - so a
            // revoked, logged-out or locked-out token presented as ?access_token= would skip the
            // jti, sid and user-revocation checks alike. The comment this replaces cited WebSocket
            // support; there is no WebSocket, SignalR or hub anywhere in this solution, and the
            // uploads that are fetched by URL are served by UseStaticFiles with no authentication.
            OnAuthenticationFailed = context =>
            {
                if (context.Exception is SecurityTokenExpiredException)
                {
                    // Set, not appended: at userinfo both schemes read the same expired token.
                    context.Response.Headers["Token-Expired"] = "true";
                }
                return Task.CompletedTask;
            },
            // An expired token is answered with Http.TokenExpired (ADR 0001).
            OnChallenge = JwtChallengeReasons.Record
        };
    }
}

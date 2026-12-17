using API_Gateway.Configuration;
using Auth.Shared.Http;
using Auth.Shared.RateLimiting;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace API_Gateway.RateLimiting;

/// <summary>
/// What the gateway's buckets count a request on (OI-326 PR C), as the API counts it: the person a
/// verified platform token names, on an endpoint the API counts per person, or the person a verified
/// rate-limit identity cookie names, on its five endpoints (PR D); the client's network otherwise. Decided once per request by <see cref="GatewayCallerMiddleware"/>, before the limiter,
/// because the partitioners are synchronous and verifying a token is not.
/// </summary>
/// <param name="HoldsKeys">
/// Whether this process holds the API's platform keys. Without them every bucket counts the network,
/// as before C, and no bucket leaves a request to the global one (Q4 does not apply).
/// </param>
/// <param name="Person">The verified person, when the request counts on one; null otherwise.</param>
public readonly record struct GatewayCaller(bool HoldsKeys, string? Person)
{
    private static readonly object ItemKey = new();

    /// <summary>
    /// The caller <see cref="GatewayCallerMiddleware"/> marked on <paramref name="context"/>; when it marked
    /// none, a caller that holds no key and names no person, counted on the network as before C.
    /// </summary>
    public static GatewayCaller Of(HttpContext context) =>
        context.Items.TryGetValue(ItemKey, out var marked) && marked is GatewayCaller caller ? caller : default;

    /// <summary>
    /// What a bucket that counts persons counts this request on: its person, at the network's numbers
    /// and with no /48 layer; else its network, and its /48.
    /// </summary>
    public RateLimitSubject Subject(RateLimitAddress network) =>
        Person is { } person ? RateLimitSubject.Person(person) : RateLimitSubject.Address(network);

    /// <summary>
    /// Whether the api bucket leaves this request to the global bucket alone (Q4): it names no person,
    /// and this process holds the keys that would have verified one.
    /// </summary>
    public bool LeftToTheGlobalBucket => HoldsKeys && Person is null;

    /// <summary>
    /// Whether the auth bucket leaves this request to the global bucket alone: as
    /// <see cref="LeftToTheGlobalBucket"/>, except <c>authorize</c> and <c>authorize/resume</c>
    /// (<see cref="NetworkCountedEndpoints.AuthorizationRequests"/>), which stay on the network until PR E
    /// (deviation row 473).
    /// </summary>
    public bool LeavesAuthToTheGlobalBucket(HttpRequest request) =>
        LeftToTheGlobalBucket && !NetworkCountedEndpoints.IsAuthorizationRequest(request);

    internal void MarkOn(HttpContext context) => context.Items[ItemKey] = this;
}

/// <summary>
/// Marks each request with its <see cref="GatewayCaller"/> (OI-326 PR C), between the browser request
/// barrier and the limiter. It reads the request and nothing else: it refuses nothing, changes nothing,
/// and forwards the <c>Authorization</c> header as it came.
/// </summary>
/// <remarks>
/// A person is the <c>sub</c> of a token in the <c>Authorization: Bearer</c> header, read as the API's
/// Bearer scheme reads it, that verifies under the parameters of the API's platform scheme
/// (<see cref="GatewayPlatformTokens.ValidationParameters"/>), on an endpoint that is not one of
/// <see cref="NetworkCountedEndpoints"/>. An application's, delegated, machine or logout token carries
/// another audience and verifies as none. A path with no endpoint behind it is not listed, so it counts
/// on the token's holder.
/// <para>
/// On the five <see cref="RateLimitIdentity.Endpoints"/> (OI-326 PR D), the person is instead the <c>sub</c>
/// of the rate-limit identity cookie that verifies under <see cref="GatewayPlatformTokens.IdentityValidationParameters"/>,
/// and a visitor's account bar, with none, counts apart (<see cref="BrowserRequestBarrier.VisitorAccountBar"/>).
/// </para>
/// </remarks>
public sealed class GatewayCallerMiddleware
{
    private readonly JsonWebTokenHandler _tokens = NewTokenHandler();
    private readonly RequestDelegate _next;
    private readonly GatewayRuntimeSettingsProvider _settings;

    public GatewayCallerMiddleware(RequestDelegate next, GatewayRuntimeSettingsProvider settings)
    {
        _next = next;
        _settings = settings;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (_settings.Current.PlatformTokens is { } platform)
        {
            // On the five endpoints of the rate-limit identity (OI-326 PR D), the person its cookie names,
            // and a bearer token there names no one, as at the API (I1); anywhere else, the person a bearer
            // token names. Nothing else is read.
            var request = context.Request;
            var readsIdentity = RateLimitIdentity.IsReadOn(request);
            var person = readsIdentity
                ? await SubjectAsync(RateLimitIdentity.CookieOf(request), platform.IdentityValidationParameters)
                : await BearersPersonAsync(request, platform);
            new GatewayCaller(HoldsKeys: true, Person: person).MarkOn(context);

            // A visitor's account bar, with no verified identity, counts in a partition of its own at the
            // same numbers (OI-326 PR D, row 483): every page of a linked application reads it, and a full
            // partition must hide the bar from visitors, never refuse a sign-in from the same network.
            if (readsIdentity && person is null && RateLimitIdentity.IsAccountBar(request))
            {
                BrowserRequestBarrier.CountVisitorAccountBarApart(context);
            }
        }

        await _next(context);
    }

    /// <summary>
    /// The person a bearer token names, on an endpoint the API counts per person. The header is read first,
    /// so a request without one costs no look-up in the list.
    /// </summary>
    private Task<string?> BearersPersonAsync(HttpRequest request, GatewayPlatformTokens platform) =>
        BearerToken(request) is not { } token || NetworkCountedEndpoints.Contains(request)
            ? Task.FromResult<string?>(null)
            : SubjectAsync(token, platform.ValidationParameters);

    /// <summary>The <c>sub</c> of <paramref name="token"/> when it verifies under <paramref name="parameters"/> and names someone.</summary>
    private async Task<string?> SubjectAsync(string? token, TokenValidationParameters parameters)
    {
        if (token is null)
        {
            return null;
        }

        try
        {
            var result = await _tokens.ValidateTokenAsync(token, parameters);
            return result.IsValid && result.SecurityToken is JsonWebToken { Subject: { Length: > 0 } subject } ? subject : null;
        }
        catch (Exception)
        {
            // A token is never a reason to refuse or fail a request here: one that cannot be read
            // counts on the network, as one that does not verify does.
            return null;
        }
    }

    /// <summary>
    /// The handler the API's JwtBearer schemes validate with: a JSON web token handler whose claims keep
    /// their JWT names. One per middleware, never a shared static (P4); a guard holds its settings to the
    /// API's built platform scheme.
    /// </summary>
    internal static JsonWebTokenHandler NewTokenHandler() => new() { MapInboundClaims = false };

    /// <summary>The token of an <c>Authorization: Bearer</c> header, as the API's JwtBearer handler reads it.</summary>
    private static string? BearerToken(HttpRequest request)
    {
        var authorization = request.Headers.Authorization.ToString();
        if (string.IsNullOrEmpty(authorization) || !authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var token = authorization["Bearer ".Length..].Trim();
        return token.Length > 0 ? token : null;
    }

}

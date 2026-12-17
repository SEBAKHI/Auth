using Auth.Shared.RateLimiting;
using Auth_API.Common.RateLimiting;

namespace Auth_API.Common.Middleware;

/// <summary>
/// Decides, before the rate limiter, the person a request to one of the five endpoints marked
/// <see cref="ReadsRateLimitIdentityAttribute"/> counts on (OI-326 PR D): the one its rate-limit identity
/// cookie names, when the cookie verifies (<see cref="RateLimitIdentityVerifier"/>). On every other
/// endpoint the cookie is never read. It reads the request and changes nothing: no request is refused,
/// and none is authenticated, by what it finds.
/// </summary>
/// <remarks>
/// A partition is chosen synchronously and verifying a signature is not, as for the token request's class
/// (<see cref="TokenClientClassificationMiddleware"/>). After the browser request barrier, so a request it
/// refuses costs no verification.
/// </remarks>
public sealed class RateLimitIdentityMiddleware
{
    private readonly RequestDelegate _next;
    private readonly RateLimitIdentityVerifier _verifier;

    public RateLimitIdentityMiddleware(RequestDelegate next, RateLimitIdentityVerifier verifier)
    {
        _next = next;
        _verifier = verifier;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<ReadsRateLimitIdentityAttribute>() is not null
            && await _verifier.VerifyAsync(RateLimitIdentity.CookieOf(context.Request)) is { } identity)
        {
            RateLimitIdentityHolder.MarkOn(context, identity);
        }

        await _next(context);
    }
}

/// <summary>
/// What <see cref="RateLimitIdentityMiddleware"/> found on a request: the person its verified rate-limit identity
/// cookie names, and when that identity ends (OI-326 PR D). Read by the token policy
/// (<see cref="TokenRequestClass.Of"/>) for the person, and by the account bar for both: it gives the cookie back
/// when the browser lost it, and renews it ahead before it ends (row 484 (a)).
/// </summary>
public static class RateLimitIdentityHolder
{
    private static readonly object ItemKey = new();

    /// <summary>The verified person on <paramref name="context"/>; null when the request names none.</summary>
    public static string? Of(HttpContext context) => IdentityOf(context)?.Person;

    /// <summary>The verified identity on <paramref name="context"/>, its person and its end; null when the request names none.</summary>
    public static VerifiedRateLimitIdentity? IdentityOf(HttpContext context) =>
        context.Items.TryGetValue(ItemKey, out var identity) ? identity as VerifiedRateLimitIdentity : null;

    internal static void MarkOn(HttpContext context, VerifiedRateLimitIdentity identity) => context.Items[ItemKey] = identity;
}

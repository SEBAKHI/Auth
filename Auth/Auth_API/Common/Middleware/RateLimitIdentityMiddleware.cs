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
            && await _verifier.PersonAsync(RateLimitIdentity.CookieOf(context.Request)) is { } person)
        {
            RateLimitIdentityHolder.MarkOn(context, person);
        }

        await _next(context);
    }
}

/// <summary>
/// The person <see cref="RateLimitIdentityMiddleware"/> found on a request: the <c>sub</c> of its verified
/// rate-limit identity cookie (OI-326 PR D). Read by the token policy (<see cref="TokenRequestClass.Of"/>)
/// and by the account bar, which gives the cookie back when the browser lost it.
/// </summary>
public static class RateLimitIdentityHolder
{
    private static readonly object ItemKey = new();

    /// <summary>The verified person on <paramref name="context"/>; null when the request names none.</summary>
    public static string? Of(HttpContext context) =>
        context.Items.TryGetValue(ItemKey, out var person) ? person as string : null;

    internal static void MarkOn(HttpContext context, string person) => context.Items[ItemKey] = person;
}

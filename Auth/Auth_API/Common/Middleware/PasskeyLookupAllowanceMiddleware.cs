using Auth.Shared.RateLimiting;
using Auth_API.Common.RateLimiting;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;

namespace Auth_API.Common.Middleware;

/// <summary>
/// Takes, before the rate limiter, the place a passkey lookup holds in its network's allowance of
/// unanswered lookups (OI-326 B2), and hands it to the request's <see cref="PasskeyLookupContext"/>,
/// where the lookup's handler names the account the address belongs to. Runs on the anonymous
/// endpoints of the <c>passkey-lookup</c> policy only; the policy then lets the lookup through
/// without its window, or refuses it when the allowance did (<see cref="PasskeyLookupAdmission.Partition"/>).
/// </summary>
/// <remarks>
/// Keyed on the client's network always, never on a token the request carries (invariant I1). The
/// place is not given back when the request ends: only a sign-in of the account the lookup asked
/// about, from the same network and within the window, gives it back.
/// </remarks>
public sealed class PasskeyLookupAllowanceMiddleware
{
    private readonly RequestDelegate _next;
    private readonly PasskeyLookupAllowance _allowance;

    public PasskeyLookupAllowanceMiddleware(RequestDelegate next, PasskeyLookupAllowance allowance)
    {
        _next = next;
        _allowance = allowance;
    }

    public async Task InvokeAsync(HttpContext context, PasskeyLookupContext lookup)
    {
        if (context.GetEndpoint() is { } endpoint && IsAnonymousLookup(endpoint))
        {
            var admission = _allowance.TryTake(RateLimitAddress.Parse(context.ResolveCountedClientAddress().Address));
            admission.MarkOn(context);
            lookup.Hold(admission);
        }

        await _next(context);
    }

    /// <summary>
    /// An endpoint of the <c>passkey-lookup</c> policy that requires no person: it allows anyone, or
    /// names no authorization at all.
    /// </summary>
    public static bool IsAnonymousLookup(Endpoint endpoint) =>
        endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>()?.PolicyName == PasskeyLookupContext.PolicyName
        && (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null
            || endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Count == 0);
}

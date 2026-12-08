using System.Reflection;
using Auth_API.Common.FirstParty;
using Auth_API.Modules.Authentication.Controllers;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;

namespace Auth_API.Tests.Authentication;

/// <summary>
/// The nonce endpoint is anonymous and each answer replaces the browser's nonce cookie.
/// Without the first-party Origin check, another site's form could call it and rotate
/// the cookie of a sign-in the person has under way, which the server would then refuse
/// (review of PR 212).
/// </summary>
public class ExternalNonceEndpointTests
{
    [Fact]
    public void IssueExternalNonce_IsAnonymous_OriginGuarded_AndThrottledAsAPageLoad()
    {
        var method = typeof(AuthController).GetMethod(nameof(AuthController.IssueExternalNonce))!;

        method.GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull(
            "the person has not signed in yet");
        method.GetCustomAttribute<RequireFirstPartyOriginAttribute>().Should().NotBeNull(
            "another site must not be able to replace the nonce cookie of a sign-in under way");
        method.GetCustomAttribute<EnableRateLimitingAttribute>()!.PolicyName.Should().Be("sign-in-page");
    }
}

using System.Reflection;
using Auth_API.Common.FirstParty;
using Auth_API.Common.RateLimiting;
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
    public void IssueExternalNonce_IsAnonymous_OriginGuarded_AndExemptAsAPageLoad()
    {
        var method = typeof(AuthController).GetMethod(nameof(AuthController.IssueExternalNonce))!;

        method.GetCustomAttribute<AllowAnonymousAttribute>().Should().NotBeNull(
            "the person has not signed in yet");
        method.GetCustomAttribute<RequireFirstPartyOriginAttribute>().Should().NotBeNull(
            "another site must not be able to replace the nonce cookie of a sign-in under way");
        // OI-326 B2 (Q4): it writes no row and checks no secret (the cookie is all it sets), so it
        // names no policy at the API and stands in the exemptions with its reason.
        method.GetCustomAttribute<EnableRateLimitingAttribute>().Should().BeNull();
        AnonymousEndpointExemptions.Reasons.Should().ContainKey(
            AnonymousEndpointExemptions.Action<AuthController>(nameof(AuthController.IssueExternalNonce)));
    }
}

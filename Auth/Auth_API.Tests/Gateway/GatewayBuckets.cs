using System.Threading.RateLimiting;
using API_Gateway.Configuration;
using API_Gateway.RateLimiting;
using Auth.Shared.RateLimiting;
using Microsoft.AspNetCore.Http;

namespace Auth_API.Tests.Gateway;

/// <summary>
/// The gateway's buckets as it builds them (<see cref="GatewayPartitions"/>, which its Program.cs calls), for the tests
/// that count a request at the edge: what a test counts is what the gateway counts (review of #231, R2-7).
/// </summary>
internal static class GatewayBuckets
{
    /// <summary>The settings version the tests count under, so their keys start with <c>v7:</c>.</summary>
    public const int SettingsVersion = 7;

    /// <summary>
    /// The <paramref name="scope"/> bucket's partition of <paramref name="context"/>, for a client on
    /// <paramref name="network"/>, with every limit at <paramref name="permits"/> a minute and no queue.
    /// </summary>
    public static RateLimitPartition<string> Of(
        string scope, HttpContext context, RateLimitAddress network, RateLimitWideLayer wide, int permits)
    {
        var limits = Limits(permits);
        return scope switch
        {
            "global" => GatewayPartitions.Global(context, limits, SettingsVersion, network, wide),
            "auth" => GatewayPartitions.Auth(context, limits, SettingsVersion, network, wide),
            "api" => GatewayPartitions.Api(context, limits, SettingsVersion, network, wide),
            "admin" => GatewayPartitions.Admin(context, limits, SettingsVersion, network, wide),
            "token" => GatewayPartitions.Token(context, limits, SettingsVersion, network, wide),
            _ => throw new ArgumentOutOfRangeException(nameof(scope), scope, "no such bucket"),
        };
    }

    /// <summary>Every limit at <paramref name="permits"/> a minute, with no queue.</summary>
    private static GatewayRateLimits Limits(int permits) => new(
        GlobalPermitLimit: permits, GlobalWindowSeconds: 60, GlobalQueueLimit: 0,
        AuthPermitLimit: permits, AuthWindowSeconds: 60,
        RegisterPermitLimit: permits, RegisterWindowSeconds: 60,
        ApiPermitLimit: permits, ApiWindowSeconds: 60,
        AdminPermitLimit: permits, AdminWindowSeconds: 60,
        RegistrationFollowupPermitLimit: permits, RegistrationFollowupWindowSeconds: 60,
        TokenPermitLimit: permits, TokenWindowSeconds: 60,
        TokenAssertionPermitLimit: permits, TokenAssertionWindowSeconds: 60,
        AppReadPermitLimit: permits, AppReadWindowSeconds: 60,
        PasskeyLookupPermitLimit: permits, PasskeyLookupWindowSeconds: 60);
}

using System.Threading.RateLimiting;
using API_Gateway.Configuration;
using Auth.Shared.Http;
using Auth.Shared.RateLimiting;
using Microsoft.AspNetCore.Http;

namespace API_Gateway.RateLimiting;

/// <summary>
/// The partition each of the gateway's buckets that may count a person gives a request (OI-326 PR C and
/// PR D): the global bucket, and the auth, api, admin and token policies. Program.cs builds its limiters with
/// these, and the tests run these same builders, so what a test counts is what the gateway counts (review of
/// #231, R2-7).
/// </summary>
/// <remarks>
/// Each takes what Program.cs reads per request: the limits and the settings version, both from the settings
/// pull; the client's network, from the socket; and the host's /48 layer. A request the barrier lets through
/// apart is counted apart in every bucket, as in the global one (OI-326 B3), the visitor's account bar among
/// them (PR D). Without the API's keys every bucket counts the network, as before C.
/// </remarks>
public static class GatewayPartitions
{
    /// <summary>
    /// The global bucket. A verified person counts on their own partition, at the network's numbers and with
    /// no network cap above them (OI-326 PR C, Q1): an office behind one address no longer shares one bucket
    /// among everyone in it. On the five endpoints of the rate-limit identity, that is the person its verified
    /// cookie names, and a visitor's account bar counts in a partition of its own (OI-326 PR D). Everything else
    /// counts the network, as before.
    /// </summary>
    public static RateLimitPartition<string> Global(
        HttpContext context, GatewayRateLimits limits, int settingsVersion, RateLimitAddress client, RateLimitWideLayer wide)
    {
        // A token request carrying a client assertion has its own per-address ceiling on the token policy
        // (OI-178): a server renewing every one of its people's tokens from one address would otherwise meet
        // this bucket first, and its people would be signed out at a thousand a minute whatever the token
        // limits say.
        if (ClientAssertionPresenceMiddleware.IsMarked(context))
        {
            return RateLimitPartition.GetNoLimiter("token-assertion");
        }

        // A request every site may make a browser send, which the barrier lets through (OI-326 B3): uploaded
        // images and fonts, a navigation from another site to an endpoint people are sent to from there, and a
        // silent sign-in or a sign-out that another site frames. Counted in a partition of its own at the same
        // numbers, so a page that floods one of them fills that partition, never the network's bucket.
        return GatewayCaller.Of(context).Subject(client).FixedWindow(
            Prefix(settingsVersion, context),
            wide,
            "global",
            () => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limits.GlobalPermitLimit,
                Window = TimeSpan.FromSeconds(limits.GlobalWindowSeconds),
                QueueLimit = limits.GlobalQueueLimit,
                QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            });
    }

    /// <summary>
    /// auth (OI-326 PR C): a verified person counts on their own partition. Anything else is left to the global
    /// bucket (Q4): the API bounds its sign-in, token and sign-up endpoints itself, and its failure allowance
    /// stays the guessing rate per network. authorize and authorize/resume as well since PR E: the API counts
    /// the pending requests one network stores and the codes one person is issued (R1). Without the API's keys,
    /// everything counts the network, as before.
    /// </summary>
    public static RateLimitPartition<string> Auth(
        HttpContext context, GatewayRateLimits limits, int settingsVersion, RateLimitAddress client, RateLimitWideLayer wide)
    {
        var caller = GatewayCaller.Of(context);
        if (caller.LeftToTheGlobalBucket)
        {
            return RateLimitPartition.GetNoLimiter("auth");
        }

        return caller.Subject(client).FixedWindow(
            Prefix(settingsVersion, context),
            wide,
            "auth",
            () => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limits.AuthPermitLimit,
                Window = TimeSpan.FromSeconds(limits.AuthWindowSeconds),
                QueueLimit = 0
            });
    }

    /// <summary>
    /// The token budget's six endpoints, each on a route of its own: POST /auth/token and POST /auth/revoke
    /// (token-route, revoke-route, OI-171), POST /auth/end-session/server (end-session-server-route, OI-183),
    /// and since OI-326 PR C POST /auth/refresh, GET /auth/end-session and POST /auth/logout/cookie
    /// (refresh-route, end-session-route, logout-cookie-route), which the API has counted on its token policy
    /// since B2. The outer half of the token budget; the Auth API holds the inner half under the same name. A
    /// server-side application renews all of its users' tokens from one address, and nothing at these endpoints
    /// can be guessed, so they do not share the sign-in bucket. Whichever of the two limits is lower is the one
    /// a client meets, so they move together.
    /// </summary>
    /// <remarks>
    /// A request that carries a client assertion counts apart, in a per-address bucket of its own (OI-178):
    /// ClientAssertionPresenceMiddleware marked it before this runs. This process cannot verify a signature, so
    /// the bucket is per address, and sized for a server renewing for thousands of people; the API verifies, and
    /// counts each verified request on its application's budget.
    /// <para>
    /// Everything else keeps the plain bucket, which counts the person a verified rate-limit identity cookie
    /// names on the identity's endpoints, GET /auth/end-session, POST /auth/refresh and POST /auth/logout/cookie
    /// (OI-326 PR D, row 483): at the network's numbers, with no /48 layer, in the barrier's partition when there
    /// is one, as the API's token policy counts it. Anything else counts the network: the API counts every
    /// endpoint of this policy on the network for a bearer token, so a bearer names no one here (review of #231,
    /// R2-9), on a method or path the API has no endpoint for too.
    /// </para>
    /// </remarks>
    public static RateLimitPartition<string> Token(
        HttpContext context, GatewayRateLimits limits, int settingsVersion, RateLimitAddress client, RateLimitWideLayer wide)
    {
        if (ClientAssertionPresenceMiddleware.IsMarked(context))
        {
            return RateLimitSubject.Address(client).FixedWindow(
                BrowserRequestBarrier.PartitionPrefix($"v{settingsVersion}:assertion:", context),
                wide,
                "token",
                () => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = limits.TokenAssertionPermitLimit,
                    Window = TimeSpan.FromSeconds(limits.TokenAssertionWindowSeconds),
                    QueueLimit = 0
                });
        }

        var subject = RateLimitIdentity.IsReadOn(context.Request)
            ? GatewayCaller.Of(context).Subject(client)
            : RateLimitSubject.Address(client);
        return subject.FixedWindow(
            Prefix(settingsVersion, context),
            wide,
            "token",
            () => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limits.TokenPermitLimit,
                Window = TimeSpan.FromSeconds(limits.TokenWindowSeconds),
                QueueLimit = 0
            });
    }

    /// <summary>
    /// api (OI-326 PR C): a verified person counts on their own partition; anything else is left to the global
    /// bucket (Q4), as with auth. Without the API's keys, the network, as before.
    /// </summary>
    public static RateLimitPartition<string> Api(
        HttpContext context, GatewayRateLimits limits, int settingsVersion, RateLimitAddress client, RateLimitWideLayer wide)
    {
        var caller = GatewayCaller.Of(context);
        if (caller.LeftToTheGlobalBucket)
        {
            return RateLimitPartition.GetNoLimiter("api");
        }

        return caller.Subject(client).FixedWindow(
            Prefix(settingsVersion, context),
            wide,
            "api",
            () => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limits.ApiPermitLimit,
                Window = TimeSpan.FromSeconds(limits.ApiWindowSeconds),
                QueueLimit = 10
            });
    }

    /// <summary>
    /// admin (OI-326 PR C): a verified person counts on their own partition; anything else on the network, as
    /// before (Q4 names only auth and api).
    /// </summary>
    public static RateLimitPartition<string> Admin(
        HttpContext context, GatewayRateLimits limits, int settingsVersion, RateLimitAddress client, RateLimitWideLayer wide) =>
        GatewayCaller.Of(context).Subject(client).FixedWindow(
            Prefix(settingsVersion, context),
            wide,
            "admin",
            () => new FixedWindowRateLimiterOptions
            {
                PermitLimit = limits.AdminPermitLimit,
                Window = TimeSpan.FromSeconds(limits.AdminWindowSeconds),
                QueueLimit = 0
            });

    /// <summary>
    /// The person whose own partition of <paramref name="bucket"/> counted this request; null when the bucket counted
    /// a network, as the policies that are not built here always do, and <see cref="Token"/> outside the identity's
    /// endpoints. The refusal's line names them.
    /// </summary>
    public static string? PersonCountedIn(string bucket, HttpContext context) =>
        bucket is "global" or "auth" or "api" or "admin" || (bucket is "token" && RateLimitIdentity.IsReadOn(context.Request))
            ? GatewayCaller.Of(context).Person
            : null;

    /// <summary>The settings version first, then the barrier's partition when the request has one.</summary>
    private static string Prefix(int settingsVersion, HttpContext context) =>
        BrowserRequestBarrier.PartitionPrefix($"v{settingsVersion}:", context);
}

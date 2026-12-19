using Auth_API.Modules.Administration.Controllers;
using Auth_API.Modules.ApplicationManagement.Controllers;
using Auth_API.Modules.Authentication.Controllers;
using Auth_API.Modules.Internal.Controllers;
using Auth_API.Modules.NotificationManagement.Controllers;

namespace Auth_API.Common.RateLimiting;

/// <summary>
/// The anonymous endpoints that name no rate-limit policy of this process, each with its reason
/// (OI-326 B2; owner decision Q4; invariant I2). Every other endpoint anyone may call names a
/// policy, and <c>RateLimitPolicyCoverageTests</c> holds the two against the endpoints the API
/// really builds: an anonymous endpoint with neither fails, and so does an exemption for an endpoint
/// that names a policy, or for one that no longer exists.
/// </summary>
/// <remarks>
/// <para>
/// What may be exempt: a read that writes no row, sends no mail and checks no secret, which only
/// the gateway's general bucket bounds (Q4), and an endpoint the gateway does not pass at all.
/// Q4 names one read that does check a secret: the account bar reads the sign-on cookie, whose 256
/// bits cannot be guessed, and writes no row; since OI-326 PR D it sets the rate-limit identity cookie
/// and may sign an identity, which the gateway's partitions bound. An
/// endpoint that writes a row, sends mail or checks a secret takes a policy, however cheap it
/// looks: before the gateway counts a signed-in person instead of the network (PR C), the API must
/// bound every such endpoint behind it on its own (I2). The one other way to bound one is a count
/// of its own writes in its handler, as the authorization endpoint and its resume have since
/// OI-326 PR E: R1 on the pending requests they store, and the person's budget on the codes.
/// </para>
/// <para>
/// An endpoint is named as the guard names it: a controller action as <c>Controller.Action</c>,
/// from the types themselves so that a rename breaks the build, and an endpoint mapped outside the
/// controllers by its route pattern. The API document is mapped in Development alone and is not
/// listed: the guard builds what every other environment serves.
/// </para>
/// </remarks>
public static class AnonymousEndpointExemptions
{
    /// <summary>Each exempt endpoint, by its name, with why it needs no policy of its own.</summary>
    public static IReadOnlyDictionary<string, string> Reasons { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        // The account bar: Q4 names the visitor's bar. It reads the sign-on cookie, whose 256 bits cannot
        // be guessed, and writes no row. Since OI-326 PR D it sets the rate-limit identity cookie, and may sign
        // an identity for a read whose identity is missing or expired, one RSA signature: the gateway's
        // partitions bound how many, its visitor partition for a read with no verified identity.
        [Action<AuthController>(nameof(AuthController.GetAccountBar))] =
            "reads the sign-on cookie, whose 256 bits cannot be guessed, and writes no row; it sets auth_rl and may sign an identity per read, bounded by the gateway's partitions (Q4, OI-326 PR D)",

        // The authorization endpoint and its resume (OI-326 PR E): bounded by counts of their own writes, not
        // by a policy. Their secrets, the sign-on cookie and the request handle, are 256 bits each.
        [Action<AuthController>(nameof(AuthController.Authorize))] =
            "each pending request it stores counts on its network's ceiling of them (R1), and each code a live session is issued on its person's budget for its kind of arrival, at the login numbers (OI-326 PR E)",
        [Action<AuthController>(nameof(AuthController.ResumeAuthorize))] =
            "writes no new pending request, so it is not counted (row 473); each code it issues counts on its person's budget for its kind of arrival, at the login numbers, and the request it finishes then counts on that person (OI-326 PR E)",

        // Reads anyone may make while no one is signed in: no secret, no write (Q4).
        [Action<PlatformController>(nameof(PlatformController.GetBranding))] = "the platform's public branding: a read (Q4)",
        [Action<PlatformController>(nameof(PlatformController.GetPasswordPolicy))] = "the password rules a new password must meet: a read (Q4)",
        [Action<ApplicationsController>(nameof(ApplicationsController.GetPublicBranding))] = "an application's public branding: a read (Q4)",
        [Action<PrivacyPolicyController>(nameof(PrivacyPolicyController.GetPublished))] = "the published privacy policy: a read (Q4)",
        [Action<PublicPolicyController>(nameof(PublicPolicyController.Index))] = "the privacy page's address: a redirect (Q4)",
        [Action<PublicPolicyController>(nameof(PublicPolicyController.Published))] = "the published privacy page: a read (Q4)",
        [Action<PublicPolicyController>(nameof(PublicPolicyController.Archived))] = "an archived privacy page: a read (Q4)",

        // What the sign-in page reads before anyone signs in: no secret, no write (Q4). The page's
        // calls that check a secret or write a row stay on the sign-in-page policy.
        [Action<PlatformController>(nameof(PlatformController.GetLoginDesign))] = "the sign-in page's design: a read (Q4)",
        [Action<PlatformController>(nameof(PlatformController.GetBotDefense))] = "the sign-in page's bot-check settings: a read (Q4)",
        [Action<ApplicationsController>(nameof(ApplicationsController.GetPublicLoginDesign))] = "an application's sign-in design: a read (Q4)",
        [Action<AuthController>(nameof(AuthController.GetExternalProviders))] = "the outside providers the sign-in page offers: a read (Q4)",
        [Action<AuthController>(nameof(AuthController.IssueExternalNonce))] =
            "a random value and a keyed hash of it, in a cookie: no database, no secret checked (Q4)",

        // Not reached through the gateway: the gateway asks it directly, with its own token,
        // compared in constant time. Outside I2, which is about what the gateway passes.
        [Action<GatewayRuntimeSettingsController>(nameof(GatewayRuntimeSettingsController.Get))] =
            "asked by the gateway itself, never through it; its token is compared in constant time",
    };

    /// <summary>The name of a controller action, as the guard names a built endpoint.</summary>
    public static string Action<TController>(string action) => $"{typeof(TController).Name}.{action}";
}

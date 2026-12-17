using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http;

namespace Auth.Shared.RateLimiting;

/// <summary>One endpoint by its method and its route template; a null method stands for any.</summary>
public readonly record struct NetworkCountedEndpoint(string? Method, string Template);

/// <summary>
/// The API's endpoints that count a request on the client's network even when it carries a platform
/// token the API verified (OI-326 PR C, invariant I1): those <see cref="RateLimitSubject.CountsPerson"/>
/// says no of. The gateway, which reads none of the API's endpoints, counts a verified person on their
/// own buckets everywhere else, so it counts as the API counts.
/// </summary>
/// <remarks>
/// <para>
/// A guard holds this list equal to the API's built endpoints, in both directions, and checks that no
/// endpoint that counts the person is matched here (NetworkCountedEndpointsGuardTests). An endpoint added to the API
/// that counts on the network turns that guard red until it is listed here.
/// </para>
/// <para>
/// A template matches the path the gateway forwards: a segment in braces is one segment of any value,
/// letters match in any case, and a <c>guid</c> constraint holds only for what <see cref="Guid.TryParse(string?, out Guid)"/>
/// reads, the test the API's route constraint applies. A path with no endpoint behind it is not listed,
/// so it counts on the token's holder.
/// </para>
/// </remarks>
public static class NetworkCountedEndpoints
{
    /// <summary>The endpoints, by the reason they count on the network.</summary>
    public static IReadOnlyList<NetworkCountedEndpoint> Entries { get; } =
    [
        // Anyone may call them ([AllowAnonymous], or no authorization at all): counted on the token's
        // holder, an attacker would attach a token of an account of their own to each guess.
        new("GET", "/api/v{version}/Applications/{clientId}/login-design"),
        new("GET", "/api/v{version}/Applications/{clientId}/public-branding"),
        new("POST", "/api/v{version}/auth/2fa/verify"),
        new("POST", "/api/v{version}/auth/2fa/verify/email-code"),
        new("GET", "/api/v{version}/Auth/account-bar"),
        new("GET", "/api/v{version}/Auth/authorize"),
        new("GET", "/api/v{version}/Auth/authorize/resume"),
        new("GET", "/api/v{version}/Auth/delegation-consent"),
        new("POST", "/api/v{version}/Auth/delegation-consent"),
        new("POST", "/api/v{version}/Auth/deletion/confirm"),
        new("POST", "/api/v{version}/Auth/deletion/recover"),
        new("POST", "/api/v{version}/Auth/deletion/recover-external"),
        new("POST", "/api/v{version}/Auth/deletion/request"),
        new("POST", "/api/v{version}/Auth/email-code/recover"),
        new("POST", "/api/v{version}/Auth/email-code/sign-in"),
        new("POST", "/api/v{version}/Auth/email-code/start"),
        new("POST", "/api/v{version}/Auth/email-code/verify"),
        new("GET", "/api/v{version}/Auth/end-session"),
        new("POST", "/api/v{version}/Auth/end-session"),
        new("POST", "/api/v{version}/Auth/end-session/server"),
        new("POST", "/api/v{version}/Auth/external-login"),
        new("POST", "/api/v{version}/Auth/external-nonce"),
        new("GET", "/api/v{version}/Auth/external-providers"),
        new("POST", "/api/v{version}/Auth/external/google/code"),
        new("POST", "/api/v{version}/Auth/forgot-password"),
        new("POST", "/api/v{version}/Auth/login"),
        new("POST", "/api/v{version}/Auth/logout/cookie"),
        new("GET", "/api/v{version}/Auth/organization-setup"),
        new("POST", "/api/v{version}/Auth/organization-setup"),
        new("POST", "/api/v{version}/auth/passkeys/assertion/options"),
        new("POST", "/api/v{version}/auth/passkeys/assertion/recover"),
        new("POST", "/api/v{version}/auth/passkeys/assertion/verify"),
        new("POST", "/api/v{version}/auth/passkeys/lookup"),
        new("POST", "/api/v{version}/Auth/refresh"),
        new("POST", "/api/v{version}/Auth/registration/complete"),
        new("POST", "/api/v{version}/Auth/registration/start"),
        new("POST", "/api/v{version}/Auth/registration/verify"),
        new("POST", "/api/v{version}/Auth/resend-verification-email"),
        new("POST", "/api/v{version}/Auth/reset-password"),
        new("POST", "/api/v{version}/Auth/revoke"),
        new("POST", "/api/v{version}/Auth/token"),
        new("POST", "/api/v{version}/Auth/verify-email"),
        new("GET", "/api/v{version}/internal/gateway-settings"),
        new("GET", "/api/v{version}/Invitations/{token}"),
        new("POST", "/api/v{version}/Invitations/{token}/register"),
        new("GET", "/api/v{version}/Platform/bot-defense"),
        new("GET", "/api/v{version}/Platform/branding"),
        new("GET", "/api/v{version}/Platform/login-design"),
        new("GET", "/api/v{version}/Platform/password-policy"),
        new("GET", "/api/v{version}/privacy-policy/published"),

        // Signed-in actions whose mail reaches an address other than the caller's own
        // ([RateLimitByNetwork]): one owner of many accounts would multiply that mail.
        new("POST", "/api/v{version}/Users/{id:guid}/password-reset"),
        new("POST", "/api/v{version}/Users/{id:guid}/two-factor/reset"),

        // Another scheme verifies them: an application's token (userinfo, the application's
        // organizations) or a machine token. A platform token is no identity there.
        new("GET", "/api/v{version}/app/organizations/{orgId:guid}"),
        new("GET", "/api/v{version}/app/organizations/{orgId:guid}/invitations"),
        new("GET", "/api/v{version}/app/organizations/{orgId:guid}/members"),
        new("GET", "/api/v{version}/Auth/userinfo"),
        new("POST", "/api/v{version}/Auth/userinfo"),
        new("POST", "/api/v{version}/app/machine/apikeys/validate"),
        new("GET", "/api/v{version}/app/machine/organizations/{orgId:guid}"),
        new("GET", "/api/v{version}/app/machine/organizations/{orgId:guid}/invitations"),
        new("GET", "/api/v{version}/app/machine/organizations/{orgId:guid}/members"),
        new("POST", "/api/v{version}/app/machine/tokens/introspect"),
        new("POST", "/api/v{version}/app/machine/webhookkeys/validate"),

        // The public documents and probes outside the versioned API, anonymous as well.
        new("GET", "/.well-known/jwks.json"),
        new("GET", "/.well-known/openid-configuration"),
        new("GET", "/.well-known/public-key.pem"),
        new(null, "/health"),
        new(null, "/ready"),
        new("GET", "/privacy"),
        new("GET", "/privacy/v{version}/{language}"),
        new("GET", "/privacy/{language}"),
    ];

    private static readonly Matcher[] Matchers = Entries.Select(entry => new Matcher(entry)).ToArray();

    /// <summary>
    /// The authorization endpoint and its resume, taken from the <see cref="Entries"/>: the gateway's auth
    /// bucket keeps them on the network until PR E (OI-326 deviation row 473). A guard holds them equal to
    /// the API's endpoints on its <c>authorize</c> policy, and to no other entry.
    /// </summary>
    public static IReadOnlyList<NetworkCountedEndpoint> AuthorizationRequests { get; } = Entries
        .Where(entry => entry.Template.EndsWith("/Auth/authorize", StringComparison.OrdinalIgnoreCase)
            || entry.Template.EndsWith("/Auth/authorize/resume", StringComparison.OrdinalIgnoreCase))
        .ToArray();

    private static readonly Matcher[] AuthorizationMatchers = AuthorizationRequests.Select(entry => new Matcher(entry)).ToArray();

    /// <summary>Whether <paramref name="request"/> reaches one of the <see cref="Entries"/>.</summary>
    public static bool Contains(HttpRequest request) => Contains(request.Method, request.Path.Value ?? string.Empty);

    /// <summary>Whether a request of <paramref name="method"/> to <paramref name="path"/> reaches one of the <see cref="Entries"/>.</summary>
    public static bool Contains(string method, string path) => Matchers.Any(matcher => matcher.Matches(method, path));

    /// <summary>Whether <paramref name="request"/> reaches one of the <see cref="AuthorizationRequests"/>.</summary>
    public static bool IsAuthorizationRequest(HttpRequest request) =>
        AuthorizationMatchers.Any(matcher => matcher.Matches(request.Method, request.Path.Value ?? string.Empty));

    internal sealed class Matcher
    {
        private static readonly Regex Parameter = new(@"\\\{(?<name>[^}:]+)(?::(?<constraint>[^}]+))?}", RegexOptions.CultureInvariant);

        private readonly string? _method;
        private readonly Regex _path;
        private readonly string[] _guids;

        public Matcher(NetworkCountedEndpoint entry)
        {
            _method = entry.Method;
            var guids = new List<string>();
            var parameters = 0;
            var pattern = Parameter.Replace(Regex.Escape(entry.Template), parameter =>
            {
                var group = $"p{parameters++}";
                if (string.Equals(parameter.Groups["constraint"].Value, "guid", StringComparison.OrdinalIgnoreCase))
                {
                    guids.Add(group);
                }

                return $"(?<{group}>[^/]+)";
            });
            // \z, not $: $ also matches before a final newline, so a path ending in one would match too
            // (review of #231, R2-5).
            _path = new Regex("^" + pattern + "/?\\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            _guids = [.. guids];
        }

        public bool Matches(string method, string path) =>
            (_method is null || HttpMethods.Equals(_method, method))
            && _path.Match(path) is { Success: true } match
            && _guids.All(group => Guid.TryParse(match.Groups[group].ValueSpan, out _));
    }
}

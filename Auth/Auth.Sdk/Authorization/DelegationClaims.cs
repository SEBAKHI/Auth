using System.Security.Claims;
using System.Text.Json;

namespace Auth.Sdk.Authorization;

/// <summary>
/// Reads the <c>act</c> claim (RFC 8693 §4.1) off an authenticated caller (SDK 2.3). The
/// AuthSystem writes it only into a token its token-exchange grant issued: a person's token held
/// by another application's server, an <em>actor</em> such as an MCP server, which calls this
/// application for that person with the person's own permissions here.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="IsDelegated"/> fails closed: any <c>act</c> claim, whatever its value, makes the
/// caller delegated. <see cref="GetActor"/> is stricter and never guesses: it names the actor only
/// from the shape the AuthSystem writes, a JSON object whose <c>sub</c> is a string, the rule the
/// AuthSystem's own introspection applies.
/// </para>
/// <para>
/// Neither reads the WS-* actor claim (<c>actort</c>) or <see cref="ClaimsIdentity.Actor"/>: the
/// AuthSystem never issues them, and the token's signature binds what it did write. The claim keeps
/// its name whether or not the host maps inbound claim types: <c>act</c> is not in the token
/// library's inbound map.
/// </para>
/// </remarks>
public static class DelegationClaims
{
    /// <summary>The claim naming the party that acts for the token's subject (RFC 8693 §4.1).</summary>
    public const string ActorClaimType = "act";

    /// <summary>The value type the token library gives a claim whose value is a JSON object.</summary>
    private const string JsonValueType = "JSON";

    /// <summary>The member of <c>act</c> that names the acting party.</summary>
    private const string SubjectMember = "sub";

    /// <summary>
    /// True when any identity of <paramref name="principal"/> carries an <c>act</c> claim, whatever
    /// its value: the call is made by another application for the person, not by the person.
    /// </summary>
    /// <param name="principal">The authenticated caller, typically <c>User</c>.</param>
    /// <returns>True for a delegated caller; false for the person's own token, a machine token, an API key or an anonymous caller.</returns>
    public static bool IsDelegated(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return principal.HasClaim(IsActorClaim);
    }

    /// <summary>
    /// The code of the application acting for the person: <c>act.sub</c>, read only when
    /// <c>act</c> is a JSON object whose <c>sub</c> is a string. Null otherwise, a delegated caller
    /// whose <c>act</c> has another shape included: test <see cref="IsDelegated"/>, never this,
    /// to decide whether a call is delegated.
    /// </summary>
    /// <param name="principal">The authenticated caller, typically <c>User</c>.</param>
    /// <returns>The actor's application code, or null.</returns>
    public static string? GetActor(this ClaimsPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(principal);

        var claim = principal.FindFirst(IsActorClaim);
        if (claim is null || claim.ValueType != JsonValueType)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(claim.Value);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(SubjectMember, out var sub)
                && sub.ValueKind == JsonValueKind.String
                    ? sub.GetString()
                    : null;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Not JSON, or a sub no UTF-16 string can hold (an escaped lone surrogate, which
            // GetString refuses): no actor, as for any other shape.
            return null;
        }
    }

    // Letter case ignored, as ClaimsIdentity.FindFirst(string) compares claim types: a variant
    // spelling of the name counts as delegated rather than slipping past the check.
    private static bool IsActorClaim(Claim claim) =>
        string.Equals(claim.Type, ActorClaimType, StringComparison.OrdinalIgnoreCase);
}

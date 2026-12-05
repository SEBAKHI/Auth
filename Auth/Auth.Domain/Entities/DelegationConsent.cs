using Auth.Domain.Errors;
using ErrorOr;

namespace Auth.Domain.Entities;

/// <summary>
/// A person's agreement that an application which acts for its users in other applications (an
/// actor application, OAuth token exchange) may act for them, given on the consent page for the
/// program that signs them in through one redirect origin (OI-293 P5, owner decision Q4 (a)).
/// Keyed by the three (no separate identity); not part of the <see cref="User"/> or
/// <see cref="Application"/> aggregates, which own no such rows.
/// </summary>
/// <remarks>
/// A row covers the actor as a whole: every application opened to it, now or later (owner decision
/// Q9 (a)), with all of the person's own permissions there. Nothing withdraws it in this version;
/// the user purge deletes it with the account.
/// </remarks>
public sealed class DelegationConsent
{
    /// <summary>The person who agreed.</summary>
    public Guid UserId { get; private set; }

    /// <summary>The actor application they agreed may act for them.</summary>
    public Guid ApplicationId { get; private set; }

    /// <summary>The origin of the redirect URI the program signed them in through.</summary>
    public string RedirectOrigin { get; private set; } = string.Empty;

    /// <summary>When they agreed (UTC).</summary>
    public DateTime GrantedAt { get; private set; }

    private DelegationConsent()
    {
    }

    /// <summary>The agreement of <paramref name="userId"/> for <paramref name="applicationId"/> through <paramref name="origin"/>.</summary>
    /// <param name="userId">The person, from their single sign-on session.</param>
    /// <param name="applicationId">The actor application, from the stored sign-in request.</param>
    /// <param name="origin">The origin of the stored sign-in request's redirect URI.</param>
    /// <param name="grantedAtUtc">When, read by the caller from its clock.</param>
    public static ErrorOr<DelegationConsent> Create(
        Guid userId,
        Guid applicationId,
        ValueObjects.RedirectOrigin origin,
        DateTime grantedAtUtc)
    {
        if (userId == Guid.Empty)
        {
            return UserErrors.IdRequired;
        }

        if (applicationId == Guid.Empty)
        {
            return ApplicationErrors.IdRequired;
        }

        ArgumentNullException.ThrowIfNull(origin);

        return new DelegationConsent
        {
            UserId = userId,
            ApplicationId = applicationId,
            RedirectOrigin = origin.Value,
            GrantedAt = DateTime.SpecifyKind(grantedAtUtc, DateTimeKind.Utc),
        };
    }
}

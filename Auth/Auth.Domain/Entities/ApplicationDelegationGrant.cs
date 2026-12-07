using Auth.Domain.Errors;
using ErrorOr;

namespace Auth.Domain.Entities;

/// <summary>
/// Delegated access between two applications (OI-293, OAuth token exchange, RFC 8693): the target
/// application lets the actor application act for its signed-in users, each with that person's
/// own permissions in the target. Keyed by the pair (no separate identity); not part of the
/// <see cref="Application"/> aggregate, which owns its redirect lists only, so each pair is
/// written and removed on its own.
/// </summary>
/// <remarks>
/// An application is closed until its administrator opens it: the row's existence is the opening,
/// and closing deletes it. The actor proves who it is with a key of purpose
/// <see cref="Enums.MachineKeyPurpose.Delegation"/>; a row opens nothing for an application
/// without one.
/// </remarks>
public sealed class ApplicationDelegationGrant
{
    /// <summary>The application that opened itself.</summary>
    public Guid TargetApplicationId { get; private set; }

    /// <summary>The application allowed to act for the target's signed-in users.</summary>
    public Guid ActorApplicationId { get; private set; }

    /// <summary>When the target was opened to the actor (UTC).</summary>
    public DateTime CreatedAt { get; private set; }

    /// <summary>The administrator who opened it; null when unknown.</summary>
    public Guid? CreatedBy { get; private set; }

    /// <summary>
    /// The target's rate limit on the actor (OI-309): how many requests the actor's server may send
    /// the target for one person in one minute; null for no limit. IAM writes it into every token it
    /// exchanges for the pair, and the actor's server counts and refuses the extra ones.
    /// </summary>
    public int? RequestsPerMinutePerPerson { get; private set; }

    /// <summary>
    /// The rate limit a pair starts with when it is opened (owner decision D-309-1 (b)); the
    /// administrator changes or removes it afterwards.
    /// </summary>
    public const int DefaultRequestsPerMinutePerPerson = 60;

    /// <summary>The least rate limit a pair may have.</summary>
    public const int MinRequestsPerMinutePerPerson = 1;

    /// <summary>
    /// The greatest rate limit a pair may have: the ceiling of every per-minute limit the platform
    /// settings accept.
    /// </summary>
    public const int MaxRequestsPerMinutePerPerson = 100_000;

    private ApplicationDelegationGrant()
    {
    }

    /// <summary>
    /// The one rule on a pair's rate limit: null (no limit), or a whole number of requests per
    /// minute from <see cref="MinRequestsPerMinutePerPerson"/> to
    /// <see cref="MaxRequestsPerMinutePerPerson"/>. A pair's limit is stored only through this check.
    /// </summary>
    /// <param name="requestsPerMinutePerPerson">The limit to check.</param>
    /// <returns>The limit, or <see cref="ApplicationErrors.DelegationRequestLimitInvalid"/>.</returns>
    public static ErrorOr<int?> CheckRequestsPerMinutePerPerson(int? requestsPerMinutePerPerson)
    {
        if (requestsPerMinutePerPerson is < MinRequestsPerMinutePerPerson or > MaxRequestsPerMinutePerPerson)
        {
            return ApplicationErrors.DelegationRequestLimitInvalid;
        }

        return requestsPerMinutePerPerson;
    }

    /// <summary>
    /// Opens <paramref name="targetApplicationId"/> to <paramref name="actorApplicationId"/>,
    /// with the rate limit <see cref="DefaultRequestsPerMinutePerPerson"/>. An application never
    /// acts for its own users through itself, so a pair of one application is refused, as is an
    /// empty id.
    /// </summary>
    /// <param name="targetApplicationId">The application that opens itself.</param>
    /// <param name="actorApplicationId">The application allowed to act there.</param>
    /// <param name="createdBy">The administrator opening it.</param>
    /// <param name="createdAtUtc">When, read by the caller from its clock.</param>
    public static ErrorOr<ApplicationDelegationGrant> Create(
        Guid targetApplicationId,
        Guid actorApplicationId,
        Guid? createdBy,
        DateTime createdAtUtc)
    {
        if (targetApplicationId == Guid.Empty)
        {
            return ApplicationErrors.IdRequired;
        }

        if (actorApplicationId == Guid.Empty || actorApplicationId == targetApplicationId)
        {
            return ApplicationErrors.DelegationActorInvalid;
        }

        return new ApplicationDelegationGrant
        {
            TargetApplicationId = targetApplicationId,
            ActorApplicationId = actorApplicationId,
            CreatedAt = DateTime.SpecifyKind(createdAtUtc, DateTimeKind.Utc),
            CreatedBy = createdBy == Guid.Empty ? null : createdBy,
            RequestsPerMinutePerPerson = DefaultRequestsPerMinutePerPerson,
        };
    }
}

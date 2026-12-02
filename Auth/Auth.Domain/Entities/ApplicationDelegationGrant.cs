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

    private ApplicationDelegationGrant()
    {
    }

    /// <summary>
    /// Opens <paramref name="targetApplicationId"/> to <paramref name="actorApplicationId"/>.
    /// An application never acts for its own users through itself, so a pair of one
    /// application is refused, as is an empty id.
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
        };
    }
}

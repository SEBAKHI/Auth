using Auth.Domain.Entities;
using Auth.Domain.ReadModels.Access;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// The delegation pairs between applications (OI-293, OAuth token exchange): which target
/// application is open to which actor application.
/// </summary>
/// <remarks>
/// An actor application is one that is active, not deleted, and holds at least one unrevoked key
/// of purpose <see cref="Enums.MachineKeyPurpose.Delegation"/>; the implementation states that
/// rule once, in SQL, for <see cref="ListActorsAsync"/> and <see cref="FindActorCodeAsync"/> alike.
/// </remarks>
public interface IApplicationDelegationGrantRepository
{
    /// <summary>
    /// Every actor application other than <paramref name="targetApplicationId"/>, each with whether
    /// the target is open to it, plus every application the target is still open to that is no
    /// longer an actor application. Ordered by name.
    /// </summary>
    Task<IReadOnlyList<DelegationActorRow>> ListActorsAsync(Guid targetApplicationId, CancellationToken cancellationToken);

    /// <summary>
    /// The code of <paramref name="actorApplicationId"/> when it is an actor application now;
    /// null otherwise (missing, inactive, deleted, or holding no unrevoked delegation key).
    /// </summary>
    Task<string?> FindActorCodeAsync(Guid actorApplicationId, CancellationToken cancellationToken);

    /// <summary>
    /// The applications <paramref name="actorApplicationId"/> can act in for
    /// <paramref name="userId"/> (OI-293 P5, the consent page): open to it, active, not deleted,
    /// demanding no recent sign-in (owner decision Q6 (a)), and admitting the person by the one
    /// access rule. Ordered by name.
    /// </summary>
    /// <remarks>
    /// What the person is shown, not a decision: the token exchange checks each of these again,
    /// and the actor rule, on every request.
    /// </remarks>
    Task<IReadOnlyList<DelegationTargetRow>> ListTargetsForUserAsync(
        Guid actorApplicationId, Guid userId, CancellationToken cancellationToken);

    /// <summary>Stores <paramref name="grant"/> unless the pair is already there.</summary>
    /// <returns>True when a row was written now; false when the pair was already open.</returns>
    Task<bool> TryAddAsync(ApplicationDelegationGrant grant, CancellationToken cancellationToken);

    /// <summary>Removes the pair, whatever became of its actor.</summary>
    /// <returns>True when a row was removed now; false when the pair was not open.</returns>
    Task<bool> TryRemoveAsync(Guid targetApplicationId, Guid actorApplicationId, CancellationToken cancellationToken);

    /// <summary>Whether <paramref name="targetApplicationId"/> is open to <paramref name="actorApplicationId"/>.</summary>
    /// <remarks>
    /// The row alone, and nothing else: it does not ask whether the target is active and not
    /// deleted, whether the target demands a recent sign-in (its re-authentication window, under
    /// which no actor may act there), or whether the actor is still an actor application. A row
    /// outlives a soft-deleted target, whose list and switches then answer 404. A caller that
    /// decides on access checks each of those itself; a row is never enough on its own.
    /// </remarks>
    Task<bool> ExistsAsync(Guid targetApplicationId, Guid actorApplicationId, CancellationToken cancellationToken);
}

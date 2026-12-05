using Auth.Domain.Enums;

namespace Auth.Domain.Interfaces.Repositories;

/// <summary>
/// The record of who received an application's default role for new members (OI-293 P3): one
/// row per application and person, written the first time the person entered the application
/// with a usable default role to give, and never deleted by the grant. A person with a row
/// receives nothing more, so an administrator's later removal of the role sticks, and a later
/// change of the default role reaches only the people who never received the earlier one.
/// </summary>
/// <remarks>
/// Neither method checks the application or the role: the caller decides there is a role to
/// give (the application open to everyone, the role its own, active and carrying permissions)
/// before it asks for the write.
/// </remarks>
public interface IApplicationDefaultRoleGrantRepository
{
    /// <summary>
    /// Whether <paramref name="userId"/> already has a grant row for
    /// <paramref name="applicationId"/>: one read by the primary key, the cost of every entry
    /// after the first.
    /// </summary>
    Task<bool> ExistsAsync(Guid applicationId, Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// In one serializable transaction: writes the grant row unless it is already there, and only
    /// when it was written now, assigns <paramref name="roleId"/> to the person scoped to the
    /// application with <paramref name="assignedBy"/> as the assigner, unless the person already
    /// holds the role actively. Two entries at the same moment write one row and assign at most
    /// once.
    /// </summary>
    /// <returns>What was done; see <see cref="DefaultMemberRoleGrantOutcome"/>.</returns>
    Task<DefaultMemberRoleGrantOutcome> GrantOnceAsync(
        Guid applicationId,
        Guid userId,
        Guid roleId,
        Guid assignedBy,
        CancellationToken cancellationToken);
}

using Auth.Application.Interfaces;
using Auth.Domain.Constants;
using Auth.Domain.Enums;
using Auth.Domain.Events;
using Auth.Domain.Interfaces.Repositories;
using MediatR;

namespace Auth.Application.Common;

/// <summary>
/// Gives an application's default role for new members once to each person who enters the
/// application while it is open to everyone (OI-293 P3, owner decisions Q1 (b) and Q7 (a)).
/// </summary>
/// <remarks>
/// <para>
/// The cheapest check first: the application's own row (already loaded by the grant) answers
/// for every application without a default role, or admitting its invited users only, with no
/// read at all; then the person's grant row, by its primary key, which is the whole cost of
/// every entry after the first; only then the role and the write.
/// </para>
/// <para>
/// Once: the grant row is written whenever the role is given or found already held, and this
/// service never deletes it. A person with a row receives nothing more, so an administrator who
/// removes the role from them is not undone at their next entry, and a later change of the
/// default role reaches only the people who never received the earlier one. People who entered
/// the application before a role was named have no row, so each receives it at their next entry
/// (Q7 (a)); nothing is back-filled.
/// </para>
/// <para>
/// Never a role the application's settings could not hold: the role is re-checked here by the
/// rule the save used (<see cref="ApplicationRoleUsabilityCheck"/>). One deactivated, emptied,
/// deleted or moved since gives nothing and writes no row, so the people it skipped receive the
/// repaired role at their next entry. The authority it carries was checked against the
/// administrator who saved it, as for the organization creator role: these grants have no guard
/// of their own.
/// </para>
/// <para>
/// Never breaks an entry. Granting less authority than intended is the safe direction; failing a
/// sign-in because a role or an audit row could not be written is not. Any fault other than the
/// caller's cancellation is logged with identifiers only, and the entry goes on without the role:
/// no row was committed, so the next entry tries again. The assignment is announced after its
/// commit as <see cref="RoleAssignedEvent"/> with <see cref="WellKnownUserIds.System"/> as the
/// assigner, inside the same guard, because its audit handler does not catch.
/// </para>
/// </remarks>
public sealed class DefaultMemberRoleGranter : IDefaultMemberRoleGranter
{
    private readonly IApplicationDefaultRoleGrantRepository _grants;
    private readonly ApplicationRoleUsabilityCheck _roleUsability;
    private readonly IPublisher _publisher;
    private readonly ILogger<DefaultMemberRoleGranter> _logger;

    public DefaultMemberRoleGranter(
        IApplicationDefaultRoleGrantRepository grants,
        ApplicationRoleUsabilityCheck roleUsability,
        IPublisher publisher,
        ILogger<DefaultMemberRoleGranter> logger)
    {
        _grants = grants;
        _roleUsability = roleUsability;
        _publisher = publisher;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task GrantOnEntryAsync(
        Domain.Entities.Application application,
        Guid userId,
        CancellationToken cancellationToken)
    {
        if (application.DefaultMemberRoleForEntry is not Guid roleId)
        {
            return;
        }

        string roleName;
        try
        {
            if (await _grants.ExistsAsync(application.Id, userId, cancellationToken))
            {
                return;
            }

            var role = await _roleUsability.GetUsableRoleAsync(application.Id, roleId, cancellationToken);
            if (role is null)
            {
                _logger.LogWarning(
                    "Default role {RoleId} of application {ApplicationId} is not usable now (deleted, inactive, empty or another application's); user {UserId} entered without it",
                    roleId, application.Id, userId);
                return;
            }

            // One short batch, not cancelled by a client that leaves meanwhile (REVIEW F7): a role
            // committed on a cancelled request would otherwise never get its role.assigned row.
            var outcome = await _grants.GrantOnceAsync(
                application.Id, userId, roleId, WellKnownUserIds.System, CancellationToken.None);
            if (outcome != DefaultMemberRoleGrantOutcome.Given)
            {
                return;
            }

            roleName = role.Role.Name;
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogError(ex,
                "Default role {RoleId} of application {ApplicationId} could not be given to user {UserId}; the entry goes on without it",
                roleId, application.Id, userId);
            return;
        }

        _logger.LogInformation(
            "Default role {RoleId} of application {ApplicationId} given to user {UserId} at entry",
            roleId, application.Id, userId);

        try
        {
            // After the commit, and not cancellable by the client: the role is saved.
            await _publisher.Publish(
                new RoleAssignedEvent(userId, roleId, roleName, WellKnownUserIds.System, application.Id),
                CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex,
                "Default role {RoleId} of application {ApplicationId} was given to user {UserId}, but its role.assigned audit row could not be written",
                roleId, application.Id, userId);
        }
    }
}

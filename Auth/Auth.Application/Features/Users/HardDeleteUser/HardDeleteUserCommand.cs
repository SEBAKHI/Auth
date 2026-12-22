using Auth.Application.Interfaces;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.HardDeleteUser;

/// <summary>
/// Command to permanently remove a soft-deleted user together with all of
/// their dependent records (sessions, tokens, assignments, memberships,
/// notifications and audit trail). Irreversible; used to clean experimental
/// accounts out of the database.
/// </summary>
public record HardDeleteUserCommand(Guid Id) : IRequest<ErrorOr<Success>>, INeedsRecentSignIn
{
    /// <summary>
    /// The ID of the administrator performing the permanent deletion (for audit).
    /// </summary>
    public Guid DeletedBy { get; init; }

    /// <summary>
    /// The session the administrator's token belongs to: this needs a recent proof of who they are.
    /// </summary>
    public Guid? ActorSessionId { get; init; }

    Guid INeedsRecentSignIn.ActorId => DeletedBy;
}

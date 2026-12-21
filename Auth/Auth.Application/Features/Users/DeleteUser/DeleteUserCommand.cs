using Auth.Application.Interfaces;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.DeleteUser;

/// <summary>
/// Command to delete a user.
/// </summary>
public record DeleteUserCommand(Guid Id) : IRequest<ErrorOr<Success>>, INeedsRecentSignIn
{
    /// <summary>
    /// The ID of the user performing the deletion (for audit).
    /// </summary>
    public Guid DeletedBy { get; init; }

    /// <summary>
    /// The session the administrator's token belongs to: this needs a recent proof of who they are.
    /// </summary>
    public Guid? ActorSessionId { get; init; }

    Guid INeedsRecentSignIn.ActorId => DeletedBy;
}

using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.SendWelcomeMessage;

/// <summary>
/// Sends the welcome message once more: the same message as when the account was added, with no
/// secret in it, to the account's own address.
/// </summary>
/// <param name="UserId">The account.</param>
public sealed record SendWelcomeMessageCommand(Guid UserId) : IRequest<ErrorOr<Success>>
{
    /// <summary>The administrator.</summary>
    public Guid RequestedBy { get; init; }
}

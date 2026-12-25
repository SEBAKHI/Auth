using Auth.Application.Features.Authentication.Common;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Errors;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Authentication.ChangePassword;

/// <summary>
/// Handler for the change password command.
/// </summary>
/// <remarks>
/// The current password goes through the sign-in's own door (<see cref="PasswordDoor"/>): a wrong
/// one is counted in the same count, and the same locks and per-address limit refuse the change
/// before anything is hashed.
/// </remarks>
public class ChangePasswordCommandHandler : IRequestHandler<ChangePasswordCommand, ErrorOr<Success>>
{
    private readonly IUserRepository _userRepository;
    private readonly PasswordDoor _passwordDoor;
    private readonly PasswordChange _passwordChange;
    private readonly ILogger<ChangePasswordCommandHandler> _logger;

    public ChangePasswordCommandHandler(
        IUserRepository userRepository,
        PasswordDoor passwordDoor,
        PasswordChange passwordChange,
        ILogger<ChangePasswordCommandHandler> logger)
    {
        _userRepository = userRepository;
        _passwordDoor = passwordDoor;
        _passwordChange = passwordChange;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> Handle(ChangePasswordCommand request, CancellationToken cancellationToken)
    {
        // Get the user
        var user = await _userRepository.GetByIdAsync(request.UserId, cancellationToken);

        if (user == null)
        {
            return UserErrors.NotFound(request.UserId);
        }

        // External-only accounts have no password to change: nothing to guess, nothing to count.
        if (user.PasswordHash is null)
        {
            return UserErrors.InvalidCurrentPassword;
        }

        // The current password, through the door
        var accepted = await _passwordDoor.CheckCurrentPasswordAsync(
            user,
            new PasswordAttempt(
                user.Email.Value, request.CurrentPassword, request.IpAddress, request.UserAgent, request.DeviceId),
            cancellationToken);
        if (accepted.IsError)
        {
            _logger.LogWarning(
                "Password change refused for user {UserId}: {ErrorCode}",
                request.UserId,
                accepted.FirstError.Code);

            return accepted.Errors;
        }

        // The account as it is after the door: a lapsed lock was repaired and the row read again.
        user = accepted.Value.User;

        return await _passwordChange.MakeAsync(
            user,
            new RequestedPasswordChange(
                accepted.Value.VerifiedHash,
                request.NewPassword,
                request.TerminateSessions,
                request.CurrentSessionId,
                request.IdpSessionToken),
            _logger,
            cancellationToken);
    }
}

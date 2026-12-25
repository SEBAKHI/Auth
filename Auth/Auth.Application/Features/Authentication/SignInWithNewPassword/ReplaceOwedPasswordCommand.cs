using Auth.Application.Common.Argon2id;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Security;
using Auth.Domain.Entities;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Authentication.SignInWithNewPassword;

/// <summary>
/// The Argon2id part of the sign-in with a new password, on its own, so its permit is held while the password
/// is replaced and never while that sign-in waits for the next second (OI-318). Sent by
/// <see cref="SignInWithNewPasswordCommandHandler"/> alone, which holds no permit itself and has written
/// nothing yet: a busy server refuses here, and the ticket is still good.
/// </summary>
/// <param name="User">
/// The account as the sender read it with the ticket. Once the change is made, it holds the new hash.
/// </param>
/// <param name="NewPassword">The password the person chose.</param>
public sealed record ReplaceOwedPasswordCommand(User User, string NewPassword)
    : IRequest<ErrorOr<Success>>, IArgon2idWork, ICandidatePasswordRequest
{
    string? ICandidatePasswordRequest.CandidatePassword => NewPassword;

    // It carries a password, and an account with its hash; the synthesized ToString would print the
    // password into any log line or assertion message it reaches.
    public override string ToString() => $"ReplaceOwedPasswordCommand {{ UserId = {User.Id} }}";
}

/// <summary>Makes the change. No session and no browser is kept: the held sign-in has none yet.</summary>
public class ReplaceOwedPasswordCommandHandler : IRequestHandler<ReplaceOwedPasswordCommand, ErrorOr<Success>>
{
    private readonly PasswordChange _passwordChange;
    private readonly ILogger<ReplaceOwedPasswordCommandHandler> _logger;

    public ReplaceOwedPasswordCommandHandler(PasswordChange passwordChange, ILogger<ReplaceOwedPasswordCommandHandler> logger)
    {
        _passwordChange = passwordChange;
        _logger = logger;
    }

    public Task<ErrorOr<Success>> Handle(ReplaceOwedPasswordCommand request, CancellationToken cancellationToken) =>
        _passwordChange.MakeAsync(
            request.User,
            new RequestedPasswordChange(request.User.PasswordHash!, request.NewPassword),
            _logger,
            cancellationToken);
}

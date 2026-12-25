using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Authentication.SignInWithNewPassword;

/// <summary>
/// The sign-in exit of an account that owed a new password (OI-318): the ticket stands for a sign-in that
/// already proved everything asked of it, so nothing is asked again. The person chooses a password, and
/// that sign-in gets its session.
/// </summary>
/// <remarks>
/// A refused password writes nothing, so the ticket still works for the next one. A change moves the time
/// the ticket holds, and the write compares that time once more under the account's lock, so a ticket
/// makes one change and one session.
/// </remarks>
public class SignInWithNewPasswordCommandHandler : IRequestHandler<SignInWithNewPasswordCommand, ErrorOr<LoginResponse>>
{
    private readonly ICredentialHasher _credentialHasher;
    private readonly IUserRepository _userRepository;
    private readonly ISignInAllowance _signInAllowance;
    private readonly PasswordChange _passwordChange;
    private readonly ILoginResponseBuilder _loginResponseBuilder;
    private readonly IDomainEventDispatcher _eventDispatcher;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<SignInWithNewPasswordCommandHandler> _logger;

    public SignInWithNewPasswordCommandHandler(
        ICredentialHasher credentialHasher,
        IUserRepository userRepository,
        ISignInAllowance signInAllowance,
        PasswordChange passwordChange,
        ILoginResponseBuilder loginResponseBuilder,
        IDomainEventDispatcher eventDispatcher,
        TimeProvider timeProvider,
        ILogger<SignInWithNewPasswordCommandHandler> logger)
    {
        _credentialHasher = credentialHasher;
        _userRepository = userRepository;
        _signInAllowance = signInAllowance;
        _passwordChange = passwordChange;
        _loginResponseBuilder = loginResponseBuilder;
        _eventDispatcher = eventDispatcher;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<ErrorOr<LoginResponse>> Handle(
        SignInWithNewPasswordCommand request, CancellationToken cancellationToken)
    {
        // 1. The ticket, on the account it was issued for, whose password is still the one that sign-in read.
        if (PasswordChangeTicket.Read(request.Ticket, _credentialHasher, _timeProvider.GetUtcNow().UtcDateTime) is not { } ticket
            || await _userRepository.GetByIdAsync(ticket.UserId, cancellationToken) is not { } user
            || !ticket.StillAnswersFor(user))
        {
            return AuthErrors.SessionExpired;
        }

        // 2. It stands for a sign-in that was right: the attempt gives its place in the sign-in allowance
        // back, whatever comes next, so a password refused below is not a failed sign-in of that network.
        _signInAllowance.SecretAccepted(SignInProof.Account(user.Id));

        // 3. The account may have changed since the ticket was issued. An automatic lock does not refuse:
        // the change replaces the password that was being guessed and lifts it, as a reset does.
        var statusCheck = AuthenticationHelper.CheckAccountStatus(user);
        if (statusCheck.IsError)
        {
            return statusCheck.Errors;
        }

        var lockKind = user.LockKind(DateTime.UtcNow);
        if (lockKind == AccountLockKind.Admin)
        {
            return user.LockRefusal(lockKind);
        }

        // 4. The change. No session and no browser is kept: this sign-in has none yet.
        var changed = await _passwordChange.MakeAsync(
            user, new RequestedPasswordChange(user.PasswordHash!, request.NewPassword), _logger, cancellationToken);
        if (changed.IsError)
        {
            // The write found the password replaced since step 1: the ticket is no longer this account's.
            return changed.FirstError.Code == UserErrors.InvalidCurrentPassword.Code
                ? AuthErrors.SessionExpired
                : changed.Errors;
        }

        await NextSecondAsync();

        // 5. The sign-in, on the account as the database has it now: the session is written only while the
        // password is the one this read brings (OI-114).
        user = await _userRepository.GetByIdAsync(ticket.UserId, CancellationToken.None);
        if (user is null)
        {
            return AuthErrors.SessionExpired;
        }

        user.RecordSuccessfulLogin(ticket.Methods, request.IpAddress, request.UserAgent);

        var loginResponse = await _loginResponseBuilder.BuildAsync(
            user, request.IpAddress, request.UserAgent, request.DeviceId, ticket.Methods,
            passwordProven: ticket.Methods.ProvesPassword, cancellationToken, persistent: ticket.StaySignedIn);

        if (loginResponse.IsError)
        {
            // At the concurrent session limit, or the account changed since it was read
            // (OI-114): the pending UserLoggedInEvent is dropped. The new password stays.
            return loginResponse.Errors;
        }

        // The sign-in is saved: its event is handled whether or not the caller still waits (OI-341).
        await _eventDispatcher.DispatchEventsAsync(user, CancellationToken.None);

        _logger.LogInformation("Sign-in of user {UserId} completed with a new password", user.Id);

        return loginResponse;
    }

    /// <summary>
    /// Waits for the second after this one. The change refused every access token issued until now, and a
    /// token says when it was issued in whole seconds: one issued in the same second would be refused too.
    /// The few milliseconds over cover a timer that fires early.
    /// </summary>
    private Task NextSecondAsync() =>
        Task.Delay(TimeSpan.FromMilliseconds(1020 - _timeProvider.GetUtcNow().Millisecond), _timeProvider);
}

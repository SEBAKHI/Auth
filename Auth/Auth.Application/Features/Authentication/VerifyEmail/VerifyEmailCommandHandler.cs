using Auth.Application.Common;
using Auth.Application.Configuration;
using Auth.Application.DTOs;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Entities;
using Auth.Domain.Enums;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.ValueObjects;
using Auth.Domain.Errors;
using ErrorOr;
using MediatR;
using Microsoft.Extensions.Options;

namespace Auth.Application.Features.Authentication.VerifyEmail;

/// <summary>
/// Handler for verifying email using OTP. On the anonymous (email-keyed) path it
/// also signs the user in — the OTP proves control of the address, so the
/// just-registered (or just-authenticated) user is handed a session directly
/// instead of being bounced to a manual sign-in. The admin (user-id-keyed) path
/// only confirms the address and issues no tokens.
/// </summary>
public class VerifyEmailCommandHandler : IRequestHandler<VerifyEmailCommand, ErrorOr<VerifyEmailResult>>
{
    private readonly IUserRepository _userRepository;
    private readonly IEmailVerificationTokenRepository _tokenRepository;
    private readonly IOtpHasher _otpHasher;
    private readonly ILoginResponseBuilder _loginResponseBuilder;
    private readonly ITwoFactorChallengeService _twoFactorChallengeService;
    private readonly IDomainEventDispatcher _eventDispatcher;
    private readonly IAccountLockout _accountLockout;
    private readonly PasskeyOnlyAdministratorRule _passkeyOnlyAdministrator;
    private readonly ISignInAllowance _signInAllowance;
    private readonly EmailSettings _emailSettings;
    private readonly ILogger<VerifyEmailCommandHandler> _logger;

    public VerifyEmailCommandHandler(
        IUserRepository userRepository,
        IEmailVerificationTokenRepository tokenRepository,
        IOtpHasher otpHasher,
        ILoginResponseBuilder loginResponseBuilder,
        ITwoFactorChallengeService twoFactorChallengeService,
        IDomainEventDispatcher eventDispatcher,
        IAccountLockout accountLockout,
        PasskeyOnlyAdministratorRule passkeyOnlyAdministrator,
        ISignInAllowance signInAllowance,
        IOptionsSnapshot<EmailSettings> emailSettings,
        ILogger<VerifyEmailCommandHandler> logger)
    {
        _signInAllowance = signInAllowance;
        _emailSettings = emailSettings.Value;
        _userRepository = userRepository;
        _tokenRepository = tokenRepository;
        _otpHasher = otpHasher;
        _loginResponseBuilder = loginResponseBuilder;
        _twoFactorChallengeService = twoFactorChallengeService;
        _eventDispatcher = eventDispatcher;
        _accountLockout = accountLockout;
        _passkeyOnlyAdministrator = passkeyOnlyAdministrator;
        _logger = logger;
    }

    public async Task<ErrorOr<VerifyEmailResult>> Handle(
        VerifyEmailCommand request,
        CancellationToken cancellationToken)
    {
        // Validate OTP format
        if (string.IsNullOrWhiteSpace(request.Otp) ||
            request.Otp.Length != 6 ||
            !request.Otp.All(char.IsDigit))
        {
            return EmailVerificationErrors.InvalidOtpFormat;
        }

        // Get the user by ID (admin flows) or by email (anonymous flows).
        User? user;
        if (request.UserId.HasValue)
        {
            user = await _userRepository.GetByIdAsync(request.UserId.Value, cancellationToken);
            if (user == null)
            {
                return EmailVerificationErrors.UserNotFound;
            }
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.Email))
            {
                return EmailVerificationErrors.UserNotFound;
            }

            user = await _userRepository.GetByEmailAsync(request.Email, cancellationToken);
            if (user == null)
            {
                // Do not reveal account existence on the anonymous email-keyed path.
                return EmailVerificationErrors.InvalidOrExpiredOtp;
            }
        }

        // Already verified. On the admin path that is a real answer. On the
        // anonymous, email-keyed path it is the same answer an unknown address
        // gets: this endpoint is reachable twenty times a minute per client,
        // and "already verified" for every confirmed account was a
        // registered-or-not oracle — the enumeration channel the verify-first
        // registration flow closes everywhere else. Known residual, left as
        // is: an UNCONFIRMED account with an unexpired code still answers
        // TooManyAttempts after five wrong codes, and WrongCodeLimitReached
        // once its day is full, where an unknown address keeps answering
        // InvalidOrExpiredOtp; that path serves admin-created accounts and is
        // not this flow's to reshape.
        if (user.EmailConfirmed)
        {
            return request.UserId.HasValue
                ? EmailVerificationErrors.EmailAlreadyVerified
                : EmailVerificationErrors.InvalidOrExpiredOtp;
        }

        // Get valid token for user
        var token = await _tokenRepository.GetValidTokenForUserAsync(user.Id, cancellationToken);
        if (token == null)
        {
            _logger.LogWarning(
                "No valid verification token found for user {UserId}",
                user.Id);
            return EmailVerificationErrors.InvalidOrExpiredOtp;
        }

        // Reserve the attempt before the code is checked, under the account's
        // number for a day and the code's own five. A burst of concurrent guesses
        // all read the same count above; only the reservation stops the one past
        // either.
        var attempt = await _tokenRepository.TryReserveAttemptAsync(
            token, _emailSettings.EffectiveMaxWrongCodesPerDay, cancellationToken);
        if (attempt.IsError)
        {
            // The day first: once it is full a new code is refused too. A code whose
            // five are spent says so, because a new one helps there. The rest is
            // expired, replaced by a newer code, or lost to a concurrent request:
            // one answer for all three.
            var refusal = attempt.FirstError.Code != EmailVerificationErrors.WrongCodeLimitReached.Code
                && token.IsMaxAttemptsReached
                    ? EmailVerificationErrors.TooManyAttempts
                    : attempt.FirstError;
            _logger.LogWarning("Verification code for user {UserId} refused: {Reason}", user.Id, refusal.Code);
            return refusal;
        }

        var isValid = _otpHasher.Verify(user.Id.ToString(), request.Otp, token.OtpHash);

        if (!isValid)
        {
            // The reserved attempt stays counted.
            var remainingAttempts = EmailVerificationToken.MaxAttempts - attempt.Value;
            _logger.LogWarning(
                "Invalid OTP for user {UserId}. Remaining attempts: {RemainingAttempts}",
                user.Id, remainingAttempts);

            return EmailVerificationErrors.InvalidOrExpiredOtp;
        }

        // The code is right: the attempt gives its place in the sign-in allowance back, whatever
        // comes next (OI-326 B1, E4), naming the account.
        _signInAllowance.SecretAccepted(SignInProof.Account(user.Id));

        // OTP is valid - consume the token, then confirm the email. Two correct
        // codes arriving together both reach this line, and only the one that
        // consumes the token may confirm the address and sign the user in.
        if (!await _tokenRepository.TryConsumeAsync(token.Id, cancellationToken))
        {
            return EmailVerificationErrors.InvalidOrExpiredOtp;
        }

        await _userRepository.ConfirmEmailAsync(user.Id, user.Id, cancellationToken);

        _logger.LogInformation(
            "Email verified successfully for user {UserId} ({Email})",
            user.Id, EmailMasking.Mask(user.Email));

        // Admin (user-id-keyed) path: confirm only, never issue tokens for another
        // user. The controller maps a null login to 204 No Content.
        if (request.UserId.HasValue)
        {
            return new VerifyEmailResult(null);
        }

        // Anonymous (email-keyed) self-service path: sign the user in. This mirrors
        // the login handler's tail so the issued session is identical to a normal
        // login (roles/permissions, refresh token, session row, audit trail).
        return await IssueLoginAsync(user, request, cancellationToken);
    }

    /// <summary>
    /// Completes sign-in for the self-service path after the address is confirmed.
    /// Re-checks account status and honours two-factor, then delegates token
    /// issuance to the shared login response builder.
    /// </summary>
    private async Task<ErrorOr<VerifyEmailResult>> IssueLoginAsync(
        User user,
        VerifyEmailCommand request,
        CancellationToken cancellationToken)
    {
        // A lapsed lock (its expiry has passed) is repaired to active first, as the
        // sign-in handlers do, and everything below judges the row as it is after
        // the repair, not as it was read: a concurrent failure may have locked it
        // again in between.
        if (user.LockKind(DateTime.UtcNow) == AccountLockKind.Lapsed)
        {
            var repaired = await _accountLockout.RepairLapsedLockAsync(user.Id, cancellationToken);
            if (repaired is null)
            {
                // Deleted in between: the address is confirmed, nobody to sign in.
                return EmailVerificationErrors.UserNotFound;
            }

            user = repaired;
        }

        var statusCheck = AuthenticationHelper.CheckAccountStatus(user);
        if (statusCheck.IsError)
        {
            return statusCheck.Errors;
        }

        // Lockout, by the one classifier. The code just entered proves control of
        // the mailbox, so the courtesy sign-in is ADMITTED under a lock raised by
        // strangers' wrong passwords (timed or hard), as it always was; but it
        // proves nothing about the password, so it no longer LIFTS that lock
        // (owner decision G8): the next password sign-in still meets it, and a
        // reset is still the way out of a hard one. An administrator's lock is
        // honoured: the address is verified and stays verified, only the sign-in
        // is refused. A lapsed lock was repaired above.
        var lockKind = user.LockKind(DateTime.UtcNow);
        if (lockKind == AccountLockKind.Admin)
        {
            return user.LockRefusal(lockKind);
        }

        // D-S20-4 (ii-s): an administrator whose only usable second factor is a passkey
        // signs in with the passkey alone. The address stays verified; only the courtesy
        // sign-in is refused, before any challenge or token.
        if (await _passkeyOnlyAdministrator.RefusalAsync(user.Id, PasskeyOnlyAdministratorDoors.VerifyEmail, cancellationToken) is { } passkeyRequired)
        {
            return passkeyRequired;
        }

        // Defensive parity with login: a user cannot enable two-factor before
        // confirming their email, but if that ever holds we must not skip the
        // challenge — hand back a pending-2FA response instead of tokens.
        if (user.TwoFactorEnabled)
        {
            var challenge = await _twoFactorChallengeService.CreateChallengeAsync(
                user, request.IpAddress, request.UserAgent, AuthenticationMethods.EmailCode, cancellationToken);
            if (challenge.IsError)
            {
                return challenge.Errors;
            }

            return new VerifyEmailResult(challenge.Value.ToPendingLogin());
        }

        // Record successful login on entity (raises UserLoggedInEvent)
        user.RecordSuccessfulLogin(AuthenticationMethods.EmailCode, request.IpAddress, request.UserAgent);

        var loginResponse = await _loginResponseBuilder.BuildAsync(
            user, request.IpAddress, request.UserAgent, request.DeviceId, AuthenticationMethods.EmailCode,
            passwordProven: false, cancellationToken);

        if (loginResponse.IsError)
        {
            // At the concurrent session limit, or the account changed since it was
            // read (OI-114). The email is verified and stays
            // verified — only the courtesy auto sign-in is refused, and the
            // pending UserLoggedInEvent is dropped with it.
            return loginResponse.Errors;
        }

        await _eventDispatcher.DispatchEventsAsync(user, cancellationToken);

        // One held for a new password is not complete yet (OI-318): the builder logged that it waits.
        if (!loginResponse.Value.RequiresPasswordChange)
        {
            _logger.LogInformation(
                "Auto sign-in completed after email verification for user {UserId}",
                user.Id);
        }

        return new VerifyEmailResult(loginResponse.Value);
    }
}

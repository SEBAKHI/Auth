using Auth.Application.Features.AccountDeletion.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.AccountDeletion.ConfirmPublicDeletion;

/// <summary>
/// Handler for confirming a public deletion request: email possession (OTP)
/// is the re-authentication, then the shared deletion-request pipeline runs.
/// Idempotent: confirming an already-pending deletion succeeds generically.
/// </summary>
public class ConfirmPublicDeletionCommandHandler
    : IRequestHandler<ConfirmPublicDeletionCommand, ErrorOr<Success>>
{
    private readonly IUserRepository _userRepository;
    private readonly IAccountDeletionRequestRepository _requestRepository;
    private readonly DeletionOtpService _otpService;
    private readonly AccountDeletionRequestor _requestor;
    private readonly ISignInAllowance _signInAllowance;

    public ConfirmPublicDeletionCommandHandler(
        IUserRepository userRepository,
        IAccountDeletionRequestRepository requestRepository,
        DeletionOtpService otpService,
        AccountDeletionRequestor requestor,
        ISignInAllowance signInAllowance)
    {
        _userRepository = userRepository;
        _requestRepository = requestRepository;
        _otpService = otpService;
        _requestor = requestor;
        _signInAllowance = signInAllowance;
    }

    public async Task<ErrorOr<Success>> Handle(
        ConfirmPublicDeletionCommand request, CancellationToken cancellationToken)
    {
        // An unknown email, a wrong code, an expired code, exhausted attempts and a full day are all
        // the same generic error. An account that waits for its deletion is found as well.
        var user = await _userRepository.GetByEmailIncludeDeletedAsync(request.Email, cancellationToken);
        if (user is null)
        {
            return AccountDeletionErrors.InvalidOtp;
        }

        var otpResult = await _otpService.VerifyAsync(user, request.OtpCode, signedIn: false, cancellationToken);
        if (otpResult.IsError)
        {
            return otpResult.Errors;
        }

        // The code is right: the attempt gives its place in the sign-in allowance back, whatever
        // comes next (OI-326 B1, E4), naming the account.
        _signInAllowance.SecretAccepted(SignInProof.Account(user.Id));

        // Idempotent: a deletion is already underway for this account, so
        // confirming again is a success, not a conflict.
        if (user.IsDeleted)
        {
            var active = await _requestRepository.GetActiveByUserIdAsync(user.Id, cancellationToken);
            return active is not null
                ? Result.Success
                : AccountDeletionErrors.InvalidOtp;
        }

        var result = await _requestor.RequestAsync(user, AccountDeletionSource.PublicWeb, cancellationToken);
        if (result.IsError)
        {
            // The insert race is the same idempotent case; real conflicts
            // (owned organizations, system account) surface to the caller.
            return result.FirstError == UserErrors.DeletionAlreadyRequested
                ? Result.Success
                : result.Errors;
        }

        return Result.Success;
    }
}

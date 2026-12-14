using Auth.Application.DTOs;
using Auth.Application.Features.AccountDeletion.Common;
using Auth.Application.Features.Authentication.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;
using Auth.Domain.ValueObjects;

namespace Auth.Application.Features.AccountDeletion.RecoverAccountExternal;

/// <summary>
/// Handler for external-identity grace-period recovery (passwordless
/// accounts). The provider's verified ID token is the authentication; an
/// unknown identity or an account without a pending deletion returns the
/// identical invalid-credentials error.
/// </summary>
public class RecoverAccountExternalCommandHandler
    : IRequestHandler<RecoverAccountExternalCommand, ErrorOr<LoginResponse>>
{
    private readonly IExternalAuthProviderFactory _providerFactory;
    private readonly IUserExternalLoginRepository _externalLoginRepository;
    private readonly IUserRepository _userRepository;
    private readonly IAccountDeletionRequestRepository _requestRepository;
    private readonly AccountDeletionRecoverer _recoverer;
    private readonly ExternalNonceGuard _nonceGuard;
    private readonly ISignInAllowance _signInAllowance;

    public RecoverAccountExternalCommandHandler(
        IExternalAuthProviderFactory providerFactory,
        IUserExternalLoginRepository externalLoginRepository,
        IUserRepository userRepository,
        IAccountDeletionRequestRepository requestRepository,
        AccountDeletionRecoverer recoverer,
        ExternalNonceGuard nonceGuard,
        ISignInAllowance signInAllowance)
    {
        _providerFactory = providerFactory;
        _externalLoginRepository = externalLoginRepository;
        _userRepository = userRepository;
        _requestRepository = requestRepository;
        _recoverer = recoverer;
        _nonceGuard = nonceGuard;
        _signInAllowance = signInAllowance;
    }

    public async Task<ErrorOr<LoginResponse>> Handle(
        RecoverAccountExternalCommand request, CancellationToken cancellationToken)
    {
        var provider = _providerFactory.GetProvider(request.Provider);
        if (provider is null)
        {
            return ExternalAuthErrors.ProviderNotSupported(request.Provider);
        }

        // Before the token is examined, as at sign-in; the guard writes the one rejection line.
        var nonceCheck = _nonceGuard.Validate(new ExternalNonceAttempt(
            request.Provider, request.Nonce, request.NonceCookie, request.IpAddress, request.UserAgent));
        if (nonceCheck.IsError)
        {
            return nonceCheck.Errors;
        }

        var tokenResult = await provider.ValidateTokenAsync(request.IdToken, request.Nonce, cancellationToken);
        if (tokenResult.IsError)
        {
            return tokenResult.Errors;
        }

        // The provider's token verified: the attempt gives its place in the sign-in allowance
        // back, whatever comes next (OI-326 B1, E4).
        _signInAllowance.SecretAccepted();

        if (!tokenResult.Value.EmailVerified)
        {
            return ExternalAuthErrors.EmailNotVerifiedByProvider;
        }

        var externalLogin = await _externalLoginRepository.GetByProviderAsync(
            request.Provider, tokenResult.Value.ProviderUserId, cancellationToken);
        if (externalLogin is null)
        {
            return UserErrors.InvalidCredentials;
        }

        var user = await _userRepository.GetByIdIncludeDeletedAsync(externalLogin.UserId, cancellationToken);
        if (user is null || !user.IsDeleted)
        {
            return UserErrors.InvalidCredentials;
        }

        // The account's own window of sign-ins (OI-326 B1), before anything is spent.
        if (_signInAllowance.AccountRefusal(user.Id) is { } windowFull)
        {
            return windowFull;
        }

        // No lock refuses here. One raised by wrong passwords is admitted and left in
        // place: a provider proves who the person is, never the password (owner decision
        // G8). An administrator's lock stays too, and the shared recovery cancels the
        // deletion without a session (D-151-1 (b)).
        var deletionRequest = await _requestRepository.GetActiveByUserIdAsync(user.Id, cancellationToken);
        if (deletionRequest is null || deletionRequest.Status != AccountDeletionStatus.PendingGrace)
        {
            return UserErrors.InvalidCredentials;
        }

        return await _recoverer.RecoverAsync(
            user, deletionRequest, AuthenticationMethods.ExternalIdentity, request.TwoFactorCode, request.IpAddress, request.UserAgent,
            request.DeviceId, cancellationToken);
    }
}

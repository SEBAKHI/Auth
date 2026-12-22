using Auth.Application.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Errors;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.DeactivateAccount;

/// <summary>
/// Handler for the deactivate account command.
/// </summary>
public class DeactivateAccountCommandHandler : IRequestHandler<DeactivateAccountCommand, ErrorOr<Success>>
{
    private readonly IUserRepository _userRepository;
    private readonly AccountActionPolicy _accountActionPolicy;
    private readonly IDomainEventDispatcher _eventDispatcher;
    private readonly ICredentialRevocationService _credentialRevocation;
    private readonly ILogger<DeactivateAccountCommandHandler> _logger;

    public DeactivateAccountCommandHandler(
        IUserRepository userRepository,
        AccountActionPolicy accountActionPolicy,
        IDomainEventDispatcher eventDispatcher,
        ICredentialRevocationService credentialRevocation,
        ILogger<DeactivateAccountCommandHandler> logger)
    {
        _userRepository = userRepository;
        _accountActionPolicy = accountActionPolicy;
        _eventDispatcher = eventDispatcher;
        _credentialRevocation = credentialRevocation;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> Handle(
        DeactivateAccountCommand request,
        CancellationToken cancellationToken)
    {
        var user = await _userRepository.GetByIdAsync(request.UserId, cancellationToken);

        if (user == null)
        {
            return UserErrors.NotFound(request.UserId);
        }

        // The account rules, the last full administrator judged under the lock this
        // status write runs under: a deactivated account cannot sign in.
        var begun = await _accountActionPolicy.BeginAsync(
            new AccountActionRequest(request.DeactivatedBy, user.Id, AccountAction.Deactivate), cancellationToken);
        if (begun.IsError)
        {
            return begun.Errors;
        }

        await using (IAccountAuthorityChange authorityChange = begun.Value)
        {
            // The status only, written by one statement: the count and the expiry are
            // left as they are, and activation clears them.
            var change = user.Deactivate(request.DeactivatedBy);
            await authorityChange.SetAccountStatusAsync(user.Id, change, request.DeactivatedBy, cancellationToken);
            authorityChange.Commit();
        }

        // Deactivation is the offboarding kill switch, so it has to end every way
        // back in, not just the session rows. Ending a UserSessions row evicts
        // nobody: the refresh grant reads that row only to touch LastActivity, so
        // a held refresh token walks the session straight back and mints a fresh
        // access token with the user's full authority — and rotation restarts the
        // whole refresh window each time, indefinitely.
        //
        // This REPLACES the direct TerminateAllForUserAsync rather than joining
        // it. Called after it, the enumeration inside this service would come
        // back empty, because it lists active sessions and the direct call has
        // already stamped EndedAt on all of them — nothing would be blacklisted
        // and the caller would still see a green result.
        //
        // The status is committed, so from here nothing waits on the caller, and the
        // record and the person's notice go out even when the revocation throws: a
        // second request finds the account inactive already and announces nothing.
        try
        {
            await _credentialRevocation.RevokeAllCredentialsAsync(
                request.UserId,
                request.DeactivatedBy,
                "Account deactivated",
                CancellationToken.None);
        }
        finally
        {
            _logger.LogInformation(
                "User {UserId} account deactivated by {DeactivatedBy}",
                request.UserId,
                request.DeactivatedBy);

            await _eventDispatcher.DispatchEventsAsync(user, CancellationToken.None);
        }

        return Result.Success;
    }
}

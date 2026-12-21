using Auth.Application.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Errors;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.UnlockAccount;

/// <summary>
/// Handler for the unlock account command.
/// </summary>
public class UnlockAccountCommandHandler : IRequestHandler<UnlockAccountCommand, ErrorOr<Success>>
{
    private readonly IUserRepository _userRepository;
    private readonly AccountActionPolicy _accountActionPolicy;
    private readonly IDomainEventDispatcher _eventDispatcher;
    private readonly ILogger<UnlockAccountCommandHandler> _logger;

    public UnlockAccountCommandHandler(
        IUserRepository userRepository,
        AccountActionPolicy accountActionPolicy,
        IDomainEventDispatcher eventDispatcher,
        ILogger<UnlockAccountCommandHandler> logger)
    {
        _userRepository = userRepository;
        _accountActionPolicy = accountActionPolicy;
        _eventDispatcher = eventDispatcher;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> Handle(
        UnlockAccountCommand request,
        CancellationToken cancellationToken)
    {
        var user = await _userRepository.GetByIdAsync(request.UserId, cancellationToken);

        if (user == null)
        {
            return UserErrors.NotFound(request.UserId);
        }

        // The account rules: re-enabling an account that someone stronger locked is
        // the same overreach as locking it.
        var allowed = await _accountActionPolicy.EnsureAllowedAsync(
            new AccountActionRequest(request.UnlockedBy, user.Id, AccountAction.Unlock), cancellationToken);
        if (allowed.IsError)
        {
            return allowed.Errors;
        }

        // The lock columns only, decided by the account and written by one
        // statement, never by a whole-row update from this read.
        var change = user.Unlock(request.UnlockedBy);
        await _userRepository.SetAccountStatusAsync(user.Id, change, request.UnlockedBy, cancellationToken);

        _logger.LogInformation(
            "User {UserId} account unlocked by {UnlockedBy}",
            request.UserId,
            request.UnlockedBy);

        await _eventDispatcher.DispatchEventsAsync(user, CancellationToken.None);

        return Result.Success;
    }
}

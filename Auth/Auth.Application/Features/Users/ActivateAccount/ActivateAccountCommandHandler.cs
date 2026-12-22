using Auth.Application.Interfaces;
using Auth.Application.Common;
using Auth.Domain.Interfaces.Repositories;
using Auth.Domain.Errors;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.ActivateAccount;

/// <summary>
/// Handler for the activate account command.
/// </summary>
public class ActivateAccountCommandHandler : IRequestHandler<ActivateAccountCommand, ErrorOr<Success>>
{
    private readonly IUserRepository _userRepository;
    private readonly AccountActionPolicy _accountActionPolicy;
    private readonly IDomainEventDispatcher _eventDispatcher;
    private readonly ILogger<ActivateAccountCommandHandler> _logger;

    public ActivateAccountCommandHandler(
        IUserRepository userRepository,
        AccountActionPolicy accountActionPolicy,
        IDomainEventDispatcher eventDispatcher,
        ILogger<ActivateAccountCommandHandler> logger)
    {
        _userRepository = userRepository;
        _accountActionPolicy = accountActionPolicy;
        _eventDispatcher = eventDispatcher;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> Handle(
        ActivateAccountCommand request,
        CancellationToken cancellationToken)
    {
        var user = await _userRepository.GetByIdAsync(request.UserId, cancellationToken);

        if (user == null)
        {
            return UserErrors.NotFound(request.UserId);
        }

        // The account rules: re-activating an account that someone stronger
        // deactivated is the same overreach as deactivating it.
        var allowed = await _accountActionPolicy.EnsureAllowedAsync(
            new AccountActionRequest(request.ActivatedBy, user.Id, AccountAction.Activate), cancellationToken);
        if (allowed.IsError)
        {
            return allowed.Errors;
        }

        // Activation clears any lock and the failure count, like an unlock. The
        // lock columns only, written by one statement.
        var change = user.Activate(request.ActivatedBy);
        await _userRepository.SetAccountStatusAsync(user.Id, change, request.ActivatedBy, cancellationToken);

        _logger.LogInformation(
            "User {UserId} account activated by {ActivatedBy}",
            request.UserId,
            request.ActivatedBy);

        await _eventDispatcher.DispatchEventsAsync(user, CancellationToken.None);

        return Result.Success;
    }
}

using Auth.Application.Common;
using Auth.Application.Interfaces;
using Auth.Domain.Enums;
using Auth.Domain.Errors;
using Auth.Domain.Interfaces.Repositories;
using ErrorOr;
using MediatR;

namespace Auth.Application.Features.Users.SetAccountType;

/// <summary>
/// Handler for moving an account between the team and the people who use the applications.
/// </summary>
/// <remarks>
/// It changes what the console's lists show and nothing the account may do. Whoever holds a
/// permission on the platform stays in the team's list (<see cref="AccountAction.LeaveTeam"/>). It is
/// still a change to somebody else's account: the rules of editing one apply, and it is audited.
/// </remarks>
public class SetAccountTypeCommandHandler : IRequestHandler<SetAccountTypeCommand, ErrorOr<Success>>
{
    private readonly IUserRepository _userRepository;
    private readonly AccountActionPolicy _accountActionPolicy;
    private readonly IDomainEventDispatcher _eventDispatcher;
    private readonly ILogger<SetAccountTypeCommandHandler> _logger;

    public SetAccountTypeCommandHandler(
        IUserRepository userRepository,
        AccountActionPolicy accountActionPolicy,
        IDomainEventDispatcher eventDispatcher,
        ILogger<SetAccountTypeCommandHandler> logger)
    {
        _userRepository = userRepository;
        _accountActionPolicy = accountActionPolicy;
        _eventDispatcher = eventDispatcher;
        _logger = logger;
    }

    public async Task<ErrorOr<Success>> Handle(SetAccountTypeCommand request, CancellationToken cancellationToken)
    {
        var user = await _userRepository.GetByIdAsync(request.UserId, cancellationToken);
        if (user == null)
        {
            return UserErrors.NotFound(request.UserId);
        }

        var action = request.AccountType == AccountType.Team ? AccountAction.Update : AccountAction.LeaveTeam;
        var allowed = await _accountActionPolicy.EnsureAllowedAsync(
            new AccountActionRequest(request.ChangedBy, user.Id, action), cancellationToken);
        if (allowed.IsError)
        {
            return allowed.Errors;
        }

        // Announced only by the request whose statement changed the row: two at once are one move.
        if (!user.ChangeAccountType(request.AccountType, request.ChangedBy)
            || !await _userRepository.SetAccountTypeAsync(user.Id, request.AccountType, request.ChangedBy, cancellationToken))
        {
            return Result.Success;
        }

        _logger.LogInformation(
            "Account {UserId} moved to {AccountType} by {ChangedBy}",
            user.Id, request.AccountType, request.ChangedBy);

        await _eventDispatcher.DispatchEventsAsync(user, CancellationToken.None);

        return Result.Success;
    }
}
